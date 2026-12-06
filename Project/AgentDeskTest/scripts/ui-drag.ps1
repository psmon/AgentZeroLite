param(
  [long]$Hwnd,
  [string[]]$Names = @('T1','T2','T3','T4','T5'),
  [string]$From,          # tab title to drag
  [string]$To,            # tab title to drop beside
  [ValidateSet('left','right')][string]$Side = 'right',
  [switch]$ListOnly,
  [string]$Desk = '',       # agent-desk-test.exe: shows hands-off / free while the mouse is used
  [string]$Step = '',
  [string]$Shot = '',
  [string]$ScreenShot = ''    # full-screen PNG just before the drop (the drag and the panel in one picture)          # PNG of the panel taken mid-drag (panel-check.ps1 beside this script)
)
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class G {
  [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
  [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
  [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
}
public static class M {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
}
"@
[void][M]::SetProcessDpiAwarenessContext([IntPtr]-4)   # per-monitor v2: physical pixels everywhere
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [Windows.Automation.AutomationElement]

function Get-Chips {
  $root = $A::FromHandle([IntPtr]$Hwnd)
  $btn = New-Object Windows.Automation.PropertyCondition ($A::ControlTypeProperty), ([Windows.Automation.ControlType]::Button)
  $all = $root.FindAll([Windows.Automation.TreeScope]::Descendants, $btn)
  $chips = @{}
  foreach ($b in $all) {
    $n = $b.Current.Name; $r = $b.Current.BoundingRectangle
    # tab title buttons sit in the strips near the top (the sidebar's SESSIONS chips have the same names)
    if ($Names -contains $n -and $r.Width -gt 0 -and $r.Height -lt 60) {
      if (-not $chips.ContainsKey($n) -or $r.Top -lt $chips[$n].Top) { $chips[$n] = $r }
    }
  }
  $chips
}

$chips = Get-Chips
$chips.GetEnumerator() | Sort-Object { $_.Value.Left } | ForEach-Object { "{0,-3} x={1,5} y={2,5} w={3,4} h={4,3}" -f $_.Key, [int]$_.Value.Left, [int]$_.Value.Top, [int]$_.Value.Width, [int]$_.Value.Height }
if ($ListOnly) { return }

if ($Desk) { & $Desk hands-off "$From 탭을 $To $Side 쪽으로 드래그합니다 — 마우스를 움직이지 마세요" --step $Step }
if ([M]::IsIconic([IntPtr]$Hwnd)) { [void][M]::ShowWindow([IntPtr]$Hwnd, 9) }
[void][M]::SetForegroundWindow([IntPtr]$Hwnd); Start-Sleep -Milliseconds 400
$chips = Get-Chips
$f = $chips[$From]; $t = $chips[$To]
if (-not $f -or -not $t) { "missing chip: from=$From to=$To"; exit 1 }
$x0 = [int]($f.Left + $f.Width / 2); $y0 = [int]($f.Top + $f.Height / 2)
# the gap: just inside the target title's right (or left) edge — past (or before) its middle
$x1 = if ($Side -eq 'right') { [int]($t.Right - 4) } else { [int]($t.Left + 4) }
$y1 = [int]($t.Top + $t.Height / 2)
"drag $From ($x0,$y0) -> $To $Side ($x1,$y1)"
[void][M]::SetCursorPos($x0, $y0); Start-Sleep -Milliseconds 150
[M]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 120   # left down
$steps = 25
for ($i = 1; $i -le $steps; $i++) {
  [void][M]::SetCursorPos([int]($x0 + ($x1 - $x0) * $i / $steps), [int]($y0 + ($y1 - $y0) * $i / $steps))
  Start-Sleep -Milliseconds 20
  if ($Shot -and $i -eq 12) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "panel-check.ps1") -Out $Shot | Out-Null }
}
Start-Sleep -Milliseconds 250
if ($ScreenShot) {
  Add-Type -AssemblyName System.Drawing, System.Windows.Forms
  $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
  $g = [Drawing.Graphics]::FromImage($bmp); $dst = $g.GetHdc(); $src = [G]::GetDC([IntPtr]::Zero)
  # SRCCOPY | CAPTUREBLT: layered windows (the panel) are drawn into the copy too
  [void][G]::BitBlt($dst, 0, 0, $b.Width, $b.Height, $src, $b.X, $b.Y, 0x00CC0020 -bor 0x40000000)
  [void][G]::ReleaseDC([IntPtr]::Zero, $src); $g.ReleaseHdc($dst); $g.Dispose()
  $bmp.Save($ScreenShot, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
[M]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)                                    # left up
Start-Sleep -Milliseconds 600
if ($Desk) { & $Desk free "드래그 끝 — 결과를 확인합니다" --step $Step }
"after:"
(Get-Chips).GetEnumerator() | Sort-Object { $_.Value.Top }, { $_.Value.Left } | ForEach-Object { "{0,-3} x={1,5} y={2,5}" -f $_.Key, [int]$_.Value.Left, [int]$_.Value.Top }

