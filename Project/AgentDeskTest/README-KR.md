# agent-desk-test — E2E 진행 패널

> English: [README.md](README.md)

**실제 마우스와 키보드**를 움직이는 데스크톱 E2E 테스트가 도는 동안, 컴퓨터 앞의 사람은 손을 떼고 있어야 하고
언제 다시 써도 되는지 알아야 합니다. `agent-desk-test`는 테스트가 도는 동안 화면 오른쪽 아래에 항상 위로 떠서
바로 그것을 알려 주는 작은 패널입니다.

![E2E 테스트가 AgentZero의 탭을 드래그하는 중, 패널이 "마우스를 움직이지 마세요"라고 알림](docs/agentzero-tab-drag-e2e.png)

*실제 마우스로 확인한 AgentZero의 탭 드래그: 끌고 있는 탭은 흐려지고 놓일 자리에 막대가 표시되며, 패널은
"마우스·키보드 사용 금지"를 단계·경과 시간과 함께 보여 줍니다.*

테스트가 끝나면 요약을 보여 주고 ✕를 누를 때까지 남아 있으며, 포커스는 테스트를 시작할 때 앞에 있던 창
(보통 테스트를 돌린 터미널)으로 돌아갑니다.

![끝난 뒤의 요약: 2/2 통과](docs/panel-summary.png)

**AgentZero의 일부가 아닌 테스트 도구**입니다. 이 저장소의 어떤 것도 참조하지 않고 어떤 것도 이것을 참조하지
않으므로, 어떤 데스크톱 앱의 테스트에서도 쓸 수 있습니다. AgentZero의 테스트는 사용자 중 하나일 뿐입니다.

## 사용법

```powershell
agent-desk-test show --title "탭 드래그"          # 새 테스트: 패널 표시, 시계 시작, 앞에 있던 창 기록
agent-desk-test hands-off "T3 드래그" --step 1/2  # 빨강: 테스트가 마우스·키보드를 쓰는 중
#   … 앱 조작 …
agent-desk-test free --step 1/2                  # 초록: 이제 사람이 써도 됨
agent-desk-test result pass "드래그 1: [T1,T4,T3]" # 요약에 들어갈 확인 하나 (pass | fail)
agent-desk-test done                             # ✕를 누를 때까지 요약; 포커스는 "show" 때의 창으로
```

`say "…"`는 진행 상황(파랑), `fail`은 빨강으로 끝내기, `hide`는 바로 닫기, `focus-back`은 포커스만 되돌리기,
`status`는 상태 출력입니다. 모든 호출은 **스스로 끝날 때까지 기다리는** 콘솔 프로그램이라서, 스크립트가 부른
순서대로 적용됩니다.

## 동작 방식

- **프로토콜은 파일 하나**입니다. `%TEMP%\agent-desk-test\state.json`(`AGENT_DESK_TEST_HOME`으로 바꿀 수 있음)을
  명령이 쓰고(임시 파일에 쓴 뒤 덮어쓰기, 명명 뮤텍스 안에서), 패널은 1초에 다섯 번 읽습니다. OS와 상관없이 같고
  포트가 필요 없으며, 어떤 언어의 스크립트로도 쓸 수 있습니다.
- **패널은 포커스를 가져가지 않고, 테스트 중에는 클릭이 통과합니다.** Windows에서는
  `WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW`와 항상 위를 씁니다. 끝난 뒤에는 ✕를
  위해 클릭을 받지만, 여전히 포커스는 가져가지 않습니다.
- **패널은 같은 exe를 분리해서 띄운 것입니다**(`--panel`). Windows에서는 핸들 상속을 끄고 `DETACHED_PROCESS`로
  `CreateProcessW`를 부르므로, 콘솔 창이 뜨지 않고 명령 출력을 받는 호출자가 패널이 쥔 파이프 때문에 기다리는
  일도 없습니다.
- **OS마다 다른 부분은 `IDeskPlatform` 뒤에 있습니다**(포커스 없는 오버레이, 클릭 통과, 앞 창, 포커스 복귀).
  Windows는 구현돼 있고, macOS·Linux는 일반 구현(항상 위, 내용이 클릭을 받지 않음, 포커스 복귀는 아직 없음)으로
  돕니다. 다음은 `NSWindow.ignoresMouseEvents`와 X11의 빈 입력 영역입니다.

만들면서 실측한 것 (Windows 11, 빌드 26300): WinExe일 때는 명령이 바로 돌아와서 연달아 부른 150개가 동시에 돌며
파일을 두고 다퉜습니다. `FILE_SHARE_DELETE` 없이 읽는 쪽이 있으면 덮어쓰기가 *access denied*로 실패했고, 패널은
잠깐 못 읽은 순간을 "테스트 없음"으로 보고 닫혔습니다. 또 Windows는 앞에 나설 권한이 있는 프로세스에게만 포커스를
넘겨주므로, `focus-back`은 `SetForegroundWindow`가 거절되면 Alt를 한 번 눌렀다 떼고 다시 시도한 뒤 결과를
확인합니다.

스크립트가 배운 세 가지 (Windows PowerShell 5.1): UTF-8 **BOM**이 없는 스크립트는 시스템 코드페이지로 읽혀
한국어 문자열이 깨지고 조용히 실패하므로, 스크립트는 BOM을 붙여 저장합니다. Avalonia의 컨텍스트 메뉴와 하위 메뉴는
UI Automation에서 별도 창이 아니라 **주인 창 아래**에 나타납니다. 같은 이름이 두 번 나올 수 있으므로(탭과 사이드
목록의 칩) 가장 위에 있는 것을 씁니다.

## 빌드와 테스트

```bash
dotnet build Project/AgentDeskTest/AgentDeskTest.csproj -c Debug
dotnet test  Project/AgentDeskTest.Tests/AgentDeskTest.Tests.csproj     # 헤드리스: 프로토콜, 단계, 요약, 위치
```

`scripts/ui-drag.ps1`은 위 그림을 만든 Windows 예제입니다. 두 요소를 UI Automation 이름으로 찾고(읽기만),
패널을 hands-off로 바꾸고, 실제 마우스로 한쪽에서 다른 쪽으로 끌어 놓은 뒤 마우스를 돌려줍니다(`-Desk`, `-Step`,
`-ScreenShot`). `scripts/ui-menu.ps1`은 요소를 우클릭한 뒤 메뉴 경로를 따라 클릭합니다
(`-Path "Smart split>Main left + 4 in a grid"`). AgentZero의 스마트 분할을 이렇게 검증했습니다.

![Smart split 하위 메뉴가 열려 레이아웃이 미리보기로 그려진 AgentZero 탭 메뉴와, "사용 금지" 패널](docs/agentzero-smart-split-e2e.png)

`scripts/panel-check.ps1`은 패널 자체를 확인합니다. 확장 스타일, 포그라운드 창, 그리고 패널 중앙
아래의 창이 패널이 아니라 그 밑의 창인지(클릭 통과)를 봅니다.
