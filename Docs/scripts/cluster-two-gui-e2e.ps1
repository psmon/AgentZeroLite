<#
.SYNOPSIS
  AgentZero Cluster E2E with two Debug GUIs on one PC — a server and a client (M0043).

.DESCRIPTION
  Starts `AgentZeroLite.exe --instance srv` (server, left of the secondary monitor) and `--instance cli` (client,
  right), each in an EMPTY profile created here (nothing copied from the person's data; the client gets one
  `zero-test` workspace on a temp folder and a CMD tab). Then, all over `-cli --instance …`: server start,
  discovery, join → the client's mini form (window size measured per-monitor-DPI aware, the ■ Leave button through
  UI Automation), the server typing into the client's real tab and reading its screen, server stop → client
  reconnecting → server restart → automatic reconnect, ■ Leave → full window back, rejoin → release. Every check goes
  to the agent-desk-test panel. Both GUIs and both profiles are removed at the end.
  Loopback only (127.0.0.1): no firewall prompt. Needs the Debug builds of AgentZeroAvalonia, AgentDeskTest and
  ZeroCommon.Tests. Procedure: harness/knowledge/test-runner/gui-e2e-display.md.

.EXAMPLE
  pwsh Docs/scripts/cluster-two-gui-e2e.ps1
#>
param([string] $OutDir = (Join-Path $env:TEMP 'az-cluster-e2e'))
$ErrorActionPreference = 'Continue'
$root  = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$exe   = "$root\Project\AgentZeroAvalonia\bin\Debug\net10.0\AgentZeroLite.exe"
$desk  = "$root\Project\AgentDeskTest\bin\Debug\net10.0\agent-desk-test.exe"
$tests = "$root\Project\ZeroCommon.Tests\ZeroCommon.Tests.csproj"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$scratch = $OutDir
$la    = $env:LOCALAPPDATA
$srvProf = "$la\AgentZeroLite-Debug-srv"
$cliProf = "$la\AgentZeroLite-Debug-cli"
$wsDir = "$scratch\zero-test"
$key   = 'E2ET-ESTK-EY42'
$fails = 0
$guis = @()

function Invoke-AzCli([string]$inst) {
    $out = Join-Path $scratch "cli-$inst.txt"
    $p = Start-Process -FilePath $exe -ArgumentList (@('-cli', '--instance', $inst) + $args) -NoNewWindow -Wait -PassThru -RedirectStandardOutput $out
    (Get-Content $out -Raw -ErrorAction SilentlyContinue) -replace '\s+$', ''
}
function Check([bool]$ok, [string]$what) {
    if ($ok) { & $desk result pass $what } else { & $desk result fail $what; $script:fails++ }
    "{0}  {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $what
}
function WaitUntil([scriptblock]$cond, [int]$seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 700 }
    return $false
}
function Field([string]$json, [string]$name) { [regex]::Match($json, "`"$name`":`"?([^`",}]*)").Groups[1].Value }
# ── setup: two empty Debug profiles (nothing seeded from the person's data) ──
if ((Test-Path $srvProf) -or (Test-Path $cliProf)) { "instance profiles already exist — stop"; exit 1 }

New-Item -ItemType Directory -Force $srvProf, $cliProf, $wsDir | Out-Null
$env:AGENTZEROLITE_PROFILE = 'Debug-cli'; $env:AGENTZERO_CLUSTER_LIVE_WORKSPACE = $wsDir
dotnet test $tests --no-build --filter 'FullyQualifiedName~Prepares_a_test_profile' --logger 'console;verbosity=normal' | Select-String 'profile |통과|실패' | ForEach-Object { $_.Line.Trim() }
Remove-Item Env:AGENTZEROLITE_PROFILE, Env:AGENTZERO_CLUSTER_LIVE_WORKSPACE
[ordered]@{ Mode = 'Server'; NodeId = 'gui-srv'; NodeName = 'gui-srv'; BindAddress = '127.0.0.1'; ServerPort = 25520; DiscoveryPort = 25521; WakePort = 25522;
    ClusterKey = $key; ServerHost = ''; AutoStart = $false; WakeKnownOnStart = $true } | ConvertTo-Json | Set-Content "$srvProf\cluster-settings.json" -Encoding utf8NoBOM
