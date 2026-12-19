<#
.SYNOPSIS
  Discord gateway × AgentZero Cluster E2E (2026-12-20): the Debug build takes over as the cluster server and the Discord
  bot on the person's own settings, and the lobby lists — and drives — the clients' terminals.

.DESCRIPTION
  A cluster has ONE server and a bot token ONE gateway, so the installed (Store / release) AgentZero gives both up first:
  `-cli discord stop` and `-cli cluster stop` on the running release GUI — runtime only, its saved settings stay as
  they are. The Debug profile (%LOCALAPPDATA%\AgentZeroLite-Debug) gets the release's current Discord, thread-binding
  and cluster files (the Debug ones are backed up beside them first); the Debug GUI then starts serving and connects
  the bot on its own (AutoStart / Enabled), and the person's cluster clients reconnect to it inside their retry window
  (and are woken: WakeKnownOnStart).

  Checks, all over `-cli` (headless) with the agent-desk-test panel:
    1. release off  2. Debug server serving + bot connected  3. the real clients reconnect
    4. `discord lobby` (what /az ws posts): running tabs first, the clients' among them as "🔗 <node> ▸ <ws>/<tab>"
    5. `discord screen` of a running client tab (read only — the person's clients are never typed into)
    6. control on a throwaway client: a Debug `--instance cli` with an empty profile and a `zero-test` workspace joins
       the Debug server; `discord send` / `discord key` drive its CMD tab through the same path a thread does.
  The throwaway client and its profile are removed at the end. The Debug server is LEFT RUNNING so the person can try
  /az ws in Discord; `-Restore` stops it, puts the Debug profile's files back and turns the release's cluster and bot
  on again.

  The Debug exe of a new worktree has no firewall rule: Windows asks once when it serves on the LAN address — allow it
  (Private), or the real clients cannot reach it.

.EXAMPLE
  pwsh Docs/scripts/discord-cluster-e2e.ps1            # take over and test; the Debug server stays up
  pwsh Docs/scripts/discord-cluster-e2e.ps1 -Restore   # give the cluster and the bot back to the release
#>
param([switch] $Restore, [string] $OutDir = (Join-Path $env:TEMP 'az-discord-cluster-e2e'))
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root    = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$exe     = "$root\Project\AgentZeroAvalonia\bin\Debug\net10.0\AgentZeroLite.exe"
$desk    = "$root\Project\AgentDeskTest\bin\Debug\net10.0\agent-desk-test.exe"
$tests   = "$root\Project\ZeroCommon.Tests\ZeroCommon.Tests.csproj"
$la      = $env:LOCALAPPDATA
$relProf = "$la\AgentZeroLite"
$dbgProf = "$la\AgentZeroLite-Debug"
$cliProf = "$la\AgentZeroLite-Debug-cli"
$backup  = "$dbgProf\e2e-backup-discord-cluster"
$files   = @('chat-gateway-settings.json', 'chat-bindings.json', 'cluster-settings.json', 'cluster-known-nodes.json')
New-Item -ItemType Directory -Force $OutDir | Out-Null
$wsDir   = "$OutDir\zero-test"
$fails   = 0

# The installed GUI's exe — each exe reaches only its own kind of GUI (a Debug exe only a Debug GUI).
$relExe = (Get-Process AgentZeroLite -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -notmatch '\\bin\\Debug\\' } | Select-Object -First 1).Path

function Invoke-Az([string]$which) {
    $target = if ($which -eq 'rel') { $relExe } else { $exe }
    # @(…) around the if: a one-element array returned from an if is unrolled to a string, and '-cli' + $args is then
    # string concatenation — measured: the exe got "-clicluster status", started as a GUI and said "already running".
    $pre = @(if ($which -eq 'cli') { '-cli', '--instance', 'cli' } else { '-cli' })
    $out = Join-Path $OutDir "cli-$which.txt"
    Start-Process -FilePath $target -ArgumentList (@($pre) + @($args)) -NoNewWindow -Wait -RedirectStandardOutput $out | Out-Null
    (Get-Content $out -Raw -Encoding utf8 -ErrorAction SilentlyContinue) -replace '\s+$', ''
}
function Json([string]$text) { try { $text | ConvertFrom-Json } catch { $null } }
function Check([bool]$ok, [string]$what) {
    if ($ok) { & $desk result pass $what } else { & $desk result fail $what; $script:fails++ }
    "{0}  {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $what
}
function WaitUntil([scriptblock]$cond, [int]$seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 1000 }
    return $false
}
function DebugGui { Get-Process AgentZeroLite -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } }

