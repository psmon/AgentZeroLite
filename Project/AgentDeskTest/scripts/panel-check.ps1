param([string]$Out)
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class P {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern long GetWindowLongPtrW(IntPtr h, int i);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
}
"@
[void][P]::SetProcessDpiAwarenessContext([IntPtr]-4)
function Title($h) { $sb = New-Object Text.StringBuilder 128; [void][P]::GetWindowText($h, $sb, 128); $p = 0; [void][P]::GetWindowThreadProcessId($h, [ref]$p); "'$sb' (pid $p)" }
$h = [P]::FindWindow([NullString]::Value, 'agent-desk-test')
if ($h -eq [IntPtr]::Zero) { "panel: not found"; exit 1 }
$r = New-Object P+RECT; [void][P]::GetWindowRect($h, [ref]$r)
"panel rect: $($r.L),$($r.T) - $($r.R),$($r.B)  size $($r.R-$r.L)x$($r.B-$r.T)"
"exstyle: 0x{0:X8}" -f [P]::GetWindowLongPtrW($h, -20)
"foreground: " + (Title ([P]::GetForegroundWindow()))
$pt = New-Object P+POINT; $pt.X = [int](($r.L + $r.R) / 2); $pt.Y = [int](($r.T + $r.B) / 2)
$hit = [P]::GetAncestor([P]::WindowFromPoint($pt), 2)
"window under panel centre: " + (Title $hit) + $(if ($hit -eq $h) { "  <- the panel (NOT click-through)" } else { "  <- below the panel (click-through ok)" })
if ($Out) {
  $bmp = New-Object Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
  [void][P]::PrintWindow($h, $hdc, 2); $g.ReleaseHdc($hdc); $g.Dispose(); $bmp.Save($Out); "saved $Out"
}

