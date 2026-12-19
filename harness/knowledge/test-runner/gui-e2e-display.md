# GUI e2e 화면 배치: Debug GUI는 보조 모니터에서 최대화로

> 운영자 지침 (2026-11-03): AgentZero Debug GUI를 띄워 e2e 검증을 할 때, 보조 모니터가
> 있으면 그 모니터에서 **최대화**로 시작해 진행한다. 운영자가 작업하는 주 화면과 겹치지
> 않게 테스트 화면을 보조 모니터로 떼어 두려는 것이다. 이 지침은 그 다음 e2e부터 적용한다.

## 규칙

1. Debug GUI(`Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe`, WPF Debug도 같다)를
   `Start-Process … -PassThru`로 띄우면 **곧바로** 배치 스크립트를 실행한다.

   ```powershell
   $p = Start-Process $exe -PassThru
   & Docs/scripts/place-on-secondary-monitor.ps1 -ProcessId $p.Id
   ```

   - 보조 모니터는 주 모니터가 아닌 것 중 왼쪽부터 첫 번째다. 창을 복원(restore)한 뒤 작업 영역
     안으로 옮기고 최대화한다.
   - 모니터가 하나면 창을 그대로 두고 "single monitor"를 출력한다. 이때는 아래 **"모니터가 하나일 때 —
     숨은 가상 데스크톱"** 방식으로 띄운다 (Avalonia 기본 호스트).
2. 키 입력(SendKeys, `os_key_press`)을 보내려면 창을 활성화해야 한다. 활성화는 위치와 무관하게
   동작하지만, 운영자가 주 화면에서 타이핑하던 입력과 섞일 수 있으니 키 입력 단계는 짧게 끝낸다.
3. 스크린샷은 창 핸들 기준(PrintWindow)으로 찍는다. 화면 좌표 캡처는 보조 모니터 좌표(음수 X 등)를
   따로 계산해야 해서 틀리기 쉽다. 캡처하는 프로세스는 `SetProcessDPIAware()`를 먼저 호출해야 한다.
   그러지 않으면 배율이 걸린 모니터에서 창 오른쪽이 잘린 이미지가 나온다(2026-11-03 실측).
4. 검증이 끝나면 띄운 Debug GUI는 직접 종료한다(`Stop-Process -Id $p.Id`). 운영자가 쓰는 Store/릴리스판은
   건드리지 않는다. Debug 빌드는 뮤텍스, CLI 파이프, 데이터 프로필이 따로라서 나란히 떠 있어도 된다.

## E2E 워크스페이스는 `zero-test` (2026-12-08, 운영자 지침)

탭을 만들거나 시작·닫는 E2E는 **`zero-test` 워크스페이스에서만** 한다 — 운영자의 다른 워크스페이스(Debug 프로필에도
복사돼 있다)에 테스트 탭을 남기거나 그 탭들을 깨우지 않는다. 스크립트는 `workspace-list` 에서 이름으로 찾고
(`terminal-new zero-test <정의>`), 없으면 다른 워크스페이스로 대신하지 말고 멈춘다. 만든 탭은 끝에 닫는다.

## GUI 두 대가 필요한 E2E — Debug `--instance`, 서버 왼쪽 · 클라이언트 오른쪽 (2026-12-12, 운영자 지침)

AgentZero Cluster처럼 한 PC에 AgentZero 두 대가 필요한 테스트는 **Debug 빌드의 인스턴스 슬롯**으로 띄운다:
`AgentZeroLite.exe --instance srv`, `--instance cli` — 인스턴스마다 프로필(`AgentZeroLite-Debug-<이름>`), 뮤텍스, CLI
파이프, 창 제목(`-DEBUG [<이름>]`)이 따로다. 조작은 `-cli --instance <이름> …`. **Release는 하나로 고정**(파싱 코드가
`#if DEBUG` 안에만 있다).

- **배치는 2분할**: 보조 모니터 왼쪽에 서버, 오른쪽에 클라이언트 — 운영자가 둘을 같이 본다.
  `place-on-secondary-monitor.ps1 -ProcessId <pid> -Side Left|Right`. 스크립트는 모니터별 DPI 좌표(PMv2)로 계산한다 —
  실측: 주 모니터 200 %, 보조 150 %에서 시스템 DPI 좌표로 나누면 두 "반쪽"이 ~300px 겹쳤다. AgentZero 최소 폭
  820 DIP가 150 %에서 1230px라 1920px 모니터의 반(960px)보다 크다 → 서버는 왼쪽 끝, 클라이언트는 오른쪽 끝에 붙이고
  겹친 폭을 출력한다. 클라이언트가 미니 모드(640×460 DIP)로 줄면 다시 오른쪽 끝에 붙인다.