# A GUI started from this script inherits its console flags — under an agent's background shell that includes
# "ignore Ctrl+C", and every tab's program inherits it in turn: measured, Ctrl+C (also typed locally with
# terminal-key) did not stop a ping in the test client's CMD. Started through WMI (its host is the parent) the same
# key printed "Control-C ^C". So both GUIs start there. Returns the process id.
function Start-Gui([string]$arguments) {
    $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$exe`" $arguments".Trim() }
    if ($r.ReturnValue -ne 0) { throw "Win32_Process.Create returned $($r.ReturnValue)" }
    [int]$r.ProcessId
}

# ── -Restore: the Debug server goes, the release takes the cluster and the bot back ──
if ($Restore) {
    $g = DebugGui | Where-Object { $_.MainWindowTitle -notmatch '\[cli\]' }
    if ($g) { Stop-Process -Id $g.Id; Start-Sleep -Seconds 3; "Debug GUI stopped ($($g.Id))" }
    if (Test-Path $backup) {
        foreach ($f in $files) {
            Remove-Item "$dbgProf\$f" -ErrorAction SilentlyContinue
            if (Test-Path "$backup\$f") { Copy-Item "$backup\$f" "$dbgProf\$f" }
        }
        Remove-Item $backup -Recurse -Force
        "Debug profile files restored"
    }
    if (-not $relExe) { "the release GUI is not running — start it; its saved settings start the cluster and the bot"; exit 0 }
    "release cluster: " + (Invoke-Az rel cluster start)
    "release discord: " + (Invoke-Az rel discord start)
    exit 0
}

if (-not $relExe) { "the release GUI is not running — nothing to take over"; exit 1 }
if (DebugGui) { "a Debug GUI from this build is already running — stop it first"; exit 1 }
if (Test-Path $cliProf) { "$cliProf exists — a throwaway client profile is created here; remove the old one first"; exit 1 }

& $desk show --title 'Discord × Cluster · Debug 서버로 인수 · 헤드리스 CLI'

# ── 1. the release gives up the server and the bot (runtime only) ──
& $desk say '릴리즈의 클러스터 서버·디스코드 끄기 (설정은 그대로)' --step '1/6'
$relCluster = Json (Invoke-Az rel cluster status)
$serverAddr = $relCluster.address
$ds = Json (Invoke-Az rel discord stop)
$cs = Json (Invoke-Az rel cluster stop)
$releaseOff = $ds.connection -eq 'disconnected' -and $cs.state -eq 'off' -and $serverAddr
Check $releaseOff "릴리즈 off — discord=$($ds.connection), cluster=$($cs.state) (주소였던 곳 $serverAddr)"
# Never two servers or two bots: without the release off, nothing else starts.
if (-not $releaseOff) { & $desk fail '릴리즈를 끄지 못해 중단 — Debug GUI는 띄우지 않음'; 'stopped: the release is still serving / connected'; exit 1 }

# ── 2. the Debug profile gets the release's settings; the Debug GUI serves and connects ──
& $desk say 'Debug 프로필에 현재 설정 복사 → Debug GUI 서버 + 봇' --step '2/6'
New-Item -ItemType Directory -Force $dbgProf, $backup | Out-Null
foreach ($f in $files) {
    if ((Test-Path "$dbgProf\$f") -and -not (Test-Path "$backup\$f")) { Copy-Item "$dbgProf\$f" "$backup\$f" }
    if (Test-Path "$relProf\$f") { Copy-Item "$relProf\$f" "$dbgProf\$f" -Force }
}
$srvPid = Start-Gui ''
WaitUntil { (Get-Process -Id $srvPid -ErrorAction SilentlyContinue).MainWindowHandle -ne 0 } 30 | Out-Null
& "$root\Docs\scripts\place-on-secondary-monitor.ps1" -ProcessId $srvPid -Side Left | Out-Null
$serving = WaitUntil { (Json (Invoke-Az dbg cluster status)).state -eq 'serving' } 90
$st = Json (Invoke-Az dbg cluster status)
Check $serving "Debug 서버 serving — $($st.address) (nodeId $($st.nodeId))"
$bot = WaitUntil { (Json (Invoke-Az dbg discord status)).connection -eq 'connected' } 60
$bs = Json (Invoke-Az dbg discord status)
Check $bot "Debug 봇 connected — threads=$($bs.threads)"

# ── 3. the person's clients come back to it ──
& $desk say '실제 클라이언트 재접속 대기 (방화벽 창이 뜨면 허용)' --step '3/6'
$back = WaitUntil { @((Json (Invoke-Az dbg cluster nodes)).nodes | Where-Object { $_.state -eq 'connected' }).Count -ge 2 } 180
$nodes = (Json (Invoke-Az dbg cluster nodes)).nodes
Check $back "클라이언트 재접속 — $(($nodes | ForEach-Object { "$($_.name)=$($_.state)" }) -join ', ')"
$real = @($nodes | Where-Object { $_.state -eq 'connected' } | ForEach-Object { $_.name })

# ── 4. /az ws: running first, the clients' among them ──
& $desk say '/az ws 카드 — 실행 중 우선, 클라이언트 탭 포함' --step '4/6'
$lobby = Json (Invoke-Az dbg discord lobby)
$lobby.text | Set-Content "$OutDir\lobby.txt" -Encoding utf8
$activeAt = $lobby.text.IndexOf('**▶ Active')
$stoppedAt = $lobby.text.IndexOf('**○ Not started')
Check ($activeAt -ge 0 -and ($stoppedAt -lt 0 -or $activeAt -lt $stoppedAt)) "실행 중 섹션이 먼저 ($activeAt < $stoppedAt)"
foreach ($n in $real) {
    $line = ($lobby.text -split "`n" | Where-Object { $_ -match [regex]::Escape("🔗 $n ▸") } | Select-Object -First 1)
    Check ([bool]$line) "카드에 $n 의 탭 — $line"
}
$options = @($lobby.selects | ForEach-Object { $_.options })
$remoteOpts = @($options | Where-Object { $_.value -match '~' })
Check ($remoteOpts.Count -gt 0) "선택 목록에 클라이언트 탭 $($remoteOpts.Count)개 (uid <node>~<uid>) / 전체 $($options.Count)"
$firstStopped = [array]::FindIndex([object[]]$options, [Predicate[object]] { param($o) $o.description -match 'not-started' })
$lastActive = [array]::FindLastIndex([object[]]$options, [Predicate[object]] { param($o) $o.description -notmatch 'not-started' })
Check ($firstStopped -lt 0 -or $lastActive -lt $firstStopped) "선택 목록도 실행 중 우선 (마지막 실행 중 $lastActive < 첫 미시작 $firstStopped)"

