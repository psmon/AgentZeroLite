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