- **프로필은 빈 것으로**: 인스턴스 프로필을 미리 만들어 두면(폴더 존재) 릴리즈 데이터 시드가 일어나지 않는다 —
  운영자의 워크스페이스·에이전트 탭을 깨우지 않는다. 클라이언트에는 임시 폴더의 `zero-test` 워크스페이스 하나
  (`ClusterLiveTests.Prepares_a_test_profile_with_a_zero_test_workspace`를 `AGENTZEROLITE_PROFILE=Debug-cli`로)와 CMD 탭.
  끝나면 두 GUI와 두 프로필을 지운다.
- **루프백(127.0.0.1)으로**: 노드가 루프백이면 UDP도 루프백에 묶여 방화벽 프롬프트가 뜨지 않는다.
- **창 크기·캡처는 모니터별 DPI 인식으로 잰다**(`SetThreadDpiAwarenessContext(-4)` + `GetWindowRect` + 화면 복사).
  앱 안의 `window capture`는 DPI가 다른 모니터에서 그림이 어긋났다(창 960px인데 1256px 그림에 레이아웃이 잘린 듯 보임).
- PowerShell에서 헬퍼 함수 이름을 `Cli`로 짓지 말 것 — `cli`는 `Clear-Item` 별칭이라 별칭이 이긴다(실측: 모든 단계가
  "위치 매개 변수를 찾을 수 없습니다"로 실패). `Invoke-AzCli`처럼 동사-명사로.
- `window list`의 JSON은 비ASCII를 이스케이프한다(`■` → `■`) — 버튼 텍스트 검사는 그걸 감안한다.

스크립트: `Docs/scripts/cluster-two-gui-e2e.ps1`(pwsh). 실측 2026-12-12: 19/19 통과 — 입장, 미니 창 1256×851 →
982×746px, ■ Leave(UIA), 서버가 클라이언트의 실제 CMD 탭에 입력·화면 읽기, 서버 중지 → reconnecting → 재시작 →
자동 재연결, Leave 뒤 창 원래 크기, 재입장 → release.

## 디스코드 × 클러스터 E2E — 운영자의 설정으로 Debug가 인수 (2026-12-20, 운영자 지침)