# ── 5. a running client tab's snapshot (read only) ──
& $desk say '클라이언트 탭 스냅샷 (읽기만)' --step '5/6'
$running = $remoteOpts | Where-Object { $_.description -notmatch 'not-started' } | Select-Object -First 1
if ($running) {
    $snap = Json (Invoke-Az dbg discord screen $running.value)
    $snap.text | Set-Content "$OutDir\remote-snapshot.txt" -Encoding utf8
    $keys = @($snap.buttons | Where-Object { $_.id -like 'az:key:*' }).Count
    Check ($snap.ok -and $snap.text -match [regex]::Escape($running.label.Replace('🔗 ', '')) -and $keys -ge 7) "스냅샷 $($running.label) — 헤더 일치, 키 버튼 $($keys)개, 줄 $(($snap.text -split "`n").Count)"
} else { Check $false '실행 중인 클라이언트 탭이 없음 — 스냅샷 확인 못 함' }

# ── 6. control, on a throwaway client of this PC ──
& $desk say '임시 클라이언트(--instance cli, zero-test)로 입력·키 제어' --step '6/6'
$relSettings = Get-Content "$relProf\cluster-settings.json" -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force $cliProf, $wsDir | Out-Null
$env:AGENTZEROLITE_PROFILE = 'Debug-cli'; $env:AGENTZERO_CLUSTER_LIVE_WORKSPACE = $wsDir
dotnet test $tests --no-build --filter 'FullyQualifiedName~Prepares_a_test_profile' --logger 'console;verbosity=normal' | Select-String 'profile ' | ForEach-Object { $_.Line.Trim() }
Remove-Item Env:AGENTZEROLITE_PROFILE, Env:AGENTZERO_CLUSTER_LIVE_WORKSPACE
# The key is copied sealed: the same user's DPAPI opens it in the Debug instance too.
[ordered]@{ Mode = 'Client'; NodeId = 'e2e-cli'; NodeName = 'e2e-cli'; BindAddress = ''; ServerPort = $relSettings.ServerPort;
    DiscoveryPort = $relSettings.DiscoveryPort; WakePort = 25529; ClusterKey = $relSettings.ClusterKey; ServerHost = $serverAddr;
    AutoStart = $false; WakeKnownOnStart = $false } | ConvertTo-Json | Set-Content "$cliProf\cluster-settings.json" -Encoding utf8NoBOM
$cliPid = Start-Gui '--instance cli'
WaitUntil { (Get-Process -Id $cliPid -ErrorAction SilentlyContinue).MainWindowHandle -ne 0 } 30 | Out-Null
& "$root\Docs\scripts\place-on-secondary-monitor.ps1" -ProcessId $cliPid -Side Right | Out-Null
WaitUntil { (Json (Invoke-Az cli cluster status)).ok } 60 | Out-Null
Invoke-Az cli terminal-new zero-test CMD | Out-Null
$tabUp = WaitUntil { (Invoke-Az cli workspace-list) -match '"started":true' } 30
Invoke-Az cli cluster start client | Out-Null
$joined = WaitUntil { (Json (Invoke-Az cli cluster status)).state -eq 'connected' } 60
Check ($tabUp -and $joined) "임시 클라이언트 zero-test CMD 시작 + 서버 접속 — state=$((Json (Invoke-Az cli cluster status)).state)"

$uid = $null
WaitUntil {
    $o = @((Json (Invoke-Az dbg discord lobby)).selects | ForEach-Object { $_.options }) | Where-Object { $_.label -like '*e2e-cli ▸ zero-test/CMD*' } | Select-Object -First 1
    $script:uid = $o.value; [bool]$o
} 30 | Out-Null
Check ([bool]$uid) "카드에 🔗 e2e-cli ▸ zero-test/CMD — uid=$uid"
if ($uid) {
    $mark = 'AZE2E-' + (Get-Random -Maximum 99999)
    $sent = Json (Invoke-Az dbg discord send $uid "echo $mark")
    # The output line, not a count: the echoed command wraps in a narrow tab ("echo PR" / "OBE-123", measured).
    $seen = WaitUntil { (Json (Invoke-Az dbg discord screen $uid)).text -match "(?m)^$mark\s*$" } 20
    Check ($sent.ok -and $seen) "discord send → 클라이언트 화면에 출력 줄 $mark"
    $own = Invoke-Az cli terminal-read 0 0
    Check ($own -match $mark) '클라이언트 자신의 터미널에도 같은 출력'

    Invoke-Az dbg discord send $uid 'ping -n 60 127.0.0.1' | Out-Null
    $pinging = WaitUntil { (Json (Invoke-Az dbg discord screen $uid)).text -match '127\.0\.0\.1' } 15
    Start-Sleep -Seconds 2
    $key = Json (Invoke-Az dbg discord key $uid Interrupt)
    $stopped = WaitUntil { (Json (Invoke-Az dbg discord screen $uid)).text -match '\^C|Control-C' } 15
    Check ($pinging -and $key.ok -and $stopped) 'discord key Interrupt → 클라이언트의 ping 중단 (^C)'
    $bad = Json (Invoke-Az dbg discord send 'nope~nope' 'echo x')
    Check (-not $bad.ok) "없는 원격 탭 입력은 거절 — $($bad.error)"

    # Right-click → Rename… sends the cluster's rename (the same command `cluster rename` sends).
    $tabUid = ($uid -split '~', 2)[1]
    $rn = Json (Invoke-Az dbg cluster rename e2e-cli $tabUid 'E2E Renamed')
    # workspace-list prints a table first and the JSON after '--- JSON ---'.
    $renamed = WaitUntil { (Json ((Invoke-Az cli workspace-list) -split '--- JSON ---')[-1]).workspaces.tabs.title -contains 'E2E Renamed' } 15
    $inLobby = WaitUntil { (Json (Invoke-Az dbg discord lobby)).text -match 'e2e-cli ▸ zero-test/E2E Renamed' } 15
    Check ($rn.ok -and $renamed -and $inLobby) "원격 이름 바꾸기 → 클라이언트 탭 'E2E Renamed', /az ws 카드에도 반영"
    $blank = Json (Invoke-Az dbg cluster rename e2e-cli $tabUid ' ')
    Check (-not $blank.ok) "빈 이름은 클라이언트가 거절 — $($blank.error)"
}

# A real client from before the rename command: it is named as the one to update, and nothing changes there.
$macTab = @($remoteOpts | Where-Object { $_.label -like '*MacMini*' }) | Select-Object -First 1
if ($macTab) {
    $parts = $macTab.value -split '~', 2
    $old = Json (Invoke-Az dbg cluster rename $parts[0] $parts[1] 'should-not-happen')
    $node = (Json (Invoke-Az dbg cluster nodes)).nodes | Where-Object { $_.node -eq $parts[0] }
    Check ((-not $old.ok) -and $old.error -match 'update AgentZero') "옛 클라이언트($($node.name)) 이름 바꾸기 → $($old.error)"
}

"--- server log ([Chat] / [Cluster])"
Get-ChildItem "$dbgProf\logs" -Recurse -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1 |
    ForEach-Object { Select-String -Path $_.FullName -Pattern '\[Chat\]|\[Cluster\]' } | ForEach-Object { $_.Line } | Select-Object -Last 25

# ── cleanup: the throwaway client only; the Debug server stays for the person's /az ws ──
Invoke-Az cli cluster stop | Out-Null
Stop-Process -Id $cliPid -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3
Remove-Item $cliProf, $wsDir -Recurse -Force -ErrorAction SilentlyContinue
if ($fails -eq 0) { & $desk done } else { & $desk fail "$fails check(s) failed" }
"fails=$fails  (Debug server left running: pid $srvPid — pwsh Docs/scripts/discord-cluster-e2e.ps1 -Restore gives everything back)"
