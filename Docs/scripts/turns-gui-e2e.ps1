<#
.SYNOPSIS
  Turn checkpoints (ADE-4) E2E: a real Claude Code tab writes a file, the turn is recorded, the ⏱ Turn history
  window opens, and the turn is reverted — the folder's own git repository untouched throughout.

.DESCRIPTION
  Starts `AgentZeroLite.exe --instance turns` (Debug) in an EMPTY profile created here (nothing copied from the
  person's data), maximized on the secondary monitor. The profile gets one `zero-test` workspace on a temp git
  repository (one commit; nothing pre-approved, so the Write approval is answered on screen). Then, over
  `-cli --instance turns`: a Claude tab, its folder-trust question answered, one prompt that writes hello.txt;
  `turns list` until the turn is kept; `turns show`; `turns open` → the window (UI Automation list + capture);
  a later hand edit → `turns revert` refuses (conflict, nothing written) → `--force` puts the folder back. The repo's
  HEAD, refs, index and stash are compared before and after. Every check goes to the agent-desk-test panel.
  The GUI and the profile are removed at the end. Costs one short Claude turn.

.EXAMPLE
  pwsh Docs/scripts/turns-gui-e2e.ps1
.EXAMPLE
  pwsh Docs/scripts/turns-gui-e2e.ps1 -Hold 8     # a person watching: pause 8 s at each scene
#>
param([string] $OutDir = (Join-Path $env:TEMP 'az-turns-e2e'), [int] $Hold = 0)
$ErrorActionPreference = 'Continue'
$root  = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$exe   = "$root\Project\AgentZeroAvalonia\bin\Debug\net10.0\AgentZeroLite.exe"
$desk  = "$root\Project\AgentDeskTest\bin\Debug\net10.0\agent-desk-test.exe"
$tests = "$root\Project\ZeroCommon.Tests\ZeroCommon.Tests.csproj"
$inst  = 'turns'
$prof  = "$env:LOCALAPPDATA\AgentZeroLite-Debug-$inst"
$ws    = Join-Path $OutDir 'zero-test'
$fails = 0
$gui   = $null

function Invoke-AzCli {
    $out = Join-Path $OutDir 'cli.txt'
    Start-Process -FilePath $exe -ArgumentList (@('-cli', '--instance', $inst) + $args) -NoNewWindow -Wait -RedirectStandardOutput $out | Out-Null
    (Get-Content $out -Raw -Encoding utf8 -ErrorAction SilentlyContinue) -replace '\s+$', ''
}
function Check([bool]$ok, [string]$what) {
    if ($ok) { & $desk result pass $what } else { & $desk result fail $what; $script:fails++ }
    "{0}  {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $what
}
function WaitUntil([scriptblock]$cond, [int]$seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 1000 }
    return $false
}
function Pause-ForWatcher([string]$what) {
    if ($Hold -le 0) { return }
    & $desk say "보는 중 — $what ($($Hold)초)"
    Start-Sleep -Seconds $Hold
}
# Not "Git": PowerShell names are case-insensitive, so a function Git hides git.exe and calls itself forever.
function Invoke-RepoGit { & git.exe -C $ws @args 2>$null }
function RepoState { "HEAD=$(Invoke-RepoGit rev-parse HEAD)|refs=$((Invoke-RepoGit for-each-ref) -join ';')|stash=$((Invoke-RepoGit stash list) -join ';')|index=$((Invoke-RepoGit ls-files -s) -join ';')" }

# ── setup ────────────────────────────────────────────────────────────────────
if (Test-Path $prof) { "instance profile $prof already exists — stop"; exit 1 }
if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
New-Item -ItemType Directory -Force $prof, $ws | Out-Null
git -C $ws init -q
Set-Content "$ws\README.md" "turn checkpoint e2e`n" -Encoding utf8NoBOM
Set-Content "$ws\.gitignore" ".claude/`n" -Encoding utf8NoBOM
git -C $ws add -A; git -C $ws -c user.name=e2e -c user.email=e2e@local commit -q -m init
$env:AGENTZEROLITE_PROFILE = "Debug-$inst"; $env:AGENTZERO_CLUSTER_LIVE_WORKSPACE = $ws
dotnet test $tests --no-build --filter 'FullyQualifiedName~Prepares_a_test_profile' | Select-String '통과|실패|Passed|Failed' | ForEach-Object { $_.Line.Trim() }
Remove-Item Env:AGENTZEROLITE_PROFILE, Env:AGENTZERO_CLUSTER_LIVE_WORKSPACE
$repoBefore = RepoState