[ordered]@{ Mode = 'Client'; NodeId = 'gui-cli'; NodeName = 'gui-cli'; BindAddress = '127.0.0.1'; ServerPort = 25520; DiscoveryPort = 25521; WakePort = 25523;
    ClusterKey = $key; ServerHost = '127.0.0.1:25520'; AutoStart = $false; WakeKnownOnStart = $false } | ConvertTo-Json | Set-Content "$cliProf\cluster-settings.json" -Encoding utf8NoBOM

& $desk show --title 'AgentZero Cluster · Debug GUI 2대 · 헤드리스 CLI'
& $desk say '헤드리스 검증 — 마우스·키보드는 써도 됩니다 (Debug GUI 2대는 보조 모니터)' --step '1/7'
foreach ($pair in @(@('srv', 'Left'), @('cli', 'Right'))) {
    $g = Start-Process $exe -ArgumentList @('--instance', $pair[0]) -PassThru
    $guis += $g
    & "$root\Docs\scripts\place-on-secondary-monitor.ps1" -ProcessId $g.Id -Side $pair[1]
}
$up = (WaitUntil { (Invoke-AzCli srv cluster status) -match '"ok":true' } 60) -and (WaitUntil { (Invoke-AzCli cli cluster status) -match '"ok":true' } 60)
Check $up 'Debug GUI 2대(--instance srv / cli)가 각자 파이프로 응답'

# Window rectangles in physical pixels (per-monitor DPI aware: the two monitors are 200 % and 150 %) and a real
# screen copy of that rectangle — the in-app capture is distorted across the DPI change.
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class AzWin3 {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
}
"@
function WinRect([int]$procId) {
    [AzWin3]::SetThreadDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
    $p = Get-Process -Id $procId; $p.Refresh()
    $r = New-Object AzWin3+RECT; [AzWin3]::GetWindowRect($p.MainWindowHandle, [ref]$r) | Out-Null
    [pscustomobject]@{ X = $r.L; Y = $r.T; W = $r.R - $r.L; H = $r.B - $r.T }
}
function Snap([int]$procId, [string]$file) {
    $r = WinRect $procId
    $bmp = New-Object System.Drawing.Bitmap $r.W, $r.H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.X, $r.Y, 0, 0, (New-Object System.Drawing.Size $r.W, $r.H))
    $bmp.Save($file); $g.Dispose(); $bmp.Dispose()
}
function Rs($r) { "{0}x{1}@{2},{3}" -f $r.W, $r.H, $r.X, $r.Y }

$cliPid = $guis[1].Id
Start-Sleep -Seconds 2
$before = WinRect $cliPid
$srvRect = WinRect $guis[0].Id
Check ($srvRect.X -lt $before.X -and ($srvRect.X + $srvRect.W) -lt ($before.X + $before.W)) "좌우 배치 (겹침 $([Math]::Max(0, $srvRect.X + $srvRect.W - $before.X))px) — 서버 $(Rs $srvRect) · 클라이언트 $(Rs $before)"

# ── the client's shell tab ──
& $desk say '클라이언트에 zero-test 셸 탭' --step '2/7'
$tn = Invoke-AzCli cli terminal-new zero-test CMD
$tabOk = WaitUntil { (Invoke-AzCli cli workspace-list) -match '"started":true' } 30
Check $tabOk "클라이언트 zero-test에 CMD 탭 시작 — $(Field $tn 'ok')"

