#!/bin/bash
# The macOS counterpart of ui-drag.ps1: find two elements by their accessibility names (mac-ui.swift), raise
# the panel's hands-off, drag from one to the other with the real mouse, hand the mouse back.
#
#   scripts/ui-drag-mac.sh <app name or pid> <from name> <to name> [--desk <agent-desk-test>] [--step 1/1]
#
# The drop point is the left edge of <to> (+4 pt), the way a tab is dropped in front of another. Prints the
# two points; the caller checks the result (AgentZero: -cli terminal-list) and reports it with "result".
set -eu
here="$(cd "$(dirname "$0")" && pwd)"
app="$1"; from="$2"; to="$3"; shift 3
desk="${AGENT_DESK_TEST:-agent-desk-test}"; step="1/1"
while [ $# -gt 0 ]; do
  case "$1" in --desk) desk="$2"; shift 2;; --step) step="$2"; shift 2;; *) echo "unknown option $1" >&2; exit 2;; esac
done
ui() { swift "$here/mac-ui.swift" "$@"; }

[ "$(ui trusted)" = "yes" ] || { echo "grant Accessibility to this terminal first" >&2; exit 1; }
read -r fx fy fw fh <<<"$(ui find "$app" "$from")"
read -r tx ty tw th <<<"$(ui find "$app" "$to")"
x1=$((fx + fw / 2)); y1=$((fy + fh / 2)); x2=$((tx + 4)); y2=$((ty + th / 2))
echo "drag '$from' ($x1,$y1) -> '$to' ($x2,$y2)"

"$desk" hands-off "dragging '$from' onto '$to'" --step "$step"
# Bring the app forward first: the first click on an inactive macOS window only activates it.
if [ "$app" -eq "$app" ] 2>/dev/null; then
  osascript -e "tell application \"System Events\" to set frontmost of (first process whose unix id is $app) to true"
else
  osascript -e "tell application \"$app\" to activate"
fi
sleep 0.5
ui drag "$x1" "$y1" "$x2" "$y2" 30
sleep 0.8
"$desk" free --step "$step"