& $desk show --title 'ADE-4 턴 기록 · Debug GUI · 헤드리스 CLI'
& $desk say '헤드리스 검증 — 마우스·키보드는 써도 됩니다 (Debug GUI는 보조 모니터)' --step '1/6'
$gui = Start-Process $exe -ArgumentList @('--instance', $inst) -PassThru
& "$root\Docs\scripts\place-on-secondary-monitor.ps1" -ProcessId $gui.Id
Check (WaitUntil { (Invoke-AzCli workspace-list) -match 'zero-test' } 60) 'Debug GUI(--instance turns)가 응답하고 zero-test 워크스페이스가 보임'

# ── a Claude turn that writes a file ─────────────────────────────────────────
& $desk say 'zero-test에 Claude 탭 → 폴더 신뢰 → 파일 하나 쓰는 프롬프트' --step '2/6'
$tn = Invoke-AzCli terminal-new zero-test Claude
Check ($tn -match '"ok":true') "Claude 탭 시작 — $($tn.Substring(0, [Math]::Min(120, $tn.Length)))"
$screen = ''
$ready = WaitUntil {
    $script:screen = Invoke-AzCli terminal-read 0 0
    if ($script:screen -match "(?i)didn't start|isn't trusted") { return $true }
    if ($script:screen -match '(?i)\? for shortcuts|bypass permissions|accept edits|Try "') { return $true }
    # The folder-trust question defaults to "> No, exit" for a new folder (measured, Claude Code 2.1): Enter alone quits
    # Claude. Move to "Yes, I trust this folder", confirm on the screen that the cursor moved, then press Enter.
    if ($script:screen -match '(?i)Yes, I trust this folder') {
        if ($script:screen -match '>\s*No, exit') { Invoke-AzCli terminal-key 0 0 down | Out-Null; Start-Sleep -Milliseconds 800; return $false }
        if ($script:screen -match '>\s*Yes, I trust') { Invoke-AzCli terminal-key 0 0 enter | Out-Null; Start-Sleep 3 }
        return $false
    }
    return $false
} 90
$ready = $ready -and -not ($screen -match "(?i)didn't start|isn't trusted")
Check $ready 'Claude 입력 대기 화면'
Start-Sleep -Seconds 2
Invoke-AzCli terminal-send 0 0 'Create a file named hello.txt in the current folder containing exactly one line: hello from a turn. Do nothing else and do not run any command.' | Out-Null

& $desk say '턴 진행 — 파일 생성 승인(Blocked)도 턴 안에서 이어지는지' --step '3/6'
$list = ''
$approved = 0
$kept = WaitUntil {
    # The Write approval: the agent is Blocked mid-turn; answer with the default (Yes).
    $s = Invoke-AzCli terminal-read 0 0
    if ($approved -lt 3 -and $s -match '(?i)Do you want to (create|make this edit|proceed)') { Invoke-AzCli terminal-key 0 0 enter | Out-Null; $script:approved++; Start-Sleep 2 }
    $script:list = Invoke-AzCli turns list zero-test
    $script:list -match '"running":false' -and $script:list -match 'hello\.txt'
} $(if ($ready) { 240 } else { 5 })
$id = [regex]::Match($list, '"id":"([^"]+)"').Groups[1].Value
Check $kept "턴 기록 (승인 응답 $($approved)회, Blocked 동안 턴 유지) — id=$id, paths=$([regex]::Match($list, '"paths":\[[^\]]*\]').Value)"
Check ($list -match '"tab":"Claude') "턴의 탭 = Claude 탭"
Check (Test-Path "$ws\hello.txt") "hello.txt가 실제로 생김: $((Get-Content "$ws\hello.txt" -ErrorAction SilentlyContinue) -join ' ')"
$st = Invoke-RepoGit status --porcelain
Check (($st -join ';') -eq '?? hello.txt') "사람의 repo: 상태는 '?? hello.txt'뿐 — [$($st -join ';')]"