# ── server up, client joins → mini form ──
& $desk say '서버 시작 → 클라이언트 입장 → 미니 모드' --step '3/7'
$s = Invoke-AzCli srv cluster start server
Check ((Field $s 'state') -eq 'serving') "서버 serving — $(Field $s 'address')"
$d = Invoke-AzCli cli cluster discover
Check ($d -match '"name":"gui-srv"') "클라이언트에서 서버 발견 — $(Field $d 'endpoint')"
Invoke-AzCli cli cluster start client | Out-Null
$conn = WaitUntil { (Field (Invoke-AzCli cli cluster status) 'state') -eq 'connected' } 40
$cs = Invoke-AzCli cli cluster status
Check $conn "클라이언트 connected — serverName=$(Field $cs 'serverName')"
Start-Sleep -Seconds 2
$mini = WinRect $cliPid
Check ($mini.W -le $before.W -and $mini.H -lt $before.H) "미니 창 — $(Rs $before) → $(Rs $mini)"
# flush with the right edge again, keeping the mini size (the monitor's right = the client's right before it shrank)
$m = WinRect $cliPid; $p = Get-Process -Id $cliPid; [AzWin3]::SetWindowPos($p.MainWindowHandle, [IntPtr]::Zero, $before.X + $before.W - $m.W, $m.Y, 0, 0, 0x0015) | Out-Null; Start-Sleep -Milliseconds 300
Snap $cliPid "$scratch\cluster-client-mini.png"
$wl = Invoke-AzCli cli window list
Check ($wl -match '(\\u25A0|■) Leave') "미니 띠에 ■ Leave 버튼 (UIA로 보임)"
$n = Invoke-AzCli srv cluster nodes
Check ($n -match '"name":"gui-cli"' -and $n -match '"state":"connected"') "서버 목록에 gui-cli connected"

# ── the server drives the client's real tab ──
& $desk say '서버가 클라이언트의 실제 터미널을 읽고 입력' --step '4/7'
$t = Invoke-AzCli srv cluster tabs gui-cli
$uid = [regex]::Match($t, '"Uid":"([^"]+)"').Groups[1].Value
Check ($uid.Length -gt 0) "원격 탭 목록 — uid=$uid"
$se = Invoke-AzCli srv cluster send gui-cli $uid echo cluster-e2e-ok
$seen = WaitUntil { (Invoke-AzCli srv cluster screen gui-cli $uid) -match 'cluster-e2e-ok' } 15
Check ($se -match '"ok":true' -and $seen) '원격 입력 → 원격 화면에 cluster-e2e-ok'
$cr = Invoke-AzCli cli terminal-read 0 0
Check ($cr -match 'cluster-e2e-ok') '클라이언트 자신의 터미널에도 같은 출력'
Invoke-AzCli srv cluster open | Out-Null
Start-Sleep -Seconds 3
Snap $guis[0].Id "$scratch\cluster-server-page.png"

