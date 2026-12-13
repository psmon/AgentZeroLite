# KakaoTalk PC 제어 플러그인 제작 기법 — kakao-control (외부 저장소)

> 상태: 지식 전용 (2026-12-13). 제품 코드·에이전트·엔진에는 연결하지 않는다 — 운영자 규칙:
> "제작은 이 정원에서 지원하되, 하네스 계층에 섞지 말고 제작 기법 지식만 남긴다."
> 산출물: `C:\code\psmon\kakao-control` → https://github.com/psmon/kakao-control (public, MIT, 비공식)
> 설치: `/plugin install kakao-control --marketplace psmon/kakao-control`

## 무엇을 만들었나

Claude Code 플러그인 하나에 세 층이 들어 있다.

| 층 | 파일 | 역할 |
|---|---|---|
| 스크립트 | `plugins/kakao-control/scripts/kakao.ps1` + `KakaoNative.cs` | Windows PowerShell 5.1 `Add-Type`(C# 5)로 Win32 호출. 동사 하나 = JSON 한 줄 |
| 스킬 4종 | `skills/kakao-{chat,analyze,channel,consult}/SKILL.md` + 공통 `GUIDE.md` | 대화하기 / 분석 / 채널 검색 / 상담하기 |
| 허브(mod) | `hooks/register.tsx`, `types/index.d.ts`, `tests/hub.test.tsx` | 프롬프트 위 밴드 🔴 "키보드·마우스 사용 금지" / 🟢 "사용 가능", 상태줄, 토스트, `/kakao-hub` 패널 |

출발점은 이 저장소의 `ZeroCommon/Capture/Windows/WindowsChatCapture.cs`(카톡 = 클릭 + Ctrl+A/C, 스크롤 업,
클립보드 복원)와 `Os/WindowsOsControl.Activate`(ALT 탭 + AttachThreadInput)였다. 플러그인은 그것을 **실제
마우스·키보드 없이 창 메시지만으로** 다시 짰다 — 아래가 그 과정에서 측정한 것이다.

## 측정한 사실 (KakaoTalk PC, Windows 11 26300, 2026-12-13)

### 실행 환경

- **.NET 설치 없이**: `powershell.exe`(5.1)의 `Add-Type -TypeDefinition`은 Windows에 들어 있는 .NET Framework
  컴파일러(C# 5)를 쓴다. 문자열 보간, `out var`, 식 본문 멤버를 쓰면 안 된다.
- **`.ps1`은 BOM이 있는 UTF-8**이어야 한다. BOM이 없으면 5.1이 ANSI(cp949)로 읽어서 `'카카오톡'` 같은 리터럴이
  일치하지 않는다(실측: 메인 창 검색이 null).
- **한국어 OCR은 WinRT**(`Windows.Media.Ocr`)라서 `pwsh` 7에서는 불러올 수 없다 → `powershell.exe`로 고정한다.
- `Get-SearchRows` 같은 함수가 요소 1개짜리 배열을 반환하면 PowerShell이 배열을 풀어 버린다 → 반환값과
  결과 필드를 모두 `@(...)`로 감싼다(실측: JSON `rows`가 객체로 나옴).

### DPI — 좌표계를 하나로

- 카톡은 **System-DPI aware(192)** 다. 150% 보조 모니터에서는 DWM이 화면을 늘려 그린다.
- PowerShell(DPI 비인식) 상태에서는 사각형이 축소되고 PrintWindow 캡처가 잘린다. PMv2로 바꾸면 물리 픽셀이 되지만, 카톡은
  게시한 클릭의 lParam을 **자기 단위**로 해석하므로 1.33배 어긋난다.
- 해결: `SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(카톡 메인))`. 사각형, 클릭 좌표,
  PrintWindow 이미지가 **한 좌표계**가 되고, 캡처 이미지의 픽셀 좌표를 그대로 클릭 좌표로 쓸 수 있다.
- 동사가 시작할 때 맨 먼저 매칭한다. 매칭 전에 창을 하나라도 재면 잘린 캡처가 나온다(`capture -Room` 버그로 실측).

### 창 구조 (Spy)

```
EVA_Window_Dblclk "카카오톡"           (메인, 트레이에 있으면 hidden)
  EVA_ChildWindow  OnlineMainView_…
    EVA_Window ContactListView_…  → Edit(친구 검색), SearchListCtrl_…, ContactListCtrl_…
    EVA_Window ChatRoomListView_… → Edit(채팅 검색), SearchListCtrl_…, ChatRoomListCtrl_…
    EVA_Window MoreView_…
  EVA_ChildWindow_Dblclk LockModeView_… → Edit ×4 (PIN 잠금 — 보이면 모든 동사 거절)
EVA_Window_Dblclk "<방 이름>"          (채팅방)
  RICHEDIT50W                      입력창 (WM_GETTEXT: 비면 "메시지 입력", 채널 불가면 "대화할 수 없는 채팅방입니다.")
  EVA_VH_ListControl_Dblclk        메시지 목록
  Edit                             방 안 검색
```

### 무엇이 되고 무엇이 안 되나

| 하려는 것 | 됨 | 안 됨 |
|---|---|---|
| 숨은 메인 창 표시 | `ShowWindow(SW_SHOWNOACTIVATE)` — 포커스를 뺏지 않음 | 숨긴 창은 PrintWindow가 검정 |
| 탭 전환 | 사이드바 (32,56)/(32,116) ×(DPI/96) 위치에 **게시한 클릭** | 게시한 Ctrl+1/2 (스레드 키 상태를 맞춰도 무시) |
| 검색 | 뷰의 `Edit`에 `WM_SETTEXT` (크기 0×0이어도 필터가 걸림) | — |
| 결과 열기 | OCR로 찾은 행 좌표에 **게시한 더블클릭** | 검색창에 Enter → 항상 **첫 결과**를 연다(↓ 무시) — 엉뚱한 방을 열어 읽음 처리할 위험 |
| 목록 텍스트 | PrintWindow + **Windows OCR(ko)** (2558×1342에 ~170 ms) | WM_GETTEXT(길이 0), UI Automation(Pane 하나), MSAA(기본 프레임뿐) — 직접 그리는 목록 |
| 메시지 읽기 | 목록에 `AttachThreadInput` + `SetKeyboardState(Ctrl)` + 게시한 A/C → 클립보드. `[이름] [오후 4:23] 내용` + 날짜 줄 | — |
| 과거 기록 | 게시한 `WM_MOUSEWHEEL`로 **PC에 불러와진 범위**까지 — 실측(6인 단톡): `-Scroll 8`로 22일치 160개 | 맨 위의 **"지난 대화 보기"**: 게시한 클릭에도 실제 클릭에도 반응 없음 |
| 이미 열린 방 고르기 | 더블클릭 → 카톡이 **기존 창을 앞으로** 가져올 뿐 새 창이 없음 → 포그라운드 창, 또는 OCR 제목과 편집거리 ≤ 2인 열린 방으로 받음 | "새 창이 생겨야 열림"으로 판정하기(이미 열린 방은 "did not open"으로 실패했다 — 수정 37730cb) |
| 이름의 정확도 | 복사한 텍스트의 이름이 정답 — 같은 방에서 OCR은 멤버 이름의 한 글자를 다른 글자로 읽었고 복사는 정확했다 | 분석에 OCR 행 제목을 그대로 쓰기(검색·선택 단서로만 쓴다) |
| 입력 | `SendMessageW(WM_CHAR)` 한 글자씩 → 전송 버튼이 노랗게(활성) | `WM_SETTEXT`(카톡 내부 모델이 안 바뀜 → 회색 버튼, Enter를 누르면 지워지기만 함), `PostMessageA(WM_CHAR)`(한글이 깨짐) |
| 줄바꿈 | `SendMessage(WM_KEYDOWN VK_RETURN)` = 줄바꿈 | WM_CHAR 0x0A/0x0D는 버려짐. Post와 Send를 섞으면 순서가 뒤집힘 |
| 전송 | 방 오른쪽 아래에서 (35, 23.5)×(DPI/96) 위치의 **전송 버튼에 게시한 클릭**. 입력 직후 첫 클릭이 무시될 때가 있어 입력창이 빌 때까지 최대 3회 | Enter(Post·Send 모두) = 줄바꿈일 뿐 |
| 방 위치 | 카톡은 새 방을 **주 모니터**에 연다 → `SetWindowPos(NOACTIVATE)`로 메인 창이 있는 모니터 작업 영역의 오른쪽 위로 옮김 | — |
| 포커스 | 방을 열 때 포그라운드를 **가져감**(실측) → 원래 창에 `Activate`로 돌려줌 | — |
| 채널 | 친구 탭 검색 = 친구 + **추가한 채널**. 더블클릭하면 채널 채팅방이 열림 | 추가하지 않은 채널은 PC 앱에서 검색 경로를 못 찾음 → 웹(`site:pf.kakao.com`). 웹 채팅 페이지는 로그인과 클릭이 필요해 자동화하지 않음 |

### 손대지 말아야 하는 이유 (허브의 근거)

실제 입력은 쓰지 않지만 세 가지가 사람과 부딪친다. ① 방을 열 때 포커스를 가져간다. ② 읽기는 클립보드를
빌린다(텍스트만 복원되고 이미지는 복원 안 됨). ③ `SetKeyboardState`로 Ctrl을 누른 상태로 둔다. 그래서 "건드리는" 동사
(search/open/read/send/close/show/hide)가 도는 동안에는 `state.json`을 `phase: busy`로 두고, 허브가 🔴를 띄운다.

## mod(허브) 제작 기법

- **스킬과 mod를 한 플러그인에**: `hooks/hooks.json`의 `{ "modules": ["./register.tsx"] }`는 `skills/`와 함께
  있을 수 있다. 설치하면 둘이 같이 깔린다. 모듈이 로드되지 않아도 skills는 로드된다.
- **스킬이 활성화됐을 때만 작동**: `skill.prompt` 훅이 `e.pluginName === 'kakao-control'`일 때만 허브를
  켜고(atom `active`), 스킬 본문의 `{{KAKAO_PS1}}` / `{{KAKAO_ROOT}}`를 `$.plugin.root` 절대 경로로 치환한다.
  mod가 없을 때를 대비해 SKILL.md에는 "토큰이 그대로 보이면 base dir에서 `../../scripts/kakao.ps1`"이라는 안내를 남긴다.
- **도구 호출 감지**: `tool.call`에서 Bash/PowerShell 명령에 `kakao.ps1`이 들어 있으면 실행하는 동안 busy로 두고
  토스트를 띄운다. 상태 파일 폴링(800 ms, 활성일 때만)으로 단계(step)를 보여 준다. 다른 셸에서 실행한 것도 상태 파일로 잡힌다.
- **validate가 강제하는 형식**(실측 오류):
  - `$`는 **파일 최상위에 선언한 함수**에만 넘길 수 있다. `register` 안의 클로저 helper는 거절된다.
  - `atom({ plugin, key })`의 plugin과 key는 **문자열 리터럴**이어야 한다(상수 변수면 거절).
  - `$.env.get`의 이름도 리터럴이어야 한다.
- 테스트 키트: `on('fs.read'|'env.get'|'clock.every'|'clock.now'|'ui.status'|'skill.prompt', …)`로 엔진을 대신하고
  `$.skill.prompt({...})`로 스킬 호출을 재현한다. `$.ui.mount({ component: 'AbovePrompt', props: {..., view: {}} })`를
  terminal과 desktop에서 각각 그린다. `claude plugin test` 4/4, `claude plugin validate` 통과(마켓 포함).
- 타입 검사: 헤더의 tsconfig를 mod 폴더 **밖**에 두고 `npx -p typescript@5.7 tsc -p`.

## 공개 저장소로 낼 때

- `plugin-authoring`의 GitHub 절차를 따른다: 새 폴더(어떤 git 저장소 밖) → `git init` → 이력 없음 확인 →
  `scan_secrets` → staged 파일 검토 → `gh repo create --public --source . --push`.
- **검토에서 걸린 것**: 실측 예시에 들어간 실제 친구 이름과 사용자의 카톡 표시 이름(README, 테스트, 스킬 예문). 공개 전에
  `홍길동` / `Test Room`으로 바꿨다. 실측 로그·캡처 이미지는 저장소에 넣지 않는다(scratchpad에만 둠).
- 카카오 로고를 흉내 낸 아이콘은 만들지 않는다(validate 경고 ICON_MISSING은 감수). README에 "비공식, Kakao Corp.와 무관"을 적는다.

## 이 정원에 쓸 만한 것 (적용 안 함 — 후보)

- AgentZero `WindowsChatCapture.KakaoClipboardCapture`는 **실제** 클릭, 휠, Ctrl+A/C를 쓴다. 위 표의 게시
  메시지 방식(목록에 PostCtrlKey, PostWheel)으로 바꾸면 사람의 화면과 입력을 빼앗지 않는다. 바꾸려면 측정을 다시
  해야 하고, 결정은 운영자가 한다.
- `chat_read`의 카톡 경로도 같은 방식으로 바꿀 수 있다. 다만 DPI 컨텍스트 매칭을 같이 해야 한다(Avalonia 호스트는 PMv2).