$show = Invoke-AzCli turns show $id
Check ($show -match '"path":"hello.txt","new":true') "turns show — hello.txt 새 파일"

# ── the window ───────────────────────────────────────────────────────────────
& $desk say '⏱ Turn history 창 열기 (turns open) → UIA 목록 · 캡처' --step '4/6'
$op = Invoke-AzCli turns open zero-test
Start-Sleep -Seconds 3
$wl = Invoke-AzCli window list
Check ($op -match '"opened":true' -and ($wl -match 'Turns \\u2014 zero-test|Turns — zero-test')) '창 "⏱ Turns — zero-test"가 창 목록에 있음'
$cap = Invoke-AzCli window capture "$OutDir\turn-window.png" --title 'Turns'
Check (Test-Path "$OutDir\turn-window.png") "창 캡처 — $OutDir\turn-window.png"
Pause-ForWatcher '턴 기록 창: 왼쪽 필터 · 가운데 턴 목록 · 오른쪽 hello.txt diff'
$op2 = Invoke-AzCli turns open zero-test
Start-Sleep -Seconds 2
$wl2 = Invoke-AzCli window list
Check (([regex]::Matches($wl2, 'Turns (\\u2014|—) zero-test')).Count -eq 1) '다시 열어도 워크스페이스당 창 하나'

# ── revert: refuses after a later edit, then --force ─────────────────────────
& $desk say '되돌리기 — 나중 편집이 있으면 거절, --force로 되돌림' --step '5/6'
Set-Content "$ws\hello.txt" "edited by the person after the turn`n" -Encoding utf8NoBOM
Pause-ForWatcher '턴이 끝난 뒤 hello.txt를 손으로 고침 — 이제 되돌리기 시도'
$rv = Invoke-AzCli turns revert $id
Check ($rv -match '"conflicts":\["hello.txt"\]' -and (Test-Path "$ws\hello.txt")) "충돌이면 아무것도 안 씀 — $($rv.Substring(0, [Math]::Min(140, $rv.Length)))"
Pause-ForWatcher '충돌이라 거절됨 — 파일은 그대로, 다음은 --force'
$rf = Invoke-AzCli turns revert $id --force
Check ($rf -match '"reverted":\["hello.txt"\]' -and -not (Test-Path "$ws\hello.txt")) '--force → 턴이 만든 hello.txt 삭제'
$repoAfter = RepoState
Check ($repoAfter -eq $repoBefore) '사람의 repo: HEAD·refs·stash·index 그대로'
Check (-not (Invoke-RepoGit status --porcelain)) 'git status 깨끗함 (턴 이전 상태)'
$list2 = Invoke-AzCli turns list zero-test
Check ($list2 -match '"reverted":\["hello.txt"\]') '턴 기록에 되돌린 파일이 남음'
Start-Sleep -Seconds 2
Invoke-AzCli window capture "$OutDir\turn-window-after-revert.png" --title 'Turns' | Out-Null
Pause-ForWatcher '되돌린 뒤의 창 — 턴에 되돌림 기록이 남음, 곧 정리'

# ── teardown ─────────────────────────────────────────────────────────────────
& $desk say '정리 — 탭·GUI·프로필' --step '6/6'
Invoke-AzCli terminal-key 0 0 ctrlc | Out-Null; Start-Sleep 1; Invoke-AzCli terminal-key 0 0 ctrlc | Out-Null
"--- [Turns] log"
Get-ChildItem "$prof\logs" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { Select-String -Path $_.FullName -Pattern '\[Turns\]' } | ForEach-Object { $_.Line } | Select-Object -Last 20
Copy-Item "$prof\checkpoints\journal\*.json" $OutDir -ErrorAction SilentlyContinue
if ($gui) { Stop-Process -Id $gui.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
Remove-Item -Recurse -Force $prof -ErrorAction SilentlyContinue
if ($fails -eq 0) { & $desk done "ADE-4 턴 기록 E2E 통과" } else { & $desk fail "ADE-4 턴 기록 E2E — 실패 $fails" }
"fails=$fails  (artifacts: $OutDir)"
exit $fails