# ── the server opens a terminal on the client, sees it in REMOTESPACE, and closes it ──
& $desk say '서버가 클라이언트에 새 터미널(PowerShell 5) 열기 → REMOTESPACE → 닫기' --step '4b/7'
$defs = Invoke-AzCli srv cluster defs gui-cli
Check ($defs -match '"Name":"PW5"' -and $defs -match '"Name":"CMD"') "원격 정의 목록 — $(([regex]::Matches($defs, '"Name":"([^"]+)"') | ForEach-Object { $_.Groups[1].Value }) -join ', ')"
$nw = Invoke-AzCli srv cluster new gui-cli zero-test PW5
$newUid = [regex]::Match($nw, '"uid":"([^"]+)"').Groups[1].Value
$two = WaitUntil { ([regex]::Matches((Invoke-AzCli cli workspace-list), '"started":true')).Count -ge 2 } 30
Check ($newUid.Length -gt 0 -and $two) "원격 새 터미널 — uid=$newUid, 클라이언트 탭 2개 실행"
Invoke-AzCli srv window press ▣ | Out-Null      # the activity bar's Terminals: the sidebar with REMOTESPACE
Start-Sleep -Seconds 5                           # one RemoteSpace poll (2 s) and a render
Snap $guis[0].Id "$scratch\cluster-server-remotespace.png"
$cl = Invoke-AzCli srv cluster close gui-cli $newUid
$one = WaitUntil { ([regex]::Matches((Invoke-AzCli cli workspace-list), '"Uid"|"uid"')).Count -le 1 -or -not ((Invoke-AzCli cli workspace-list) -match $newUid) } 20
Check ($cl -match '"ok":true' -and $one) '원격 탭 닫기 → 클라이언트에서 사라짐'
$cl2 = Invoke-AzCli srv cluster close gui-cli $newUid
Check ($cl2 -match '"ok":false') '이미 닫힌 탭 닫기는 거절'


# ── the server goes away and comes back within the window → the client reconnects on its own ──
& $desk say '서버 중지 → 클라이언트 재시도 → 서버 재시작 → 자동 재연결' --step '5/7'
Invoke-AzCli srv cluster stop | Out-Null
$rec = WaitUntil { (Field (Invoke-AzCli cli cluster status) 'state') -eq 'reconnecting' } 40
$rs = Invoke-AzCli cli cluster status
Check $rec "서버가 사라지자 reconnecting (retryUntil=$(Field $rs 'retryUntil'))"
Invoke-AzCli srv cluster start server | Out-Null
$back = WaitUntil { (Field (Invoke-AzCli cli cluster status) 'state') -eq 'connected' } 60
Check $back '서버 재시작 후 클라이언트 자동 재연결'

# ── the person at the client presses ■ Leave → full window back, the server hears "left" ──
& $desk say '클라이언트에서 ■ Leave → 전체 창 복귀' --step '6/7'
$pl = Invoke-AzCli cli window press ■ Leave
$off = WaitUntil { (Field (Invoke-AzCli cli cluster status) 'state') -eq 'off' } 30
Start-Sleep -Seconds 2
$after = WinRect $cliPid
Check ($pl -match '"ok":true' -and $off) "■ Leave → 클라이언트 off"
Check ([Math]::Abs($after.W - $before.W) -le 4 -and [Math]::Abs($after.H - $before.H) -le 4 -and [Math]::Abs($after.X - $before.X) -le 4) "창 원래대로 — $(Rs $before) → $(Rs $after)"
Snap $cliPid "$scratch\cluster-client-after-leave.png"
$left = WaitUntil { (Invoke-AzCli srv cluster nodes) -match '"state":"known"' } 30
Check $left '서버 목록: 떠난 클라이언트는 known(깨울 수 있음)'

# ── join again, then the server releases it ──
& $desk say '다시 입장 → 서버가 release' --step '7/7'
Invoke-AzCli cli cluster start client | Out-Null
$conn2 = WaitUntil { (Field (Invoke-AzCli cli cluster status) 'state') -eq 'connected' } 40
$rl = Invoke-AzCli srv cluster release gui-cli
$off2 = WaitUntil { (Field (Invoke-AzCli cli cluster status) 'state') -eq 'off' } 30
Start-Sleep -Seconds 2
$after2 = WinRect $cliPid
Check ($conn2 -and $rl -match '"ok":true' -and $off2) 'release → 클라이언트 off (재시도 없음)'
Check ([Math]::Abs($after2.W - $before.W) -le 4 -and [Math]::Abs($after2.H - $before.H) -le 4) "release 뒤 창 원래대로 — $(Rs $after2)"
Snap $cliPid "$scratch\cluster-client-after-release.png"

"--- srv log"; Get-ChildItem "$srvProf\logs" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { Select-String -Path $_.FullName -Pattern '\[Cluster\]' } | ForEach-Object { $_.Line } | Select-Object -Last 30
"--- cli log"; Get-ChildItem "$cliProf\logs" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { Select-String -Path $_.FullName -Pattern '\[Cluster\]' } | ForEach-Object { $_.Line } | Select-Object -Last 30

# ── cleanup: both test GUIs and their profiles (created here, nothing of the person's) ──
foreach ($g in $guis) { Stop-Process -Id $g.Id -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 3
Remove-Item $srvProf, $cliProf, $wsDir -Recurse -Force -ErrorAction SilentlyContinue
if ($fails -eq 0) { & $desk done } else { & $desk fail "$fails check(s) failed" }
"fails=$fails"