클러스터 서버는 **하나**, 봇 토큰의 게이트웨이도 **하나**다. 그래서 운영자의 실제 클라이언트(rtx-note, MacMini)와 실제
디스코드로 검증할 때는 설치판(Store/릴리즈)이 둘 다 내려놓고 Debug가 받는다: 릴리즈에 `-cli discord stop` ·
`-cli cluster stop`(런타임만, 저장 설정은 그대로) → Debug 프로필(`AgentZeroLite-Debug`)에 릴리즈의 `chat-gateway-settings.json`
· `chat-bindings.json` · `cluster-settings.json` · `cluster-known-nodes.json` 복사(원래 것은 `e2e-backup-discord-cluster\`에) →
Debug GUI가 AutoStart/Enabled로 서버·봇을 올리고 클라이언트는 재시도 창 안에서 다시 붙는다. 같은 사용자 DPAPI라 봉인된 키·토큰이
그대로 열린다. **실제 클라이언트 탭에는 입력하지 않는다**(읽기만) — 입력·키 검증은 이 PC에 띄운 임시 클라이언트
(`--instance cli`, 빈 프로필 + `zero-test`)로. 끝나면 Debug 서버는 운영자가 디스코드에서 직접 볼 수 있게 남기고,
`-Restore`가 Debug를 내리고 프로필 파일을 되돌리고 릴리즈의 서버·봇을 다시 켠다. 스크립트: `Docs/scripts/discord-cluster-e2e.ps1`.

- **릴리즈를 끄지 못하면 아무것도 띄우지 않는다.** 실측(1차 실행): 스크립트 버그로 `-cli`가 빠져 릴리즈가 그대로인 채 Debug가
  떴다 — 클러스터는 포트가 막혀 실패했지만 봇은 1~2분 **둘이 동시에** 붙어 있었다. 지금은 1단계 확인이 실패하면 종료.
- PowerShell: `if`가 돌려준 원소 하나짜리 배열은 문자열로 풀린다 → `'-cli' + $args`가 문자열 결합(`-clicluster status`)이
  된다. `@(if …)` + `@($pre) + @($args)`로.
- 워크트리의 Debug exe는 방화벽 규칙이 없다 — LAN 주소로 서빙하면 Windows가 한 번 묻는다(허용해야 실제 클라이언트가 붙는다).
  실측: 그 창이 떠 있는 동안 프로세스를 끝내자 **인바운드 차단(Block) 규칙 두 개(Private)**가 남았고, 다음 실행에서 서버는
  `serving`인데 rtx-note·MacMini는 `known`에서 움직이지 않았다(같은 PC의 임시 클라이언트는 로컬이라 붙음). 확인:
  `Get-NetFirewallApplicationFilter | ? Program -match '<worktree>'` → Action Block. 바꾸려면 관리자 권한.
- **GUI는 WMI로 띄운다**(`Invoke-CimMethod Win32_Process Create`). 에이전트의 백그라운드 셸에서 `Start-Process`로 띄운 GUI는
  셸의 콘솔 플래그("Ctrl+C 무시")를 물려받고, 탭 안의 프로그램이 다시 물려받는다 — 실측: 원격 `Interrupt`도, 클라이언트 자신의
  `terminal-key ctrlc`도 CMD의 ping을 멈추지 못했다. 같은 클라이언트를 WMI로 띄우자 `Control-C` `^C`로 멈췄다. 사람이 시작
  메뉴로 띄운 앱에는 없는 일이니 Ctrl+C 실패를 기능 결함으로 읽기 전에 띄운 방식을 본다.
- 좁은 탭에서는 긴 프롬프트 뒤의 명령 줄이 접힌다(`echo PR` / `OBE-123`) — 화면에서 마커를 셀 때는 출력 **줄**(`(?m)^마커$`)로.

## 모든 E2E는 agent-desk-test와 함께 (2026-12-06, 운영자 지침)

GUI를 띄우는 E2E는 **헤드리스(CLI)든 실제 마우스든 예외 없이** `agent-desk-test` 패널을 함께 돌린다 — 운영자가
지금 E2E가 도는지, 손대도 되는지, 무엇이 통과했는지를 화면 구석에서 본다(헤드리스 스마트 분할 검증을 패널 없이
돌렸다가 "도입한 e2e 테스트툴 왜 안 씀?" 지적을 받음).

```powershell
$desk = "Project/AgentDeskTest/bin/Debug/net10.0/agent-desk-test.exe"
& $desk show --title "<기능> · <헤드리스 CLI | 실제 마우스>"
& $desk say "헤드리스 검증 — 마우스·키보드는 써도 됩니다" --step "1/n"   # CLI 단계: 파랑
& $desk hands-off "…" --step "k/n"; …; & $desk free --step "k/n"      # 실제 입력 단계만: 빨강 → 초록
& $desk result pass|fail "<확인> — <관찰값>"                           # 확인마다 하나
& $desk done | fail "<한 줄 결론>"                                    # 요약이 남고, 포커스는 이 터미널로
```

판정은 스크립트가 관찰값으로 하고, 그 관찰값을 `result`에 그대로 적는다(요약만 봐도 무엇을 쟀는지 보이게).

## 헤드리스 검증 × 사람의 UX 검증 — 나눠서 진행 (2026-12-06, 운영자 지침)

- **개발 중에는 헤드리스로**: 단위 테스트 + `-cli` 동사(필요하면 숨은 데스크톱의 Debug GUI). 화면이 **잠겨
  있어도** 진행된다 — 실측: 잠금 화면(포그라운드 `Windows 기본 잠금 화면`) 상태에서 GUI 시작, 탭 생성,
  `terminal-move`, 재시작 후 순서 확인, `window capture`까지 모두 동작했다. 화면을 보는 테스트는 잠금 중에
  막히므로 개발 루프에 넣지 않는다.
- **최종 UX 검증은 사람이, 같은 화면에서**: 드래그 같은 손동작은 기능이 준비되면 Debug GUI를 **Main 데스크톱에
  그냥(`--desktop` 없이) 띄워** 운영자가 직접 해 본다. 데스크톱을 오가는 것은 UX 검증에는 불편하다(운영자 피드백).
- 기능마다 무엇이 헤드리스로 검증됐고 무엇이 사람 몫인지 보고에 나눠 적는다.
- **세 번째 단계 — 실제 마우스 교차 검증** (운영자가 허락할 때만): OS 입력으로 실제 드래그·클릭을 하고 결과를
  `-cli`로 다시 확인한다. 실제 입력 경로(포인터 캡처, 임계값, 드롭 계산)까지 검증하지만 그동안 마우스와 화면 앞자리를
  쓰고, 화면이 잠겨 있으면 못 한다. 이때도 `agent-desk-test`를 함께 띄운다(위 규칙) — 운영자는 패널이 빨강이면 손을
  떼고 초록이면 다시 쓴다("이제 움직여도 돼요"를 터미널 글로는 볼 수 없었다는 운영자 피드백).
  `show` → (단계마다) `hands-off` / `free` → `result pass|fail` → `done`. `done`이 요약을 남기고 포커스를 테스트를
  돌린 터미널로 돌려준다. 예제: `Project/AgentDeskTest/scripts/ui-drag.ps1`(UIA로 좌표만 읽고 실제 마우스로 드래그).
  실측(2026-12-06): AgentZero 탭 드래그 3회(같은 패널 2, 다른 패널 1) 모두 화면·CLI가 일치, 끝난 뒤 포커스 복귀 확인.
  메뉴는 `scripts/ui-menu.ps1 -Target <이름> -Path "항목>하위 항목"`(실제 우클릭·클릭). 스마트 분할 2/2 통과(2026-12-06).
  판정은 **시작 상태와 함께**: "패널 1개가 됐다"는 이미 1개였다면 아무것도 증명하지 않는다(한 번 그렇게 거짓 PASS가 났다).
  함정 셋: PowerShell 5 스크립트는 UTF-8 **BOM** 필수(없으면 cp949로 읽혀 조용히 실패), Avalonia 팝업 메뉴는 UIA에서
  **주인 창 아래**, 같은 이름(탭과 SESSIONS 칩)은 **가장 위의 것**. 소개용 캡처는 테스트 창 영역만 잘라 쓴다 — 전체 화면에는
  운영자의 다른 창(세션 이름, 코드)이 비친다.

## macOS에서 — 같은 패널, 접근성 트리로 실제 마우스 (2026-12-06)

패널은 macOS에서도 같은 명령으로 돈다(`Project/AgentDeskTest/bin/Debug/net10.0/agent-desk-test`, 이 맥은
`DOTNET_ROOT=$HOME/.dotnet` 필요). 실제 마우스 단계는 `scripts/ui-drag-mac.sh <앱|pid> <from> <to> --desk <exe> --step k/n`
(내부는 `scripts/mac-ui.swift`: `find`·`dump`·`click`·`drag`). 테스트를 돌리는 터미널에 **손쉬운 사용 권한**이 있어야
한다(`swift scripts/mac-ui.swift trusted` → yes). 실측: 샌드박스 테스트 번들(0.28.0)의 탭 드래그 3회 `-cli terminal-list`와
일치, `done`마다 포커스가 터미널로 복귀. 주의: 같은 번들 ID의 테스트 번들은 TestFlight판과 **데이터(컨테이너)를 같이 쓰므로**
탭 순서 같은 변경은 테스트 뒤 되돌린다. zsh에서는 `U="swift …"; $U`가 단어 분리되지 않으니 스크립트 파일로 실행한다.

## 모니터가 하나일 때 — 숨은 가상 데스크톱 (2026-12-06)

> 운영자 지침: 단일 모니터에서는 Windows 가상 데스크톱(Main / 테스트)을 쓴다. 테스트 앱은 테스트
> 데스크톱에서 돌고, 운영자의 화면·키보드·마우스는 **한 번도 넘어가지 않아야** 한다 — Playwright의
> headless처럼. 운영자는 보고 싶을 때만 데스크톱을 전환한다.

```powershell
$exe = "Project/AgentZeroAvalonia/bin/Debug/net10.0/AgentZeroLite.exe"
$p = Start-Process $exe -ArgumentList '--desktop','테스트' -PassThru   # 이름 또는 1부터의 번호
& $exe -cli window status                       # away=true 이어야 한다 (고정됨 + 화면 밖)
& $exe -cli window list                         # 열린 창(대화상자 포함)과 버튼들
& $exe -cli window press "Close terminal"       # 앱 안에서 버튼 클릭 — 입력·포커스 이동 없음
& $exe -cli window capture shot.png --title Resume   # 숨은 창도 PNG로
Stop-Process -Id $p.Id
```

규칙 (모두 실측에서 나왔다, Windows 11 26300):

1. **조작은 `-cli`로만.** SendKeys·마우스·`os_*` 입력, **UI Automation `InvokePattern`도 쓰지 않는다** —
   UIA Invoke는 누르기 전에 창을 활성화하고, 숨은 데스크톱의 창이 활성화되면 Windows가 운영자의
   화면을 그 데스크톱으로 넘긴다. 버튼은 `window press`(버튼 자신의 automation peer, 앱 안)로 누른다.
2. 앱은 **자기 창만** 옮길 수 있다(`IVirtualDesktopManager.MoveWindowToDesktop`, 남의 창은 거부). 그래서
   외부 스크립트가 아니라 `--desktop` / `-cli window desktop`으로 앱이 스스로 옮긴다. 데스크톱 목록·이름은
   레지스트리(`Explorer\VirtualDesktops`)에서 읽는다.
3. 숨은 창 캡처는 PrintWindow(`PW_RENDERFULLCONTENT`) — 화면 BitBlt로는 다른 데스크톱의 창이 안 찍힌다.
   `WindowsOsControl.Capture`가 cloaked 창이면 자동으로 이 경로를 쓴다.
4. 화면이 넘어가면: 앱 로그(`%LOCALAPPDATA%\AgentZeroLite-Debug\logs\app-log.txt`)의
   `[Desktop] '…' was activated while on a hidden desktop` 줄에 **호출 스택**이 있다. 지금까지 막은 경로는
   `Services/DesktopPin`의 주석에 있다(숨은 채 표시된 창의 활성화, 모달 종료 시 owner.Activate, 웹뷰 포커스,
   UIA Invoke). 새 경로가 나오면 같은 방식으로 막고 그 목록에 더한다.
5. 포그라운드·데스크톱 감시는 0.05초 간격 폴링으로 한다(GetForegroundWindow + 레지스트리
   `CurrentVirtualDesktop`). 검증 기준: 테스트 내내 포그라운드 pid와 현재 데스크톱이 운영자 것 그대로.

실측 (2026-12-06, 단일 모니터, 데스크톱 `Maiin` / `테스트`): 운영자 셸의 자식으로 띄운 Debug GUI
(포그라운드 권한을 물려받는 가장 불리한 조건)가 시작 → 질문 창 2개 → `press` 2회 → 캡처를 하는 45초 동안
포그라운드는 운영자의 창, 현재 데스크톱은 `Maiin`에서 바뀌지 않았다.

## 실측 기록

- 2026-11-03: Windows 11, 주 모니터 + `\\.\DISPLAY2`(주 모니터 왼쪽, 3840×2464 작업 영역, X = -3840).
  스크립트가 Debug GUI(pid 40320)를 옮겨 최대화했다. 출력: `maximized on \\.\DISPLAY2 at -3840,0 3840x2464`.
- 2026-12-15 (ADE-4 턴 기록 E2E, `Docs/scripts/turns-gui-e2e.ps1`, 16/16): **실제 Claude 탭을 쓰는 E2E의 함정 셋.**
  ① Claude Code 2.1의 폴더 신뢰 질문은 새 폴더에서 기본값이 `> No, exit` — Enter만 보내면 Claude가 끝나고 탭은 셸로
  돌아간다(프롬프트가 PowerShell 명령으로 실행됨). `terminal-key down` → 화면에서 `> Yes, I trust` 확인 → `enter`.
  ② `terminal-read --last N`의 N은 줄이 아니라 **문자** 수 — 질문 문구를 찾을 때는 화면 전체를 읽는다.
  ③ PowerShell 헬퍼를 `Git`으로 지으면 `git.exe`를 가려 자기 자신을 무한 호출한다(이름은 대소문자 무시, `Cli` 함정과 같은 종류)
  — `Invoke-RepoGit`처럼 동사-명사로. 보조 모니터 `\\.\DISPLAY2`(1920×1232 작업 영역, X = -1920)에 최대화.
