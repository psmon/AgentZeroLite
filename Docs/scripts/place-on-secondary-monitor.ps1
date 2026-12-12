<#
.SYNOPSIS
  Move a window to the secondary monitor and maximize it — how a Debug GUI under e2e test is
  kept off the operator's working screen (harness/knowledge/test-runner/gui-e2e-display.md).

.DESCRIPTION
  "Secondary" = the first non-primary monitor, left to right. With one monitor the window is
  left where it is and the script says so (exit 0 — a single-screen machine is not an error).
  Per-process DPI aware, so the coordinates are physical pixels on mixed-DPI setups.

  -Side Left / Right: the left or right half of that monitor instead of maximized — for a test with two
  GUIs (AgentZero Cluster: the server on the left, the client on the right) so the operator sees both.

.EXAMPLE
  $p = Start-Process $exe -PassThru
  & Docs/scripts/place-on-secondary-monitor.ps1 -ProcessId $p.Id

.EXAMPLE
  & Docs/scripts/place-on-secondary-monitor.ps1 -ProcessId $server.Id -Side Left
  & Docs/scripts/place-on-secondary-monitor.ps1 -ProcessId $client.Id -Side Right
#>
param(
    [Parameter(Mandatory)] [int] $ProcessId,
    [int] $TimeoutSeconds = 30,
    [ValidateSet('Full', 'Left', 'Right')] [string] $Side = 'Full'
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class AzPlace {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
}
"@
# Per-monitor DPI aware (v2) on this thread, so every monitor's coordinates are its own physical pixels. System-aware
# alone scales a monitor whose DPI differs from the primary's (measured: 200 % primary, 150 % secondary — the two
# "halves" overlapped by ~300 px). Older systems without the call fall back to system-aware.
if ([AzPlace]::SetThreadDpiAwarenessContext([IntPtr]::new(-4)) -eq [IntPtr]::Zero) { [AzPlace]::SetProcessDPIAware() | Out-Null }

# The main window appears a few seconds after the process starts.
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$hwnd = [IntPtr]::Zero
while ((Get-Date) -lt $deadline) {
    $proc = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if (-not $proc) { Write-Error "process $ProcessId is gone"; exit 1 }
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $hwnd = $proc.MainWindowHandle; break }
    Start-Sleep -Milliseconds 300
}
if ($hwnd -eq [IntPtr]::Zero) { Write-Error "no main window for $ProcessId within $TimeoutSeconds s"; exit 1 }

$secondary = [System.Windows.Forms.Screen]::AllScreens |
    Where-Object { -not $_.Primary } | Sort-Object { $_.Bounds.X } | Select-Object -First 1
if (-not $secondary) { Write-Output "single monitor — window left in place"; exit 0 }

$wa = $secondary.WorkingArea
[AzPlace]::ShowWindow($hwnd, 9) | Out-Null                       # SW_RESTORE: a maximized window ignores moves
if ($Side -ne 'Full') {
    $half = [int][Math]::Floor($wa.Width / 2)
    $x = if ($Side -eq 'Left') { $wa.X } else { $wa.X + $half }
    [AzPlace]::SetWindowPos($hwnd, [IntPtr]::Zero, $x, $wa.Y, $half, $wa.Height, 0x0014) | Out-Null   # NOZORDER|NOACTIVATE
    # A window may refuse to be that narrow (AgentZero's minimum is 820 DIP — at 150 % on a 1920-px monitor that is
    # more than half). Then keep it on its own edge: the left one at the left, the right one flush with the right,
    # so the two overlap as little as they can; the overlap is reported.
    Start-Sleep -Milliseconds 300
    $r = New-Object AzPlace+RECT
    [AzPlace]::GetWindowRect($hwnd, [ref]$r) | Out-Null
    $w = $r.R - $r.L
    if ($Side -eq 'Right' -and $w -gt $half) {
        $x = $wa.X + $wa.Width - $w
        [AzPlace]::SetWindowPos($hwnd, [IntPtr]::Zero, $x, $wa.Y, 0, 0, 0x0015) | Out-Null   # NOSIZE|NOZORDER|NOACTIVATE
    }
    $note = if ($w -gt $half) { " (min width ${w}px > half - overlaps the other side by $($w - $half)px)" } else { "" }
    Write-Output "$($Side.ToLower()) of $($secondary.DeviceName) at $x,$($wa.Y) ${w}x$($r.B - $r.T)$note"
    exit 0
}
[AzPlace]::SetWindowPos($hwnd, [IntPtr]::Zero, $wa.X + 40, $wa.Y + 40, [Math]::Max(800, $wa.Width - 80), [Math]::Max(600, $wa.Height - 80), 0x0014) | Out-Null   # NOZORDER|NOACTIVATE
[AzPlace]::ShowWindow($hwnd, 3) | Out-Null                       # SW_MAXIMIZE on the monitor it now sits on
Write-Output "maximized on $($secondary.DeviceName) at $($wa.X),$($wa.Y) $($wa.Width)x$($wa.Height)"
