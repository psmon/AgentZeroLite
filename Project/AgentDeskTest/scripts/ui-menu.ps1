# Right-click an element, then click through a menu path - with the real mouse (Windows).
# Positions come from UI Automation (read only); the clicks are OS input, so the app's own context-menu
# and submenu handling is what gets tested. Pairs with agent-desk-test: -Desk shows hands-off while the
# mouse is used and free after.
#
#   ui-menu.ps1 -Hwnd <window> -Target "T5" -Path "Smart split>Main left + 4 in a grid" -Desk <exe> -Step 1/2
#
# -Path is one string, entries separated by '>' (powershell -File passes no arrays). -Dump lists the
# named elements of the app's popups after the right-click instead of clicking (to learn the names).
# -Target is matched by UIA name among the window's elements; -Path entries by name among the app
# process's top-level windows (menus and submenus are popups of their own). -ScreenShot <png> captures
# the whole primary screen just before the last click (the open menu in the picture).
param(
  [long]$Hwnd,
  [string]$Target,
  [string]$Path = '',
  [switch]$Dump,
  [string]$Desk = '',
  [string]$Step = '',
  [string]$ScreenShot = '',
  [int]$TargetMaxHeight = 60       # the element to right-click sits in a strip, not a big panel
)
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class Mx {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
  [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
  [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
}
"@
[void][Mx]::SetProcessDpiAwarenessContext([IntPtr]-4)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
$A = [Windows.Automation.AutomationElement]
$entries = @($Path.Split('>') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$pid0 = 0; [void][Mx]::GetWindowThreadProcessId([IntPtr]$Hwnd, [ref]$pid0)

function Click([int]$x, [int]$y, [switch]$Right) {
  [void][Mx]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 120
  if ($Right) { [Mx]::mouse_event(0x0008, 0, 0, 0, [UIntPtr]::Zero); [Mx]::mouse_event(0x0010, 0, 0, 0, [UIntPtr]::Zero) }
  else { [Mx]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); [Mx]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero) }
}

function Find-InWindow([string]$name) {
  $root = $A::FromHandle([IntPtr]$Hwnd)
  $cond = [Windows.Automation.PropertyCondition]::new($A::NameProperty, $name)
  # The same name can appear twice (a tab and its chip in a side list): the top-most one is the strip's.
  $best = $null
  foreach ($e in $root.FindAll([Windows.Automation.TreeScope]::Descendants, $cond)) {
    $r = $e.Current.BoundingRectangle
    if ($r.Width -gt 0 -and $r.Height -le $TargetMaxHeight -and (-not $best -or $r.Top -lt $best.Top)) { $best = $r }
  }
  $best
}

# A menu entry: any element of the app's process (popups are top-level windows) with that name, on screen.
function Find-InPopups([string]$name, [int]$tries = 15) {
  $pidCond = [Windows.Automation.PropertyCondition]::new($A::ProcessIdProperty, [int]$pid0)
  $nameCond = [Windows.Automation.PropertyCondition]::new($A::NameProperty, $name)
  for ($t = 0; $t -lt $tries; $t++) {
    foreach ($w in $A::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $pidCond)) {
      foreach ($e in $w.FindAll([Windows.Automation.TreeScope]::Descendants, $nameCond)) {
        $r = $e.Current.BoundingRectangle
        if ($r.Width -gt 0 -and -not $e.Current.IsOffscreen) { return $r }
      }
    }
    Start-Sleep -Milliseconds 150
  }
  $null
}

function Dump-Popups {
  $pidCond = [Windows.Automation.PropertyCondition]::new($A::ProcessIdProperty, [int]$pid0)
  foreach ($w in $A::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $pidCond)) {
    "window: '$($w.Current.Name)' class=$($w.Current.ClassName)"
    foreach ($e in $w.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)) {
      $ct = $e.Current.ControlType.ProgrammaticName
      if ($e.Current.Name -and $ct -match 'Menu') { "  [$($e.Current.ControlType.ProgrammaticName)] '$($e.Current.Name)' enabled=$($e.Current.IsEnabled) offscreen=$($e.Current.IsOffscreen)" }
    }
  }
}

function Shot([string]$file) {
  $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
  $g = [Drawing.Graphics]::FromImage($bmp); $dst = $g.GetHdc(); $src = [Mx]::GetDC([IntPtr]::Zero)
  [void][Mx]::BitBlt($dst, 0, 0, $b.Width, $b.Height, $src, $b.X, $b.Y, 0x00CC0020 -bor 0x40000000)
  [void][Mx]::ReleaseDC([IntPtr]::Zero, $src); $g.ReleaseHdc($dst); $g.Dispose()
  $bmp.Save($file, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}

if ($Desk) { & $Desk hands-off "'$Target' 우클릭 → $($entries -join ' → ') — 마우스를 움직이지 마세요" --step $Step }
if ([Mx]::IsIconic([IntPtr]$Hwnd)) { [void][Mx]::ShowWindow([IntPtr]$Hwnd, 9) }
[void][Mx]::SetForegroundWindow([IntPtr]$Hwnd); Start-Sleep -Milliseconds 400

$ok = $true
$t = Find-InWindow $Target
if (-not $t) { "not found: $Target"; $ok = $false }
else {
  "right-click '$Target' at $([int]($t.Left + $t.Width/2)),$([int]($t.Top + $t.Height/2))"
  Click ([int]($t.Left + $t.Width / 2)) ([int]($t.Top + $t.Height / 2)) -Right
  Start-Sleep -Milliseconds 500
  if ($Dump) { Dump-Popups; if ($ScreenShot) { Shot $ScreenShot }; $ok = $false; $entries = @() }
  for ($k = 0; $k -lt $entries.Count; $k++) {
    $name = $entries[$k]
    $r = Find-InPopups $name
    if (-not $r) { "menu entry not found: $name"; $ok = $false; break }
    $x = [int]($r.Left + $r.Width / 2); $y = [int]($r.Top + $r.Height / 2)
    if ($k -eq $entries.Count - 1 -and $ScreenShot) {
      [void][Mx]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 500   # hover: the entry highlighted in the picture
      Shot $ScreenShot; "screenshot $ScreenShot"
    }
    "click '$name' at $x,$y"
    Click $x $y
    Start-Sleep -Milliseconds 600
  }
}
if (-not $ok) { [void][Mx]::SetCursorPos(10, 10); [System.Windows.Forms.SendKeys]::SendWait('{ESC}') }
if ($Desk) { & $Desk free "메뉴 조작 끝 — 결과를 확인합니다" --step $Step }
if (-not $ok) { exit 1 }
