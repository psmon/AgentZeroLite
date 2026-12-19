# AgentZero Lite (Avalonia) — Microsoft Store 등록 가이드

Avalonia 호스트(`Project/AgentZeroAvalonia`)의 Windows 빌드를 Microsoft Store에 올리는 절차와 설계.
**현재 기준(2차 제출, 2026-10-02~)** 으로 쓰여 있고, 1차 제출과 반려의 기록, 공개 후 업데이트(5차·6차)는 §6에 있다.

> 2026-09 기준으로 확인한 사실: 개인·회사 개발자 계정 모두 등록비 무료(정부 신분증 + 셀피 인증),
> MSIX 제출은 Store가 Microsoft 인증서로 다시 서명하므로 코드 서명 인증서가 필요 없음,
> EXE/MSI 제출은 직접 산 Authenticode 인증서로 서명해야 함(자체 서명 불가).

---

## 0. 설계: 스토어판은 자기 데이터를 격리하고, 사용자가 실행한 도구는 격리하지 않는다

MSIX로 제출한다(Store가 무료로 서명·호스팅·자동 업데이트). MSIX 앱은 기본적으로 `%LOCALAPPDATA%`·`%APPDATA%`·
`HKCU`에 **새로** 만드는 것을 패키지 전용 저장소(`%LOCALAPPDATA%\Packages\<패키지>\LocalCache\…`)로 돌리고,
**앱이 띄운 자식 프로세스도 같은 격리를 받는다.** AgentZero는 이것을 두 갈래로 다룬다.

| 대상 | 동작 | 이유 |
|---|---|---|
| **스토어판 앱 자신의 데이터** (DB `agentZeroLite.db`, 설정 JSON, 로그) | **격리된다** (새 PC 기준) | 의도된 동작. 앱을 지우면 함께 지워지고, 다른 앱과 충돌하지 않으며, 특별 승인이 필요 없다. **WPF·일반 설치판과 데이터를 공유할 필요는 없다** |
| **터미널 탭과 설정의 설치 버튼이 실행하는 것** (셸, `npm install -g`, node, claude, codex, git…) | **격리되지 않는다** | 사용자의 작업이지 앱의 데이터가 아니다. 갇히면 "설치했는데 다른 터미널에선 없음", "앱을 지우니 도구도 사라짐"이 된다 |

두 번째 줄은 Windows의 **desktop app breakaway** 프로세스 정책으로 구현한다
(`ZeroCommon/Services/DesktopAppBreakaway.cs`): 패키지로 실행 중일 때만, 앱이 만드는 프로세스에
`PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY = ENABLE_PROCESS_TREE`를 붙여 그 프로세스와 자식들이 패키지 밖에서 돈다.

- 터미널 탭: `ConPtyHost`가 의사 콘솔 속성 옆에 이 속성을 넣는다.
- 설정의 설치 버튼: `AgentCliTools.RunInstallAsync` → `DesktopAppBreakaway.RunCapturedAsync`(같은 속성 + 출력 캡처).
- 패키지가 아닐 때(일반 설치판, WPF, 테스트): `IsPackagedProcess()`가 false라 아무것도 바뀌지 않는다.

참고: 이미 일반판을 쓰던 PC에서는 **기존** DB·설정 파일이 제자리에서 수정되므로(MSIX는 기존 파일 수정은 격리하지
않는다) 스토어판도 같은 파일을 쓰게 된다. 새 PC에서만 스토어판 데이터가 패키지 안에 따로 놓인다. 어느 쪽이든 문제없다.

필요한 제한된 기능은 `runFullTrust` 하나(ConPTY·named pipe·loopback 서버는 AppContainer에서 돌 수 없다).
`unvirtualizedResources`(가상화 전체 해제)는 쓰지 않는다 — 1차 제출에서 거부됐고(§6), 위 설계로 필요 없어졌다.

---

## 1. 사전 준비 — 사용자가 할 일

1. **Partner Center 개발자 계정** — <https://storedeveloper.microsoft.com> 에서 개인(또는 회사) 계정 가입.
   무료. 신분증 + 셀피 인증을 마치면 바로 Partner Center에 들어갈 수 있다.
2. **앱 이름 예약** — Partner Center → Apps and games → New product → **MSIX or PWA app** → `AgentZero Lite`.
3. **패키지 ID 값** — 예약한 앱 → Product management → **Product identity** 의 세 값(Name, Publisher,
   PublisherDisplayName)을 `.secret/msstore-identity.json`(git 제외)에 그대로 적는다. 대소문자·공백까지 일치해야 한다.
4. **개인정보 처리방침 URL** — 앱이 인터넷에 연결하므로 필수: **GitHub Pages의 HTML 페이지**
   https://psmon.github.io/AgentZeroLite/Home/privacy-policy.html
   (원본은 `Docs/privacy-policy.md`, 페이지는 `Home/privacy-policy.html`. GitHub의 `blob/…` 파일 보기 URL은
   "작동하는 웹 페이지가 아니다"로 반려됐다 — §6.)
5. **로컬 검증 환경**(§3) — Windows SDK(10.0.26100), **설정 → 시스템 → 개발자용 → 개발자 모드 켜기**,
   WACK 실행용 관리자 PowerShell.

---

## 2. 저장소 셋업

| 파일 | 역할 |
|---|---|
| `Project/AgentZeroAvalonia/msix/Package.appxmanifest` | MSIX 매니페스트 템플릿. `runFullTrust`, 실행 별칭 `AgentZeroLite.exe`(아무 셸에서 `-cli`), 최소 Windows 10 19041 |
| `Project/AgentZeroAvalonia/msix/Assets/*.png` | 타일·작업 표시줄 아이콘(44/150/310×150/StoreLogo 50, targetsize 24/48/256). `agentzero.ico`에서 생성 |
| `Project/AgentZeroAvalonia/msix/build-msix.ps1` | publish(win-x64 self-contained) → 스테이징 → ID 채우기(`.secret/msstore-identity.json`) → `makepri` → `makeappx pack`. `-Register`(개발자 모드 제자리 등록, `stage-dev` 폴더), `-Sign`(테스트 인증서 서명) |
| `Project/AgentZeroAvalonia/msix/store-listing/` | 스토어 등록 문구(`listing.md`), 300×300 로고, 스크린샷 |
| `Project/ZeroCommon/Services/DesktopAppBreakaway.cs` | 패키지 실행 감지 + breakaway 속성 + 설치 명령 실행기 (§0) |
| `Docs/privacy-policy.md` → `Home/privacy-policy.html` | 개인정보 처리방침 원본 → GitHub Pages로 게시되는 페이지 (둘을 함께 고칠 것. 배포: `doc-v*` 태그 또는 Pages 워크플로 수동 실행) |
| `.gitignore` | `/publish-msix/` (빌드 산출물), `/.secret/` |

**버전 규칙**: Store는 4자리 버전에서 첫 자리 0 금지, 마지막 자리 0 고정. 앱이 `0.x`라 MSIX 버전은
**메이저 + 1**: `0.25.1 → 1.25.1.0`, 나중의 `1.0.0 → 2.0.0.0`. 단조 증가만 지키면 된다. **제출마다 버전을 올린다** —
같은 이름·버전의 패키지가 제출 안에 남아 있으면 새 업로드가 0바이트에서 멈췄다(2차 제출 때 실측).

---

## 3. 빌드와 로컬 검증

```powershell
cd Project\AgentZeroAvalonia\msix

# (a) 개발자 모드에서 제자리 등록 — 서명 없이 패키지 상태로 실행해 본다 (dev ID, stage-dev 폴더)
./build-msix.ps1 -Register
#   시작 메뉴 "AgentZero Lite" 실행, 다른 터미널에서:
#   %LOCALAPPDATA%\Microsoft\WindowsApps\AgentZeroLite.exe -cli status
#   되돌리기: Get-AppxPackage -Name AgentZeroLite.Dev | Remove-AppxPackage

# (b) Store 업로드용 — ID는 .secret/msstore-identity.json에서 읽는다
./build-msix.ps1
#   → publish-msix\AgentZeroLite_<버전>_x64.msix  (이 파일을 업로드. 서명 불필요)

# (c) WACK — 관리자 PowerShell에서 (Store 인증과 같은 검사)
& "C:\Program Files (x86)\Windows Kits\10\App Certification Kit\appcert.exe" test `
  -appxpackagepath publish-msix\AgentZeroLite_<버전>_x64.msix -reportoutputpath publish-msix\wack.xml
```

패키지 상태에서 확인할 것:

- [ ] 터미널 탭에서 **새 폴더**를 만들면(셸 자신이든, 셸이 띄운 프로그램이든) **실제 경로**에 생기는가
      (`%LOCALAPPDATA%\Packages\<패키지>\LocalCache`에 생기면 breakaway가 안 먹은 것)
- [ ] 터미널 탭에서 `npm install -g <패키지>` 후 **앱 밖의** 터미널에서 그 명령이 보이는가
- [ ] 다른 셸에서 실행 별칭 `AgentZeroLite.exe -cli status` 가 동작하는가
- [ ] Settings → CLI Definitions → 에이전트 CLI 설치 확인·설치가 동작하는가
- [ ] 터미널 탭(xterm.js/WebView2)이 뜨는가 — WebView2 런타임 필요(§5)

### 로컬 검증 결과 (2차 방식, 2026-10-01, Windows 11 26200, 개발자 모드 등록 패키지)

| 실험 | 셸 자신이 만든 새 폴더 | 셸이 띄운 cmd가 만든 새 폴더 |
|---|---|---|
| breakaway 속성으로 만든 cmd (`Invoke-CommandInDesktopPackage` 안에서) | ✅ 실제 경로 | ✅ 실제 경로 |
| 속성 없음 (대조군) | ❌ 패키지 저장소 | ❌ 패키지 저장소 |
| **실제 패키지 앱의 터미널 탭** (`layout add` → `terminal-send`) | ✅ 실제 경로 | ✅ 실제 경로(`%APPDATA%`) |

| 그 밖의 점검 | 결과 |
|---|---|
| 실행 별칭 `-cli` | ✅ 별칭 전체 경로로 `-cli status`, `terminal-list`, `terminal-read` 동작 |
| 터미널 탭 + AgentOne 기본 CLI | ✅ `agent-one chat` TUI가 ConPTY/WebView2에서 정상 표시 |
| WACK (1차 업로드 패키지) | ✅ **OVERALL PASS**. 선택 항목 "차단된 실행 파일"만 FAIL — 셸 실행 참조. 터미널 호스트라 당연하고, 인증 메모에 설명했다 |

실측에서 배운 것:

- **기존 폴더에 쓰는 테스트는 격리 여부를 구별하지 못한다.** 이미 있는 폴더 안의 새 파일은 격리 상태에서도 실제 위치에
  써졌다. 차이는 **아직 없는 폴더**를 만들 때 나타난다 — 검증은 항상 새 폴더로 할 것.
- **PATH가 별칭을 가릴 수 있다.** 이 개발 PC는 PATH에 WPF Debug 빌드 폴더가 먼저 있어 셸의 `AgentZeroLite.exe`가 WPF로
  풀린다. Store 판만 설치한 사용자에게는 문제없지만, 개발 PC에서는 별칭 전체 경로로 테스트할 것.

---

## 4. Partner Center 제출

1. **Packages** — (b)의 `.msix` 업로드. 장치 패밀리: Desktop만. 자동화(CDP 파일 주입)는 기존 패키지와 이름이
   겹치면 멈추므로, 교체할 때는 버전을 올리고 직접 끌어다 놓는 것이 안전하다. 자동화한다면 Playwright
   `setInputFiles`가 아니라 CDP `DOM.setFileInputFiles`로, 경로는 슬래시로(50 MB 제한, §6 5차·6차 제출).
2. **Properties** — Category: *Developer tools / Utilities*. Privacy policy URL: §1-4. 웹사이트 = 저장소,
   지원 연락처 = `psmon@live.co.kr`(심사자가 직접 연락처를 요구했다). 생성형 AI 기능 선언 체크.
3. **Age ratings** — IARC 설문. "다운로드 외 콘텐츠 접근"(웹·AI 생성 텍스트)만 예. 결과 3+ / Everyone.
4. **Pricing and availability** — Free, 시장 선택.
5. **Submission options** — 제한된 기능 사유는 `runFullTrust` 하나(`listing.md`). 공개 보류(Publish now를 누를 때까지).
6. **Store listings** (en-us) — 설명·기능·키워드·지원 문구는 `listing.md`, 스크린샷은 `store-listing/screenshots/`.
7. **Additional Testing Information** — `listing.md`의 인증 메모(계정 불필요, breakaway 설명, WACK 선택 항목 설명).
8. 제출 → 인증(보통 수 시간~3 영업일). 통과하면 개요 화면에서 **Publish now**.

---

## 5. 알려진 이슈와 후속 과제

- **WebView2 런타임** (2026-11-03 처리): Windows 11과 대부분의 Windows 10에는 이미 있지만 보장되지 않는다
  (오래된 Windows 10, LTSC/Server, WSUS·오프라인 이미지). MSIX는 WebView2를 의존성으로 걸 수 없다.
  이제 런타임이 없으면 모든 터미널 탭이 이유를 보여 주고 **Install WebView2 runtime** 버튼을 제공한다
  (ZeroCommon `Platform/WebView2Runtime`). 버튼은 Microsoft 부트스트래퍼를 받아 Microsoft 서명을 확인하고,
  패키지 안에서는 breakaway 정책으로 `/silent /install` 을 실행한다. 다운로드 페이지 링크와
  `-cli webview2 status|install` 도 있다. 남은 확인: 개발자 모드로 등록한 패키지에서 런타임이 없는 PC를 대상으로
  breakaway 설치를 실측해야 한다(런타임이 있는 PC에서는 `AGENTZERO_FAKE_NO_WEBVIEW2=1` 로 배너와 흐름만 확인).
- **읽기 전용 설치 폴더** (9차 제출에서 처리): Store 판은 `C:\Program Files\WindowsApps\…` 에 설치되고, 코드는 설치 폴더를 읽기만 한다.
  워크스페이스 없이 연 터미널 탭은 이제 홈 폴더에서 시작한다(`PtyHostFactory` 의 `UsableCwd(spec.Cwd) ?? HomeFolder()`).
- **일반판과 동시 실행 불가**: 같은 단일 인스턴스 뮤텍스를 쓰므로 Store 판과 일반 설치판(WPF·Avalonia)을 동시에
  띄울 수 없다. 데이터 공유가 목적은 아니다(§0) — 한 PC에서 두 판을 같이 쓰는 경우는 고려하지 않는다.
- **자동 업데이트**: Store 판은 Store가 업데이트한다. GitHub 릴리스 판과 버전 번호 체계(§2)가 다르다는 점만 기억.
- **CI 자동화(후속)**: `avalonia-build.yml`에 MSIX 빌드를 붙이고 `msstore` CLI로 제출을 자동화할 수 있다.
- **arm64(후속)**: 지금은 x64만. arm64 publish를 더하면 `.msixbundle`로 묶는다.

---

## 6. 기록: 1차 제출과 반려 (2026-09-28 ~ 09-30)

1차 제출은 격리를 **전부 끄는** 방식이었다: 매니페스트에 `unvirtualizedResources` +
`desktop6:FileSystemWriteVirtualization=disabled` + `RegistryWriteVirtualization=disabled`. 당시 근거는
"DB·설정을 WPF·`-cli`와 공유해야 한다"와 "터미널에서 설치한 도구가 갇히면 안 된다" 두 가지였다. 앞의 것은 **필요 없는
요구였고**(스토어판은 자기 데이터를 따로 써도 된다), 뒤의 것은 breakaway로 해결된다 — 그래서 지금 설계(§0)가 됐다.

반려 리포트(10.6.3 Capabilities): *"unvirtualizedResources 요청은 제공된 정보로는 거부. 기능을 빼고 다시 제출하거나,
새/보강된 사유로 재검토를 요청하라. 유효한 지원 연락처 또는 개발자 웹사이트 URL을 포함할 것."* → 기능 제거 + 앱 수정
(`DesktopAppBreakaway`), 지원 연락처를 이메일로, 버전 `1.25.1.0`으로 2차 제출(2026-10-02).

1차 방식의 로컬 실측(참고): 가상화 해제 패키지에서는 새 폴더가 실제 경로에, 같은 패키지에서 가상화 설정만 뺀 대조군에서는
`LocalCache\Local`·`LocalCache\Roaming`으로 숨겨졌다 — 이 대조 실험이 2차 방식 검증의 바탕이 됐다.

### 2차 제출 반려 (2026-10-02 심사)

반려 리포트(10.5.1 Personal Information - Privacy Policy): *"개인정보 처리방침 링크가 작동하는 웹 페이지로 연결되지
않는다."* — 제공한 URL은 `https://github.com/psmon/AgentZeroLite/blob/main/Docs/privacy-policy.md`(GitHub의 저장소 파일
보기). 우리 쪽에서는 200이 나왔지만 심사 환경에서는 정식 웹 페이지로 인정되지 않았다. **제한된 기능에 대한 지적은 없었다**
(`unvirtualizedResources` 제거 + breakaway 방식은 통과한 것으로 보인다).

대응: 같은 내용을 HTML 페이지(`Home/privacy-policy.html`)로 만들어 GitHub Pages에 게시하고 URL을 교체, 같은 패키지
(1.25.1.0)로 3차 제출.

### 3차 제출 반려 (2026-10-05 심사)

반려 리포트(11.16 Live Generative AI Content): *"사용자 입력을 AI로 처리해 AI 모델이 만든 출력을 새 콘텐츠로 보여 주는
제품으로 보인다. 생성형 AI가 들어간 제품은 부적절한 AI 생성 결과를 사용자가 신고할 수단(예: Report an Issue)을
제공해야 한다."* (테스트 기기 Lenovo ThinkPad 450s) — **개인정보 처리방침과 제한된 기능에 대한 지적은 없었다**(2차 대응은 통과).
리포트 말미대로 정책이 바뀌면 이전 제출도 새 기준으로 다시 검사된다.

대응: AgentBot의 AI 답변 말풍선마다 **⚑ Report** 버튼 → "Report this AI answer" 패널(사유 4종 + 메모) → 답변을 인용한
메일(지원 연락처) 또는 GitHub 이슈를 **미리 채워서** 연다. 서버가 없으므로 보내는 것은 사용자다. 로직은 ZeroCommon
`Llm/AiContentReport`(WPF 봇 창도 같은 것을 쓸 수 있게), UI는 `AiReportViewModel` + `AgentBotView`. 버튼은 패널 제목
줄에 둔다 — 봇 창이 낮으면 아래 둔 버튼이 스크롤 밖으로 숨는 것을 실측했다. 인증 메모에 버튼 위치와 모델 없이 확인하는
방법(`-cli bot-chat`)을 적고, `1.25.2.0`으로 4차 제출(2026-10-07).

### 4차 제출 통과 (2026-10-08)

`1.25.2.0` 인증 통과 → Publishing. 네 번의 반려 사유가 모두 해소됐다: 10.6.3(`unvirtualizedResources` 제거 +
breakaway), 10.5.1(개인정보 처리방침을 GitHub Pages HTML로), 11.16(AI 답변 신고). Store ID `9NRHDFMD38H7`,
PFN `webnori.AgentZeroLite_7kv8x6xnmh6y0`. Store 딥링크·웹 URL은 공개가 끝나야 생긴다.

다음 제출 때 기억할 것: Partner Center의 패키지 업로드 화면은 112 MB MSIX에서 "Analyzing package"로 30분 넘게 멈춘 채
저장 버튼을 막았다 — 새로고침하면 패키지는 이미 서버에 있고 저장이 풀린다. 저장 후에는 개요 화면에서 이전 버전이
목록에서 빠졌는지 확인한다(첫 저장은 반영되지 않았다).

### 5차 제출 — 첫 업데이트 (1.25.3.0, 2026-10-09)

공개된 앱의 첫 업데이트. 내용은 OpenAI 추론 모델(gpt-5·o 계열)에서 최대 토큰 설정이 400을 내던 문제의 수정
(ZeroCommon `OpenAiCompatibleProvider`: OpenAI에는 `max_completion_tokens`, 추론 모델에는 temperature 생략).
업데이트 절차: 개요 화면 **Start update** → 새 Submission(이전 제출의 속성·등록 정보·연령 등급이 그대로 복사됨) →
Packages에 새 MSIX → Store listings(English)의 *What's new in this version* → **Submit for certification**.
나머지 항목은 Unchanged로 둔다. 인증 통과 후 **Publish now**를 눌러야 공개된다.

이번에 확인한 것:

- **버전이 version.txt에서 나오는 값보다 낮을 수 있다.** `version.txt`가 `0.25.1`인 채로 4차 제출을
  `-Version 1.25.2.0`으로 손으로 올렸기 때문에, 자동 값(`1.25.1.0`)은 이미 공개된 버전보다 낮았다. 이번에는
  `-Version 1.25.3.0`으로 빌드하고, 같은 날 WPF 릴리스를 `v0.25.3`으로 찍어 둘을 다시 맞췄다
  (WPF `0.25.x` = MSIX `1.25.x.0`). 다음 제출부터는 `version.txt`를 올리고 `-Version` 없이 빌드하면 된다.
- **Playwright(CDP 접속)로는 50 MB 넘는 파일을 넣을 수 없다** — `setInputFiles`가 "Cannot transfer files larger
  than 50Mb to a browser not co-located with the server"로 거부한다. 같은 PC의 브라우저라면 CDP
  `DOM.setFileInputFiles`(Runtime.evaluate로 `input[type=file]`의 objectId를 얻어 경로만 넘김)로 112 MB가
  45초 만에 올라가고 바로 Validated가 됐다. 이번에는 "Analyzing package"에서 멈추지 않았다.
- **이전 패키지는 직접 지우지 않아도 된다.** 더 높은 버전이 같은 고객을 덮으면 Packages 화면이 이전 패키지에
  "This package will be removed after you save this page"를 붙이고, 저장하면 빠진다(이번에는 첫 저장에 반영됐다).
  그 화면의 **Remove** 버튼은 *새* 패키지에 붙어 있으니 누르지 않는다.
- 로그인은 사람이 한다: 자동화 전용 프로필의 Edge를 `--remote-debugging-port`로 띄우고, 로그인 후
  `chromium.connectOverCDP`로 붙었다. 개요 화면의 섹션 링크는 클릭보다 `submissions/<id>/packages` 같은 URL로
  바로 가는 편이 안정적이었다.

### 6차 제출 — 두 번째 업데이트 (1.25.4.0, 2026-10-15)

5차 이후 Avalonia 호스트에 들어온 기능을 묶은 업데이트: Plugins 페이지(WPF 웹 플러그인 이식 — Voice Note,
Agent Band, Token Monitor/Remaining), Settings → Models(음악 분류·비전·화자 분리 모델 내려받기), Settings → Voice,
AI 모드의 MCP 서버, 사이드바 ACTIVE SESSIONS(에이전트 상태, 포커스 세션 강조), 오프라인 네트워크 드라이브 멈춤 수정.
`version.txt`를 `0.25.4`로 올리고 `-Version` 없이 빌드(147 MB). 매니페스트에 `DeviceCapability microphone`이
새로 들어갔고, 개인정보 처리방침을 같은 날 갱신(마이크·시스템 오디오, OpenAI 음성, MCP, 플러그인 설치·YouTube)한 뒤
제출했다. 절차는 5차와 같다 — Start update(Submission 3) → Packages → Store listings(English)의 *What's new*와
Product features 두 줄 → Submit for certification. 인증은 제출 당일 통과(Ready to publish) — 공개된 앱의
업데이트는 첫 제출과 달리 금방 끝났고, 공개는 **Publish now**를 눌러야 시작된다.

이번에 확인한 것:

- **`DOM.setFileInputFiles`의 경로는 슬래시로 넘긴다.** 백슬래시 경로가 명령 파일을 거치며 빠져
  (`C:codepsmon…msix`) 브라우저가 이름만 있고 0바이트인 파일을 만들었고, 업로드가 "0 Bytes / Uploading"에서
  멈췄다. `C:/code/…` 형태로는 154,411,714바이트 그대로 잡혔다. 먼저 빈 `input[type=file]`을 만들어
  `files[0].size`를 확인하면 업로드 전에 알 수 있다. 실패한 항목은 "Paused · Delete · Retry"로 남아 저장을 막으니
  **Delete**로 지운다.
- **"Analyzing package"가 다시 멈췄다**(147 MB, 20분+). 표에는 이미 v1.25.4.0이 1순위로 올라와 있었고, 새로고침하자
  패키지가 남아 있고 Save가 풀렸다(2차 제출 때와 같은 현상). 저장 후 개요에서 1.25.4.0 하나만 Validated.
- **인증 노트는 더 이상 Submission options에 없다.** 그 화면은 "Additional Testing Information 페이지에 적으라"는
  안내만 남았고, 노트는 제품 단위 페이지(`suppinfo/additionaltestinginfo`, 저장 버튼은 **Save description**)에 있다.
  기존 노트 끝에 마이크 안내 한 단락을 붙였다(`store-listing/listing.md`의 "About the microphone").

### 7차 제출 — 세 번째 업데이트 (1.25.5.0, 2026-10-16)

내용: 터미널을 별도 창으로 분리하고 다시 도킹(WPF의 Float / Dock — 탭 메뉴, 페인의 ⤢/⤡, Ctrl+Alt+F / D),
새 터미널의 첫 출력이 사라질 수 있던 문제 수정(`PtyOutputRelay`). 새 권한·데이터 흐름이 없어 인증 노트와
개인정보 처리방침은 그대로 두었다. Submission 4. 절차는 6차와 같고 이번에는 막힌 곳이 없었다 — 슬래시 경로로
넣기 전에 빈 `input[type=file]`로 크기를 먼저 확인했고(154,418,979바이트), 업로드 45초 후 표에 v1.25.5.0이
1순위로 올라왔고 Save가 바로 열렸다("Analyzing package"에서 멈추지 않음).

이번에 확인한 것:

- **로그인 탭이 하나 남아 있으면 탭 고르기가 틀어진다.** 만료된 로그인 페이지 URL에도
  `redirect_uri=…partner.microsoft.com…`이 들어 있어서, `url.includes('partner.microsoft.com')`가 로그인 탭을
  골랐다. `url.startsWith('https://partner.microsoft.com/')`로 고른다. 같은 이유로 "로그인 탭이 없어질 때까지"
  기다리는 감시는 남은 로그인 탭 때문에 끝나지 않았다.
- **"Sign in required" 문구가 DOM에 있다고 세션이 끊긴 것은 아니다.** 그 대화상자는 숨겨진 채 늘 들어 있다.
  세션은 개요 화면의 Submission 데이터가 읽히는지로 판단한다. 첫 Submit 클릭이 반영되지 않았던 것은 세션이
  아니라 클릭 직후 상태를 너무 일찍 읽은 것으로 보이며, 다시 눌러 In certification이 됐다.

### 8차 제출 — 네 번째 업데이트 (1.25.6.0, 2026-10-17)

내용: 코드 뷰(하단 패널 CODE 탭 — 워크스페이스 파일, VS Code TextMate 문법, 마크다운 렌더링 + Mermaid,
별도 창), 플러그인 별도 창 분리(항상 위·투명도·위치 기억), 탭 이름 변경 즉시 반영. Submission 5. 새 권한은 없지만
마크다운 미리보기가 문서에 적힌 https 이미지를 불러오므로 개인정보 처리방침에 행을 하나 더하고(`doc-v1.43.0`) 배포가
끝난 것을 확인한 뒤 제출했다. 같은 날 GitHub 릴리스 `v0.25.6`도 찍어 버전을 맞췄다. 패키지 157 MB(에디터·TextMate
문법·`libonigwrap`·Markdig 약 8 MB 증가). 업로드 45초, Save 바로 열림, 첫 Submit 클릭에 In certification.

### 9차 제출 — 다섯 번째 업데이트 (1.25.7.0, 2026-10-19)

내용: Claude Code / Codex 터미널이 열릴 때 그 에이전트가 폴더에 기록해 둔 세션을 골라 이어 열기(최신이 위,
"다시 묻지 않기"는 에이전트별), 사이드바의 git 워크트리(워크스페이스 아래 중첩 — Claude Code의
`.claude/worktrees`, Codex의 `$CODEX_HOME/worktrees` 포함), 작업 폴더에 닿지 못한 터미널은 홈 폴더에서 시작.
Submission 6. 새 권한·네트워크 흐름은 없지만 다른 프로그램의 파일(`.claude`·`.codex` 세션 파일, 워크스페이스의
`.git`)을 PC 안에서 읽으므로 개인정보 처리방침에 문단을 하나 더하고(`doc-v1.44.0`) 페이지 반영을 확인한 뒤 제출했다.
같은 날 GitHub 릴리스 `v0.25.7`. 패키지 157 MB, 업로드 약 60초, "Analyzing package"에서 멈추지 않음, 첫 Save에
1.25.6.0이 빠지고 1.25.7.0 하나만 Validated, 첫 Submit 클릭에 In certification.

이번에 확인한 것:

- **Store listings의 언어 링크는 접혀 있다.** 개요의 "Languages supported in packages"를 펼쳐야 English 링크
  (`submissions/<id>/listings?languageid=4`)가 DOM에 생긴다.
- **Product features 입력은 10칸만 보이고, 11번째부터는 "Add more"로 추가한다.** 이 "Add more"는 button도 link도
  아닌 텍스트라 역할로는 잡히지 않는다(`getByText('Add more', { exact: true })`). 입력 id는 `feature-<n>`,
  What's new는 `releaseNotes`.
- **태그 뒤에 macOS CI가 버그를 찾았다.** `/var/folders`가 `/private/var/folders`의 심볼릭 링크라 git이 기록한
  경로와 워크스페이스 경로 문자열이 달라 워크트리를 못 찾았다. Windows에는 해당 경로가 없어 동작이 같으므로
  패키지와 Windows 릴리스는 그대로 두고 수정만 main에 올렸다(f8e87da, ae76f01 — 경로를 링크까지 풀어서 비교; 다음 릴리스에 포함). 릴리스 태그 전에
  `Avalonia host — build & self-test`(macOS 포함)가 초록인지 먼저 보는 편이 낫다.

### 10차 제출 — 여섯 번째 업데이트 (1.25.8.0, 2026-10-19)

내용: ACTIVE SESSIONS의 에이전트 상태를 화면만이 아니라 에이전트 자신의 기록에서 읽는다 — Claude Code는
`~/.claude/sessions/<pid>.json`(busy / waiting / idle), Codex는 스레드 rollout의 `task_started` / `task_complete`.
작업 중에는 턴 내내 working, 질문은 waiting, 끝난 턴은 1초 안에 done(확인 전까지). 링크를 거친 워크트리 경로 수정.
Submission 7. 새 권한·네트워크 흐름은 없지만 상태를 읽으려고 Claude/Codex의 상태 파일과 **실행 중인 프로세스
목록**을 PC 안에서 읽으므로 개인정보 처리방침 문단을 넓히고(`doc-v1.45.0`) 반영을 확인한 뒤 제출했다. 같은 날
GitHub 릴리스 `v0.25.8`. 패키지 157 MB, 업로드 약 60초, 첫 Save에 1.25.7.0이 빠지고 1.25.8.0만 Validated, 첫 Submit
클릭에 In certification. Features는 ACTIVE SESSIONS 줄만 고쳤다(12줄 그대로).

이번에 바뀐 것: 멀티 OS CI(`avalonia-build.yml`)는 더 이상 push나 `v*` 태그로 돌지 않는다 — `ci-*` 태그나 수동 실행으로만.
이번 릴리스는 macOS 점검 없이 냈다(필요할 때 `ci-<버전>` 태그).

### 11차 제출 — 일곱 번째 업데이트 (1.25.9.0, 2026-10-22)

내용: 코드 뷰의 **GIT LOG** 탭(CODE 옆 — 워크스페이스의 최근 커밋 100개를 GitHub Desktop처럼 단순 목록으로, 로컬
`git log`로 읽음), 코드 뷰의 폴더 목록(크기·수정일·생성일, 상대/절대 경로 복사, 탐색기로 열기), 사이드바 우클릭(폴더
열기·경로 복사), 사이드바 스크롤과 접기 화살표. Submission 8. 새 권한·네트워크 흐름은 없지만 GIT LOG가 PC의 `git`을
워크스페이스 폴더에서 실행하므로 개인정보 처리방침 문단에 한 줄을 더하고(`doc-v1.47.0`) 반영을 확인한 뒤 제출했다.
같은 날 GitHub 릴리스 `v0.25.9` — 이번에는 태그 **전에** `ci-0.25.9`로 멀티 OS CI(macOS 포함)가 초록인 것을 먼저
봤다. 패키지 157 MB(149.87 MB), 업로드 약 60초, 첫 Save에 1.25.8.0이 빠지고 1.25.9.0만 Validated, 첫 Submit 클릭에
In certification. Features는 Code view 줄만 고쳤다(`feature-7`, 12줄 그대로). 당일 인증 통과, 게시는 운영자가 눌렀다.

**게시(Publish now)는 운영자가 한다.** 에이전트는 Submit for certification까지 하고 "인증 대기 중"으로 보고를
마친다. 인증 통과 후 운영자가 Partner Center에서 직접 게시하고 알려 준다 — 에이전트가 게시 버튼을 누르지 않는다.

이번에 확인한 것:

- **업로드가 시작되면 `input[type=file]`이 바로 비워진다.** `DOM.setFileInputFiles` 직후 `files[0]`을 읽으면 null이라
  크기 확인이 "실패"로 보였지만, 페이지에는 이미 `149.87 MB · Uploading`이 떠 있었다. 크기는 넣기 전에(빈 입력으로)
  보거나, 업로드 행의 표시 크기로 확인한다.
- **Git Bash에서 `node script.mjs /packages`처럼 `/`로 시작하는 인자는 Git 설치 경로로 바뀐다**(MSYS 경로 변환) —
  탭을 고르는 키는 슬래시 없이 넘긴다.
- 자동화 Edge(`%LOCALAPPDATA%\pw-edge-partner`)는 **9333** 포트로 떠 있었고 세션이 살아 있어 로그인이 필요 없었다.
  9222는 다른 브라우저가 쓰고 있었다.

### 12차 제출 — 여덟 번째 업데이트 (1.26.1.0, 2026-10-23)

내용: 공식 플러그인 **Agent Stage**(워크스페이스는 존, 터미널은 움직이는 에이전트 아바타 — 일하는 중·확인 필요·완료,
클릭하면 그 터미널로)와 이를 위한 브리지 `sessions.list` / `sessions.focus`, 사이드바의 활성 워크스페이스 틸 표시와
`SESSIONS · <워크스페이스>` 헤더. Submission 9. 플러그인이 워크스페이스 목록과 터미널 상태를 읽을 수 있게 됐으므로
개인정보 처리방침에 "What plugins can see" 문단을 더하고(`doc-v1.49.0`) 반영을 확인한 뒤 제출했다. 같은 날 GitHub
릴리스 `v0.26.1`(Linux `.deb`/`.tar.gz` 포함). 그 사이 `v0.26.0`(Linux 첫 릴리스)은 Store 없이 GitHub에만 냈으므로
Store 버전은 1.25.9.0 → 1.26.1.0으로 건너뛴다. 패키지 157 MB, 첫 Save에 1.25.9.0이 빠지고 1.26.1.0만 Validated,
첫 Submit 클릭에 In certification. Features는 Web plugins 줄에 Agent Stage를 더했다(`feature-5`).

이번에 확인한 것:

- **워크트리에서 빌드할 때는 `.secret`이 없다**(git에 올리지 않는 폴더). 원래 체크아웃의
  `.secret/msstore-identity.json`을 읽어 `-IdentityName/-Publisher/-PublisherDisplayName`으로 넘겼다.
- 태그 전 `ci-0.26.1`에서 Ubuntu 작업이 기존부터 가끔 실패하던 타이밍 테스트(`Mode_toast_appears_and_then_clears`,
  약 1초 대기)에 걸렸다. 대기를 5초 시간 기준으로 바꾸고 다시 돌려 세 OS 모두 초록인 것을 본 뒤 제출·태그했다.
  MSIX는 테스트만 바뀐 커밋 이전 것으로, 기능상 같다.

### 13차 제출 — 아홉 번째 업데이트 (1.26.2.0, 2026-10-25)

내용: Agent Stage의 **서브에이전트 크루** — Claude가 Agent / Task 도구로 띄운 서브에이전트를 아바타 위의 크루로(역할별
색·이름, 작업 중 연결선 흐름, 중첩은 바깥으로, 끝나면 부모로 혜성), 호버로 맡은 일·마지막 도구·도구 수·경과 시간.
ZeroCommon `ClaudeSubagentReader`가 Claude Code의 `projects/<slug>/<session>/subagents/`를 이어 읽기로 읽는다.
Submission 10(Partner Center 표기). 플러그인이 서브에이전트의 맡은 일과 마지막 도구 힌트(파일 이름·명령 설명)를 볼 수
있게 됐으므로 개인정보 처리방침 "What plugins can see" 문단을 넓히고(`doc-v1.50.0`) 반영을 확인한 뒤 제출했다.
패키지 157 MB, 첫 Save에 1.26.1.0이 빠지고 1.26.2.0만 Validated, 첫 Submit 클릭에 In certification. Features는
Active-sessions 줄에 크루를 더했다(`feature-6`). 같은 날 GitHub 릴리스 `v0.26.2`(Setup.exe · win-x64 zip ·
Linux .deb/.tar.gz · macOS .pkg, Latest).

이번에 확인한 것:

- 태그 전 `ci-0.26.2`가 **macOS·Ubuntu에서 실패**했다 — 테스트가 아니라 제품 버그였다. `Path.GetFileName`은
  macOS/Linux에서 `\`를 구분자로 보지 않아, Windows에서 쓴 기록의 파일 힌트가 경로째 나왔다. 고친 뒤 Run workflow로
  세 OS 초록을 보고 MSIX도 그 커밋으로 다시 빌드해 제출했다. 멀티 OS CI를 태그 전에 먼저 돌리는 순서가 이번에 값을 했다.
- 개요 페이지의 링크에 `…/listings`가 없을 때가 있다(언어 링크만 `managelanguages`). 제출 ID는 `…/packages` 링크에서 읽는다.
- Bash 도구에서 heredoc으로 쓴 `.mjs`의 `/\\/g`가 `/\/g`로 바뀌어 문법 오류가 났다 — 경로 정리는
  `split(String.fromCharCode(92)).join('/')`로 쓰면 이스케이프를 타지 않는다.

### 14차 제출 (1.26.3.0, 2026-10-26)

내용: Agent Stage가 탭의 에이전트를 이름이 아니라 실제로 돌고 있는 것으로 알아본다 — 에이전트가 남긴 상태 →
탭 셸 아래 프로세스(claude.exe 등) → CLI 정의(claude-sam 같은 프로필 명령 포함) → 탭 이름 순. 한글로 이름을 바꾼
탭, 두 번째 계정 프로필, 손으로 친 claude가 셸 아이콘으로 보이던 문제. 그리고 Claude 상태 파일을 모든 프로필
폴더(`~/.claude`, `~/.claude-<이름>`, `~/.claude-profiles/<이름>`)에서 읽어 두 번째 계정도 working/waiting/done과
crew가 나온다(전에는 화면 규칙으로 떨어져 done이 없었다). Submission 11. 새 권한·네트워크 흐름 없음; 개인정보
처리방침에 프로필 폴더를 명시(`doc-v1.51.0`, md/html 날짜도 맞춤)하고 반영 확인 후 제출. GitHub 릴리스 `v0.26.3`을
먼저 냈다(Setup.exe·zip·linux deb/tar.gz·osx pkg). 패키지 157 MB, 업로드 약 40초, 첫 Save에 1.26.3.0만 Validated,
첫 Submit 클릭에 In certification.

### 15차 제출 (1.26.4.0, 2026-10-26)

내용: Hermes Agent(Nous Research)를 기본 에이전트로 채택 — 기본 CLI 정의(`hermes`), 미설치 시 공식 설치 스크립트,
`runtime/active_sessions.json` + `state.db`로 working/done 추적, 승인 박스는 화면 규칙으로 blocked. Agent Stage 0.3.0(공식
플러그인, main 반영): Hermes 데스크톱 아이콘 아바타(MIT, `img/NOTICE.md`), 라벨에 에이전트 이름(`Hermes · PW5`), Codex
(`spawn_agent`)·Hermes(`delegate_task`) 하위 에이전트 crew. Codex 0.164에서 작업 중인 탭이 idle로 보이던 두 버그 수정(64 KB
꼬리 읽기 → 이어 읽기, 빈 rollout 캐시). Submission 12. 새 권한 없음; 개인정보 처리방침에 Hermes 폴더(읽기 전용)와 설치
스크립트 접속처를 추가(`doc-v1.52.0`, 반영 확인) 후 제출. GitHub 릴리스 `v0.26.4`를 먼저 냈다(Setup.exe·zip·linux
deb/tar.gz·osx pkg). 패키지 157 MB, 업로드 약 30초 + 분석 약 20초, Save에 1.26.4.0만 Validated, 리스팅 What's new와
기능 두 줄(Hermes) 갱신, 첫 Submit 클릭에 In certification.

### 16차 제출 (1.26.5.0, 2026-10-29)

내용: 에이전트가 나를 기다릴 때 알림(화면 모서리 팝업 + 작업 표시줄 깜빡임, Settings → Notifications), Budget(이번 달
에이전트 비용 — 모델·프로젝트별, 월 한도, 상태 표시줄), DIFF 탭(작업 트리 변경 검토 — 줄 메모를 터미널/어시스턴트로 보내기,
AI 모드가 쓴 파일 유지·되돌리기), 명령 팔레트(Ctrl+Shift+P)와 Settings → Shortcuts. Submission 13. GitHub 릴리스
`v0.26.5`(10/28, `ci-0.26.5` 선행)와 개인정보 처리방침(`doc-v1.53.0` — Budget의 토큰 수, DIFF의 git)은 먼저 나가 있었고,
Partner Center에는 10/26에 초안만 열린 채 패키지·목록이 비어 있었다 — 그 초안에 이어서 제출했다. 패키지 157 MB, 업로드
+분석 약 75초, Save에 1.26.5.0만 Validated, 첫 Submit 클릭에 In certification.

이번에 확인한 것:

- **목록의 Features 칸은 지난번에 채운 수만큼만 보인다.** 12칸 화면에 13줄을 넣으면 13번째가 조용히 빠진다 — "Add more"로
  칸을 늘린 뒤 채우고, 저장 후 다시 읽어 `listing.md`와 줄 단위로 대조했다. 목록 스크립트는 이제 `listing.md`에서
  What's new와 Features를 직접 읽는다(손으로 옮겨 적지 않는다).
- 세션이 며칠 지나면 Partner Center 로그인이 풀린다(`pw-edge-partner` 프로필, 9333). 운영자가 다시 로그인했다.
- "게시본"은 개요의 Store presence 줄(Submission 번호)로, 진행 중인 것은 Product update 줄로 본다 — 초안만 열려
  있고 패키지가 Unchanged면 아직 아무것도 제출되지 않은 것이다.

### 17차 제출 (1.26.7.0, 2026-10-30)

내용: 스트리밍 음성 인식 — AgentBot 입력창의 🎙(말하는 동안 글자가 나타나고 멈추면 전송), Settings → Voice의 스트리밍
공급자(NVIDIA Nemotron 3.5 ASR이 공식 모델, 한국어 Zipformer는 대안)·Download·Listen live, KittenTTS 2(다국어 온디바이스
음성), 음성 모델은 처음 쓸 때 올라가 계속 유지. sherpa-onnx 1.13.8로 올라 패키지의 `onnxruntime.dll`이 1.28.2다(로컬에서
Supertonic·KittenTTS 2·화자 분리 재확인). Partner Center는 Submission 14. 개인정보 처리방침을 먼저 고쳤다 — 마이크가
"플러그인에서만"이 아니게 됐다(`doc-v1.54.0`, Pages 배포 확인). GitHub 릴리스 `v0.26.7` 선행(`ci-0.26.7`이 macOS·Linux에서
KittenTTS 2 테스트 하나로 실패 → 테스트가 Windows 문구만 기대하던 것을 고쳐 `ci-0.26.7-2` 통과 후 태그). 패키지 152 MB,
업로드+분석 약 45초, Save에 1.26.7.0만 Validated, 목록 What's new·기능 14줄을 `listing.md`에서 채우고 다시 읽어 일치 확인,
첫 Submit 클릭에 In certification. 로그인은 이번에도 풀려 있어 운영자가 다시 로그인했다(Edge `pw-edge-partner`, 9333 —
`msedge --remote-debugging-port=9333 --user-data-dir=%LOCALAPPDATA%\pw-edge-partner`로 띄운다).

### 18차 제출 (1.26.8.0, 2026-11-03)

내용: WebView2 런타임이 없는 PC에서 터미널이 빈 화면 대신 이유와 **Install WebView2 runtime** 버튼을 보여 준다(§5),
터미널 내 검색(Ctrl+Shift+F), 터미널 프로그램의 알림(OSC 9 / 777 / 99)을 같은 팝업으로. Partner Center는 Submission 15.
개인정보 처리방침에 WebView2 설치(go.microsoft.com) 행을 먼저 추가했다(`doc-v1.55.0`, Pages 게시 확인). GitHub 릴리스
`v0.26.8`이 선행됐다(5개 job 모두 성공, Setup.exe의 WebView2 설치 단계가 CI에서 처음 컴파일됨). 패키지 151.6 MB를
CDP `DOM.setFileInputFiles`로 넣었고 업로드+분석에 약 45초가 걸렸다. Save 뒤에는 1.26.8.0만 Validated(1.26.7.0은 "higher-versioned
package" 안내와 함께 자동 제거)였다. What's new와 기능 15줄은 `listing.md`에서 채웠는데, 칸이 14개라 "Add more"로 하나를 늘렸다.
다시 열어 읽어 보니 둘 다 일치했고, 첫 Submit 클릭에 In certification이 됐다. 로그인은 이번에도 풀려 있어서 운영자가 다시
로그인했다. 이번 제출의 자동화는 같은 9333 세션 위의 작은 스크립트 네 개로 했다: 개요/링크 읽기, 버튼 클릭, CDP 업로드,
`listing.md` → 목록 채우기와 대조. 목록 페이지의 입력칸은 `#releaseNotes`와 `#feature-N`이고, 페이지가 열린 뒤
몇 초가 지나야 나타난다.

### 19차 제출 (1.26.9.0, 2026-11-09)

내용: 코드 뷰를 소유자 없는 독립 창으로 띄우기(📌 항상 위, ↩ Dock back), 폴더를 펼치거나 고를 때 그 폴더만 다시 읽는
트리 부분 갱신(⟳도 제자리 병합), 이미지 화면 맞춤(1:1 전환), 설정·플러그인 페이지가 사이드바 없이 전체 폭을 씀, 워크스페이스
저장을 한 트랜잭션으로(저장 도중 실패하면 목록이 비던 버그), 프로필 래퍼 탭의 세션 재개. Partner Center는 Submission 16.
새 권한·네트워크 흐름이 없어 개인정보 처리방침은 고치지 않았다. GitHub 릴리스 `v0.26.9`를 먼저 냈는데, **macos 잡이 단계
하나 없이 취소**됐다 — `release.yml`이 은퇴한 `macos-14` 러너를 쓰고 있었다(agent-one 워크플로는 이미 macos-15로 옮긴
뒤였다). Windows·Linux 파일은 정상 게시, `macos-15`로 고쳤다. 패키지 151.6 MB를 CDP `DOM.setFileInputFiles`로 넣어
업로드+분석 약 40초, Save 뒤 1.26.9.0만 Validated, What's new를 `listing.md`에서 채우고 다시 열어 일치 확인(기능 15줄은
그대로), 첫 Submit 클릭에 In certification. 로그인은 이번에도 풀려 있어 운영자가 다시 로그인했다.

이번에 확인한 것:

- 개요의 **Start update**와 **Submit for certification**은 `he-button` 웹 컴포넌트다 — `button`/`a`로 찾으면 없다.
  Packages 페이지의 Save는 `input.btn-primary[value=Save]`, 목록 페이지의 Save는 `button.btn-primary`로 서로 다르다.
- 목록 페이지 주소는 `…/submissions/<id>/listings?languageid=4&languagecode=en-us`(Store listings 항목은
  `managelanguages`로 간다). 목록 편집은 `#releaseNotes`에 값을 넣고 `input`/`change` 이벤트를 보내면 Save에 반영된다.

### 20차 제출 (1.27.0.0, 2026-11-13)

내용: Claude / Codex 탭마다 마지막으로 진행한 대화를 기억해(에이전트 안의 `/new` 전환 포함) 다시 열 때 *Continue this
tab's session*으로 먼저 내놓는다 — 한 폴더에 에이전트 탭이 여럿일 때 어느 세션이 어느 탭의 것인지 고르지 않아도 된다.
같은 릴리스의 Remote(브라우저에서 터미널)는 Store판에서 컴파일되지 않으므로 What's new에 넣지 않았고, 함께 들어간 터미널
전환 타임아웃 수정도 Remote 액터(`ZeroCommon/Remote/RemoteHubActor`) 쪽이라 빼었다. Partner Center는 Submission 17.
새 권한·네트워크 흐름이 없어 개인정보 처리방침은 그대로(세션 id는 이미 읽던 Claude/Codex 파일에서 오고 로컬 DB에만 저장).
선행: GitHub Pages `doc-v1.58.0`, GitHub 릴리스 `v0.27.0`(5개 자산 모두 게시, macOS `.pkg` 포함). 패키지 151.6 MB,
What's new를 `listing.md`에서 채우고 다시 열어 일치 확인(기능 15줄은 그대로), 첫 Submit 클릭에 In certification.
이번에는 로그인이 살아 있었다(9333 Edge를 새로 띄웠을 때 이미 로그인 상태).

이번에 확인한 것:

- **업로더는 파일을 받는 즉시 `input[type=file]`을 비운다.** `DOM.setFileInputFiles` 직후 `files.length`가 0이라 실패로
  보고 다시 넣었더니, 두 번 모두 서버에 올라가 "Multiple uploaded files contain the same package"로 막혔다. 진행 여부는
  입력칸이 아니라 패키지 목록(파일명 + 진행 막대, 끝나면 `v1.27.0.0, X64`)으로 판단한다. 중복은 두 행 중 하나의
  **Remove**(새 패키지에 붙은 버튼 — 평소에는 누르지 않는다)로 지우고, 그 행이 "will be removed after you save"로
  바뀐 것을 본 뒤 Save하면 1.27.0.0 하나만 남는다.
- 업로드+분석은 이번에 약 8분 걸렸다(두 개가 동시에 올라간 탓일 수 있다).

### 21차 제출 (1.27.1.0, 2026-11-14)

내용: 설정과 사이드바 UX — 설정이 Terminal부터 열리고(CLI definitions·Shortcuts가 다음), 터미널 글꼴을 설치된 고정폭
글꼴에서 미리보기와 함께 고른다. 터미널 정의는 이 PC에 있는 셸(pwsh·Git Bash는 설치된 경우에만)을 고르고 `claude` 같은
명령만 입력하면 셸별 옵션(`-NoExit -Command`, `/K`, `-l -i -c`)이 붙는다. LLM 설정은 고른 백엔드의 항목만 보이고 Save·Test가
하나씩(Local Test는 화면의 모델을 먼저 로드), 외부 서버의 모델은 서버가 알려 주는 목록에서 채팅 모델만 골라 보인다. 사이드바는
ACTIVE SESSIONS가 워크스페이스 바로 아래, 현재 워크스페이스의 터미널은 한 줄에 셋. Partner Center는 Submission 18.
개인정보 처리방침은 그대로 — 모델 목록은 사용자가 이미 설정한 LLM 서버의 `/v1/models`이고, 글꼴·셸 탐지는 로컬이다.
선행: GitHub Pages `doc-v1.59.0`, GitHub 릴리스 `v0.27.1`(Windows·Linux 4개 자산 게시; macOS 잡은 `codesign`이
"The timestamp service is not available"로 실패 — Apple 타임스탬프 서버의 일시 장애라 실패한 잡만 다시 실행했더니, 서명은
통과하고 **공증이 HTTP 403 "A required agreement is missing or has expired"**로 막혔다. Apple Developer 계정의 갱신된
약관(developer.apple.com → Account → Agreements)에 계정 소유자가 동의해야 풀리며, 그 뒤 실패한 잡을 다시 실행하면 `.pkg`가
같은 릴리스에 붙는다 — Store 제출과는 무관).
패키지 151.7 MB를 CDP `DOM.setFileInputFiles`로 **한 번만** 넣고(20차의 교훈) 패키지 목록에 `v1.27.1.0, X64`가 뜨는 것으로
진행을 판단했다 — 업로드+분석 약 40초. Save 뒤 1.27.1.0만 Validated. What's new를 `listing.md`에서 채우고 다시 열어
915자 일치 확인(기능 15줄은 그대로), 첫 Submit 클릭에 In certification. 로그인은 살아 있었다.

### 22차 제출 (1.27.2.0, 2026-11-19)

내용: Agent Stage가 정원 하네스(harness-kakashi, `"$schema": "kakashi-harness"`) 안의 Claude가 쓰는 전문가를 보여 준다 —
전문가 서브에이전트는 금색 헥사곤, 대화가 직접 맡은 전문가는 아바타 옆 엠블럼, 아바타당 최대 5개(+N). Partner Center는
Submission 19. 개인정보 처리방침을 먼저 고쳤다: 앱이 새로 읽는 것(작업 폴더의 `harness/` config·agent 파일, 메인 대화
기록의 끝부분 — 하네스 파일을 읽고 쓴 도구 호출만 본다)과 플러그인에 넘기는 것(정원 이름·버전·전문가 수, 일하는 전문가의
이름·페르소나·유형·설명)을 적었다(`doc-v1.60.0`, Pages 배포 확인). GitHub 릴리스 `v0.27.2` 선행 — Windows·Linux 4개
자산 게시(Latest),
macOS 잡은 v0.27.1과 같은 `codesign` "The timestamp service is not available"로 실패(공증은 Apple 약관 동의가 아직
필요할 수 있다). 패키지 151.7 MB를 CDP로 **한 번만** 넣고 목록에 `v1.27.2.0, X64`가 뜬 것으로 판단 — 업로드+분석 약 50초.
Save 뒤 1.27.2.0만 Validated(1.27.1.0은 자동 제거 안내). What's new를 `listing.md`에서 채우고 다시 열어 533자 일치(기능
15줄 그대로), 첫 Submit 클릭에 In certification.

이번에 확인한 것:

- 9333 Edge는 떠 있었지만 로그인 만료 시 **계정 선택 화면**("Pick an account")만 나왔다 — 이미 Signed in인 Partner Center
  계정을 고르는 클릭 하나로 비밀번호 없이 돌아왔다.
- `connectOverCDP` 스크립트는 `process.exit`로 끝내야 한다 — 연결이 살아 있으면 노드가 끝나지 않는다.

### 23차 제출 (1.27.3.0, 2026-11-24)

내용: AgentBot 대화창을 컴포넌트로 그린다(A2UI 개념 — 답변은 제목·목록·코드 블록, 도구의 인자와 결과는 원시 JSON 대신
필드와 목록, 실패한 도구는 붉은 테두리, 긴 결과는 접힘, 사람·에이전트의 말은 큰 글씨). 봇이 두 터미널 에이전트의 대화를
중계한다(Codex × Hermes — 긴 메시지가 Codex에 전송되지 않던 문제, 실행 중에 도착한 답이 사라지던 문제, 발신자 오인 수정).
명령을 실행하지 못하는 에이전트는 화면에서 답을 읽는다. Partner Center는 Submission 20. 개인정보 처리방침은 그대로 —
새로 읽는 파일(`~/.codex/.sandbox/setup_error.json`)은 이미 적혀 있는 `.codex` 폴더 안이고 새 네트워크 흐름이 없다.
GitHub 릴리스 `v0.27.3` 선행 — 5개 자산 모두 게시(macOS `.pkg` 포함, 이번에는 codesign·공증 통과). 패키지 151.7 MB를
CDP로 **한 번만** 넣고 목록에 `v1.27.3.0, X64`가 뜬 것으로 판단 — 업로드+분석 약 40초. Save 뒤 1.27.3.0만 Validated.
What's new를 `listing.md`에서 채우고 다시 열어 860자 일치(기능 15줄 그대로), 첫 Submit 클릭에 In certification.

이번에 확인한 것:

- 9333 Edge는 꺼져 있었다. `pw-edge-partner` 프로필로 다시 띄우니 "Pick an account"가 나왔고, Signed in인 계정을 고르는
  클릭 하나로 들어갔다.
- **자동화 프로필을 띄우자 확장 13개가 한꺼번에 설치됐다**(프로필에 Edge 동기화가 켜져 있다). 그중 CORS Unblock이 설치 직후
  자기 소개 페이지(`webextension.org/listing/access-control.html`)를 열었고, McAfee 웹어드바이저가 "의심스러움"으로 막은
  탭이 떴다 — 앱이나 제출과 무관하다. 다음에도 뜨면 닫으면 된다(프로필의 동기화를 끄면 다시 생기지 않는다).
- Playwright `page.screenshot`이 Partner Center 개요에서 30초 타임아웃에 걸릴 때가 있다 — 상태는 화면 글자로 판단했다.

### 24차 제출 (1.27.4.0, 2026-12-03)

내용: 터미널이 에이전트가 작업하는 git 워크트리에 속한다 — Claude나 Codex가 워크트리로 옮겨 가면 사이드바의 "지금 여기"
표시와 SESSIONS 묶음이 그 워크트리로 가고, 워크트리 행을 누르면 거기서 작업하는 터미널로 간다. `codex --worktree` 탭 인식,
워크트리로 옮겨간 세션의 재개(그 워크트리에서 시작), 다른 탭이 열고 있는 세션의 중복 재개 방지, Agent Stage의 워크트리
태그와 좁은 영역의 이름 그리드, 재시작 없는 플러그인 갱신(`-cli plugin sync` / `reload`). Partner Center는 Submission 21.
개인정보 처리방침은 그대로 — 새로 읽는 것은 이미 적혀 있는 `.claude`·`.codex` 세션 파일과 워크스페이스의 git 파일이고
(워크트리 폴더 기준으로 한 번 더 볼 뿐이다), 플러그인에 넘기는 워크트리 이름·경로는 이미 넘기던 워크스페이스 경로의
하위다. 새 권한·네트워크 흐름 없음. GitHub 릴리스 `v0.27.4`와 같은 커밋에서 빌드했고, 릴리스 워크플로가 도는 동안
제출했다(linux·macos 잡은 제출 시점에 성공, windows 잡은 진행 중이었다). 패키지 151.7 MB(159,116,588바이트)를 CDP로
**한 번만** 넣고 약 60초 뒤 목록에 `v1.27.4.0, X64`가 있었다. Save 뒤 1.27.4.0만 Validated. What's new를 `listing.md`에서
채우고 다시 열어 1,136자 일치(기능 15줄 그대로), 첫 Submit 클릭에 In certification.

이번에 확인한 것:

- 9333 Edge는 꺼져 있었고, 다시 띄우니 "Sign in to your account"(계정 선택이 아니라 로그인 화면)가 나와 운영자가 로그인했다.
- **Start update 직후 개요의 Packages 줄이 "Something went wrong. Please try again."** 이었다 — Packages 페이지를 직접
  열면 정상이고, 저장 뒤에는 개요에도 패키지가 나온다.
- 업로드 직후 `input[type=file].files`를 읽으면 비어 있다(페이지가 이미 가져갔다) — 실패가 아니다. 목록의 버전 줄로 판단한다.

### 25차 제출 (1.27.5.0, 2026-12-04)

내용: Claude Code가 워크트리에 **경로로 들어가거나 `cd`만으로 옮겨 가도** 터미널이 그 워크트리를 따라간다. Claude의
상태 파일은 이름으로 만들 때만 워크트리를 따라가서, 이전 버전은 그런 탭을 main으로 표시했다. 이제 대화 기록에 적힌 작업
폴더를 읽는다. Claude 워크트리로 인정하는 것은 저장소의 `.claude/worktrees` 아래뿐이고, 같은 판정이 두 번 연속 나와야
탭을 옮긴다. Partner Center는 Submission 22. 개인정보 처리방침은 그대로다 — 새로 읽는 것은 이미 적혀 있는 `.claude`의
대화 기록(`projects/*/<세션>.jsonl`)이고, 그중 작업 폴더 한 줄만 읽어 기기 밖으로 보내지 않는다. 새 권한이나 네트워크
흐름은 없다. GitHub 릴리스 `v0.27.5`와 같은 커밋에서 빌드했고, 릴리스 워크플로가 도는 동안 제출했다(제출 시점에
linux·macos 잡은 성공, windows 잡은 진행 중). 패키지 151.7 MB(159,120,915바이트)를 CDP로 **한 번만** 넣었고, 약 35초 뒤
목록에 `v1.27.5.0, X64`가 떴다. Save 뒤에는 1.27.5.0만 Validated였다. What's new는 `listing.md`에서 채우고 다시 열어
639자가 일치하는 것을 확인했다(기능 15줄은 그대로). 첫 Submit 클릭에 In certification이 됐다.

이번에 확인한 것:

- 9333 Edge는 꺼져 있었다. 다시 띄우니 "Sign in to your account"가 나와 운영자가 로그인했다(24차와 같다).
- 24차 제출(Submission 21)은 이미 Store에 게시돼 있었다("Congrats! Your product is now updated"). 그래서 Start update가
  바로 새 초안(Submission 22)을 만들었다. 이번에는 개요의 Packages 줄에 오류가 나지 않았다.
- **심사 통과 (2026-12-05).** 다음 날 개요가 "Ready to publish"였다(인증 1일 이내). 운영자가 다시 로그인해 **Publish now**를
  눌렀고, 상태는 Publishing("will be available in the Store shortly")으로 넘어갔다. 자동화 Edge를 다시 띄웠을 때 처음에는
  login.live.com의 "Continue" 화면이 떴지만, 잠시 뒤 스스로 개요 화면으로 넘어갔다.

### 26차 제출 (1.28.0.0, 2026-12-06)

내용: **스마트 분할** — 탭 우클릭 → Smart split에 터미널 수에 맞는 배치(좌우·상하, 메인 하나 + 나머지, 열, 바둑판)가 탭 이름이
든 미리보기로 나오고, 고르면 그 모양으로 나뉜다(우클릭한 탭이 메인 칸). 같은 메뉴의 Gather all tabs into one pane. **탭 드래그
이동**(같은 줄, 다른 칸), 복원된 에이전트 탭의 재개 질문에서 시작하지 않고 닫기(Close terminal). Partner Center는 Submission 23.
개인정보 처리방침은 그대로 — 새로 읽거나 보내는 데이터가 없다(레이아웃은 이미 저장하던 워크스페이스 행에 같은 형식으로 저장).
숨은 가상 데스크톱 테스트(`--desktop`, `-cli window`)가 읽는 가상 데스크톱 목록은 이 PC의 레지스트리이고 기기 밖으로 나가지
않는다. 새 권한·네트워크 흐름 없음. GitHub 릴리스 `v0.28.0`(이번부터 마이너 단위)과 같은 커밋에서 빌드했고, 릴리스 워크플로는
제출 전에 끝났다(windows·macos·linux 모두 성공). 패키지 151.8 MB(159,151,041바이트).

이번에 확인한 것:

- 9333 Edge는 떠 있었고 개요 탭도 열려 있었지만 로그인이 풀려 공개 홈(`partner.microsoft.com/en-US/`)으로 넘어가 있었다.
  운영자가 로그인했다. 25차(Submission 22)는 게시돼 있어 Start update가 바로 Submission 23 초안을 만들었다.
- **개요에서 "Packages"를 눌러도 Packages 페이지로 가지 않는다**(섹션 제목일 뿐). 그 상태로 첫 `input[type=file]`에 넣었더니
  **Import listings의 CSV 입력**(`listing-import-filename`)이었다. 가져오기는 시작되지 않았고(새로고침 뒤 모든 항목 Unchanged,
  입력 비어 있음) 피해는 없었다. 이후 업로드 스크립트는 **`/packages` 주소에서만**, **`input[name=fileuploader]`만** 쓰도록 바꿨다.
  Packages 주소는 개요의 링크 `…/submissions/<id>/packages`.
- 업로드: 파일명이 목록에 뜨는 것은 전송 시작일 뿐이다. 약 50초 뒤 `v1.28.0.0, X64` 줄이 생겼다. Save 뒤 개요는 1.28.0.0 Validated,
  Updated. What's new는 English listing(`…/listings?languageid=4`)에 `listing.md`에서 채웠고(836자, 기존 칸에는 1.27.5.0 문구),
  다시 열어 일치. 첫 Submit for certification 클릭에 "Update in certification".

### 27차 제출 (1.29.1.0, 2026-12-07)

내용: 사이드바 너비와 워크스페이스·세션 목록의 비율을 드래그로 조절(다음 실행에도 유지), 앱 전체와 터미널의 얇은
스크롤바(호버 때 넓어져 워크스페이스 줄의 ✕를 덮던 문제), 워크스페이스 줄과 터미널 탭의 ✕를 크게 하고 호버 강조, 탭 줄·하단
패널의 도구 아이콘 확대, 그리고 Store가 건너뛴 v0.29.0의 수정 하나(플로팅 AgentBot이 메인 창 최소화에 같이 내려가지 않음).
v0.29.0의 대화 캡처·AI 모드 데스크톱 도구는 Store판에서 컴파일되지 않으므로(`IncludeDesktopControl=false`) What's new에
넣지 않았다. Partner Center는 Submission 24. 개인정보 처리방침은 그대로 — 새로 저장하는 것은 데이터 폴더의 `ui-layout.json`
(사이드바 너비와 비율, 숫자 둘)이고 기기 밖으로 나가지 않는다. GitHub 릴리스 `v0.29.1`과 같은 커밋에서 빌드했고, 릴리스
워크플로가 도는 동안 제출했다(제출 시점에 linux 잡 성공, windows·macos 잡 진행 중). 패키지 151.8 MB.

진행: 9333 Edge는 떠 있었고, 개요 주소로 가자 로그인 화면을 거쳐 스스로 개요로 돌아왔다(운영자 개입 없음). Submission 23이
게시돼 있어 Start update가 바로 Submission 24 초안을 만들었다. `/packages` 주소의 `input[name=fileuploader]`에 CDP로
**한 번만** 넣었고, 약 45초 뒤 `v1.29.1.0, X64` 줄이 생겼다. Save 뒤 1.29.1.0 Validated. What's new(651자)를 English
listing에 채우고 Save, 다시 열어 일치 확인. 개요의 Submit for certification은 `he-button`이라 `page.locator('he-button',
{ hasText })`로 눌렀다 — 첫 클릭에 "Update in certification".

### 28차 제출 (1.30.0.0, 2026-12-09)

내용: **Discord 리모트** — 🛰 페이지에서 사용자 자신의 Discord 봇을 연결하면 서버의 채널 하나가 이 PC 터미널의 로비가
되고(터미널마다 스레드, 스레드에 쓰면 터미널 입력, 에이전트의 답변이 채팅 메시지로, 승인 선택지는 버튼), Discord에서 새
터미널을 열고 지난 대화를 이어서 시작할 수 있다. **웹 리모트와 달리 Store판에 넣었다**(운영자 결정, 2026-12-08): 나가는
WebSocket 하나뿐이고 listen 포트가 없으며, 조작은 설정한 소유자 ID 하나만 — `IncludeChatGateway`는 MSIX에서 켜 둔다(Mac
App Store 빌드만 끈다). Partner Center는 Submission 25. GitHub 릴리스 `v0.30.0`과 같은 커밋(`55651a8`)에서 빌드, 패키지
153.2 MB, stage에 `Discord.Net.WebSocket.dll` 있음·`Wasm\remote` 없음 확인.

**개인정보 처리방침을 바꿨다**(이번이 데이터가 기기 밖으로 나가는 새 흐름): 인터넷 연결 표에 Discord 리모트 행(켜고 자기 봇
토큰을 넣었을 때만; 보내는 것 = 워크스페이스·탭 이름, 스레드로 연 터미널의 화면, 그 터미널 에이전트의 답변, 알림; 받는 것 =
소유자의 메시지를 터미널에 입력), "기기 밖으로 나가지 않는다 / 전달하지 않는다" 두 문장에 그 예외를 명시. 페이지와 Markdown
원본을 같이, `doc-v1.66.0`으로 게시한 뒤 제출. **인증 메모**(Additional Testing Info)에 Discord 단락 추가: 기본 꺼짐, 설정 없이
나머지를 시험할 수 있음, 나가는 연결 하나·포트 없음, 소유자만 조작, 토큰 DPAPI.

진행과 이번에 확인한 것:

- 9333 Edge는 꺼져 있어 다시 띄웠고(`msedge --remote-debugging-port=9333 --user-data-dir=%LOCALAPPDATA%\pw-edge-partner`),
  운영자가 로그인했다. 제품 ID **9NRHDFMD38H7**(개요 `…/dashboard/products/9NRHDFMD38H7/overview`).
- **Start update는 주소를 바꾸지 않는다** — 같은 개요에 "Product update: In draft (Submission 25)"가 나타난다. `waitForURL`로
  기다리면 시간 초과. 새 제출 ID는 개요의 링크(`submissions/<id>`)에서 읽는다(이번 `1152921505702642409`).
- 업로드: `/packages`의 `input[name=fileuploader]`를 shadow root까지 찾는 `Runtime.evaluate` → `DOM.describeNode` →
  `DOM.setFileInputFiles` 한 번. **파일명이 목록에 뜨는 것과 이전 패키지의 "X64" 글자로는 판정하지 말 것** — `v1.30.0.0, X64`
  줄을 기다린다(약 40초). 그 페이지의 Save는 맨 아래 검은 버튼(`getByText('Save', {exact:true}).last()`), 이전 패키지(1.29.1.0)는
  "higher-versioned package" 안내와 함께 Save 때 빠진다. 개요: 1.30.0.0 Validated, Updated.
- What's new: English listing의 `#releaseNotes`(968자), Save 뒤 다시 열어 일치.
- **Additional Testing Info는 제출이 아니라 제품 단위 페이지**다: `…/products/9NRHDFMD38H7/suppinfo/additionaltestinginfo`,
  필드 `#certificationNotesDescription`(maxlength 6000), 저장 버튼은 제목 옆 **"Save description"**(아래쪽 "Save" 없음). 2,587 →
  3,266자, 새로고침 뒤 일치.
- Submit for certification(`he-button`) 첫 클릭에 "Update in certification", Pre-processing.
- 같은 날 Pages(`doc-v1.66.0`)의 deploy 잡이 "No artifacts named github-pages"로 실패했다(업로드 단계는 성공 — Actions API 일시
  오류). **같은 실행의 Re-run failed jobs는 "Multiple artifacts named github-pages (2)"로 다시 실패**한다 — `gh workflow run pages.yml
  --ref doc-v1.66.0`(새 실행)으로 성공.

### 29차 제출 (1.31.0.0, 2026-12-09)

내용: **Agent Stage에 페이지** — 2페이지 Monitor(오래 걸리는 작업의 진행 파일 `.local/progress/<id>.json`과 CPU·GPU·메모리·물리
내장 드라이브), 탭·키·N초 자동 전환. Plugins 페이지는 도킹된 플러그인을 하나만 돌리고(다른 것을 열면 닫힘), 떼어 낸 창의 닫기는
이제 플러그인을 닫는다. Partner Center는 Submission 26(ID `1152921505702646149`). GitHub 릴리스 `v0.31.0`과 같은 커밋(`bcb1da2`)
에서 빌드, 패키지 153.2 MB(160,637,946바이트), stage에 `Discord.Net.WebSocket.dll` 있음·`Wasm\remote` 없음 확인.
개인정보 처리방침과 인증 메모는 그대로 — 모니터는 이 PC의 성능 카운터(PDH)와 워크스페이스의 로컬 파일만 읽고, 아무것도 기기
밖으로 보내지 않으며 새 권한도 없다. 같은 날 28차(Submission 25)를 운영자가 게시한 뒤 시작했다.

진행: 9333 Edge는 떠 있었고 로그인도 유지(운영자 개입 없음). Start update는 이번에도 주소를 바꾸지 않아 개요의 "In draft"를 기다리고
`a[href*="/submissions/"]`에서 ID를 읽었다. 업로드는 CDP로 한 번, 저장은 `getByText('Save', {exact:true}).last()`, 개요에서
1.31.0.0 Validated. What's new(1,023자) 저장 뒤 다시 열어 일치. Submit for certification(`he-button`) 첫 클릭에 "Update in
certification", Pre-processing.

- **또 걸린 함정 — 업로드 대기 정규식**: 지난번 스크립트를 `sed`로 버전만 바꿔 쓰다가 대기 조건 한 줄이 안 바뀌어 `1.30.0.0`을
  보고 "10초 만에 행 생김"으로 판정했다. 업로드는 한 번만 들어갔고, 따로 `v1.31.0.0, X64`를 기다려 확인한 뒤 Save. 다음엔 스크립트의
  **버전을 변수 하나**로 두고 그 변수로 정규식을 만든다.
- `page.goto`/`connectOverCDP` 뒤 `browser.close()`를 기다리다 프로세스가 끝나지 않는 경우가 있었다 — 스크립트 끝은 `process.exit(0)`.
- Pages 주소는 저장소 루트를 게시하므로 홈은 `https://psmon.github.io/AgentZeroLite/Home/`이다(루트의 `readme/…`는 404).

### 30차 제출 (1.32.0.0, 2026-12-11)

내용: **Settings → Decision AI** — 상황·질문·짧은 선택지를 받아 하나를 고르고 확신도(분포)를 돌려주는 판단 엔진. 호스팅 Jev(사용자
자신의 TypeSafe 키, agent-one에서 가져오기 가능, DPAPI 봉인)와 이 PC의 Mica v0.5 4B(Apache-2.0, 2.5 GB 다운로드). 기본 꺼짐.
Partner Center는 Submission 27(ID `1152921505702672433`). GitHub 릴리스 `v0.32.0`과 같은 커밋(`bfc9804`)에서 빌드, 패키지
153.3 MB(160,698,463바이트), stage에 `Discord.Net.WebSocket.dll` 있음·`Wasm\remote` 없음·`CaptureViewModel` 없음 확인.

**개인정보 처리방침을 바꿨다**(기기 밖으로 나가는 새 흐름): 인터넷 연결 표에 "Decision AI with Jev" 행(Jev를 고르고 자기 키를
넣었을 때만; 보내는 것 = 판단할 상황·질문·선택지, 대상 api.typesafe.ai; 온디바이스 Mica는 아무것도 보내지 않음)과, 다른 프로그램
파일 단락에 agent-one 키 가져오기(`~/.agent-one/credentials.json`에서 키 하나만 읽고 쓰지 않음). 페이지와 Markdown 원본을 같이,
`doc-v1.68.0`으로 게시하고 라이브 페이지에서 행을 확인한 뒤 제출. **인증 메모**에 Decision AI 단락 추가(3,266 → 3,832자): 기본
꺼짐, 계정 없이 Mica로 시험하는 방법, Jev만 외부 연결, 키 DPAPI, agent-one 파일은 읽기만.

진행: 9333 Edge가 꺼져 있어 다시 띄웠고 로그인이 풀려 있어 운영자가 로그인했다. Start update → 개요 "In draft (Submission 27)" →
업로드 55초 만에 `v1.32.0.0, X64` 행, Save 후 Validated → What's new(956자) 저장 뒤 다시 열어 일치 → Submit for certification
첫 클릭에 "Update in certification", Pre-processing. 이번 스크립트는 버전을 변수 하나(`VERSION`)로 두고 업로드 대기 정규식도
그 변수로 만들었다(29차의 함정).

### 31차 제출 (1.33.0.0, 2026-12-12)

내용: **AgentZero Cluster(🔗)** — 같은 내부 네트워크의 AgentZero들. 서버(컨트롤러, 유일한 Akka 시드)가 입장한 클라이언트의 터미널을
보고 조작(화면, 입력, 키, 승인, 새 터미널 열기·닫기)하고, 터미널 화면의 REMOTESPACE와 ACTIVE SESSIONS에 원격 탭과 에이전트 상태가
나온다. 클라이언트는 입장하면 미니 창, 끊기면 10분 재시도 뒤 일시정지(서버가 깨움). Partner Center는 Submission 28(ID
`1152921505702687288`). GitHub 릴리스 `v0.33.0`(태그 커밋 `4de9e8d`)과 같은 코드에서 빌드(빌드 시점 HEAD `4ca7f36`은 문서만 추가),
패키지 154 MB(161,477,545바이트). stage에 `ClusterViewModel`·`Akka.Cluster.dll`·`Discord.Net.WebSocket.dll` 있음, `Wasm\remote`·
`CaptureViewModel` 없음 확인.

**스토어판에 클러스터를 넣었다**(operator 결정 2026-12-12 — 다운로드판 전용이 아닌 일반 기능): `build-msix.ps1`은 이제 클러스터가
**없으면** 실패하고, 매니페스트에 `privateNetworkClientServer`(제한 기능 아님 — 사유 입력 불필요)를 선언했다. **처음으로 LAN에서
듣는 기능**이라 개인정보 처리방침에 "On your own network — AgentZero Cluster" 절(기본 꺼짐, 내부 주소만, 서버·클라이언트가 주고받는 것,
포트 TCP 25520·UDP 25521·25522, 키 DPAPI, `cluster-known-nodes.json`)을 넣어 `doc-v1.69.0`으로 게시하고 라이브 페이지를 확인한 뒤
제출. **인증 메모**에 클러스터 단락 추가(3,832 → 4,773자): 기본 꺼짐, 한 PC에서 시험하는 법(Server · 127.0.0.1 · Start server →
"Serving on 127.0.0.1:25520"), 내부 주소 밖은 거부, 키 서명. 릴리스 보안 게이트가 Akka.Remote 기본 설정(원격 배포·임의 selection)을
잡아 `untrusted-mode`로 막은 뒤 빌드했다.

진행: 9333 Edge 로그인 유지(운영자 개입 없음). Start update → 개요 "In draft (Submission 28)" → CDP 업로드 약 60초에
`v1.33.0.0, X64` 행 → Save → Validated → What's new(1,093자) 저장 뒤 다시 읽어 일치 → 인증 메모 저장(**다시 읽을 때 값이 늦게
채워져 처음엔 0자로 보였다** — 값이 생길 때까지 기다려 4,773자 확인) → Submit for certification 첫 클릭에 "Update in certification".

### 32차 제출 (1.34.0.0, 2026-12-18)

내용: **⏱ Turn history(턴 체크포인트)** — 에이전트 턴이 바꾼 파일을 섀도 git 저장소(데이터 폴더의 `checkpoints`)에 스냅샷으로 남겨
턴별 diff를 보고 파일·턴 단위로 되돌린다(워크스페이스·워크트리·탭 우클릭, 워크트리별, 턴 뒤에 바뀐 파일은 확인 없이 쓰지 않음).
그리고 Settings → Voice의 온디바이스 귀 **Cohere Transcribe 2 Nano**(14개 언어, 문장 단위, 약 490 MB 다운로드). Partner Center
표기는 Submission 29(ID `1152921505702726042`). GitHub 릴리스 `v0.34.0`(태그 커밋 `454901a`)과 같은 커밋에서 빌드, 패키지
154.1 MB(161,562,414바이트). stage에 `TurnHistoryViewModel`·`Akka.Cluster.dll`·`Discord.Net.WebSocket.dll` 있음, `Wasm\remote`·
`CaptureViewModel` 없음 확인. 릴리스 워크플로는 제출 전에 끝났다(windows·macos·linux 모두 성공, v0.34.0이 Latest).

**개인정보 처리방침에 문장을 더했다**(새 네트워크 흐름은 없다 — 모델 다운로드는 이미 있는 github.com 행): Turn history가 같은
git으로 워크스페이스 파일의 사본(턴 시작·끝)을 앱 데이터 폴더에 두고, `.gitignore`가 뺀 파일과 10 MB 넘는 파일은 복사하지 않으며,
폴더 자신의 저장소는 바꾸지 않고, 터미널당 최근 50턴만 둔다는 것. `doc-v1.70.0`으로 게시하고 라이브 페이지를 확인한 뒤 제출.
새 권한이 없어 인증 메모는 그대로.

진행: 9333 Edge가 떠 있고 로그인도 유지(운영자 개입 없음). 31차(Submission 28)는 게시돼 있었고, **12/15에 열린 빈 초안
(Submission 29, 모든 항목 Unchanged)이 이미 있어** Start update 없이 그 초안에 이어서 넣었다. CDP 업로드 한 번, 60초 뒤
`v1.34.0.0, X64` 행 → Save → 개요 1.34.0.0 Validated, Updated → What's new(945자)와 기능 16줄을 `listing.md`에서 채우고(칸이
15개라 "Add more" 한 번) 다시 열어 둘 다 일치 → Submit for certification 첫 클릭에 "In certification".

이번에 확인한 것:

- **Pages 배포(`doc-v1.70.0`)가 세 번 연달아 실패했다** — 태그 푸시 실행과 `gh workflow run pages.yml --ref …` 새 실행 두 번이
  모두 "No artifacts named github-pages"(아티팩트는 올라가 있다: 업로드 완료 0.4초 뒤 조회에 0개). 네 번째 새 실행에서 성공.
  28차 때의 "새 실행 한 번이면 된다"는 운이었고, 성공할 때까지 새 실행을 반복해야 한다. 제출은 라이브 페이지를 본 뒤에 눌렀다.
- Playwright를 전역 설치로만 둔 PC에서 `.mjs`는 `NODE_PATH`를 보지 않는다 — `createRequire(<npm root -g>/x.js)('playwright')`로 불렀다.
- 작업 트리에 다른 작업(agent-one)의 미커밋 변경이 있어도 릴리스에는 영향이 없다: 릴리스는 태그 커밋에서 CI가 빌드하고, MSIX는
  로컬 빌드지만 `Project/AgentOne`은 Avalonia 호스트가 참조하지 않는다. 릴리스 커밋은 경로를 지정해 따로 만들었다.

### 33차 제출 (1.35.0.0, 2026-12-20) + 첫 패키지 플라이트

내용: **Discord × Cluster** — 클러스터 서버에서 디스코드 로비에 연결된 PC들의 터미널이 함께 나오고 이 PC의 것처럼 다룬다(화면, 입력,
키, 승인, 새 터미널, 알림), `/az ws`는 실행 중인 터미널을 맨 위에, 서버에서 원격 탭 이름 바꾸기(우클릭 → Rename…). Partner Center
표기는 Submission 30(ID `1152921505702768905`). GitHub 릴리스 `v0.35.0`(태그 커밋 `b811904`)과 같은 커밋에서 빌드, 패키지
154.1 MB(161,594,189바이트). stage에 `Agent.Common.dll`의 `ClusterChatTerminals`·`Akka.Cluster.dll`·`Discord.Net.WebSocket.dll`
있음, `Wasm\remote`·`CaptureViewModel` 없음 확인. 릴리스 워크플로는 제출 전에 끝났다(windows·macos·linux 성공, macOS `.pkg` 포함,
v0.35.0이 Latest).

**개인정보 처리방침에 문장을 더했다**: 디스코드를 켠 클러스터 서버는 연결된 클라이언트의 이름·탭 상태·스레드로 연 터미널의 화면과
답변을 소유자의 채널로 보낸다(클라이언트 자신은 디스코드로 아무것도 보내지 않는다), 서버의 요청에 시작·이름 바꾸기·대화 목록·
마지막 답변이 더해졌다. `doc-v1.72.0`으로 게시(이번에는 **첫 실행에 성공**)하고 라이브 페이지를 확인한 뒤 제출. 새 권한이 없어 인증
메모는 그대로. 기능 목록에 디스코드·클러스터 한 줄을 더해 17줄.

진행: 9333 Edge는 꺼져 있어 `pw-edge-partner` 프로필로 다시 띄웠고, 로그인은 살아 있었다(로그인 리디렉션이 개요까지 혼자 갔다).
32차(Submission 29)가 게시돼 있어 **Start update** → Submission 30 초안 → CDP 업로드 약 40초에 `v1.35.0.0, X64` 행 → Save →
개요 1.35.0.0 Validated, Updated → What's new(864자)와 기능 17줄을 `listing.md`에서 채우고 다시 열어 둘 다 일치 → Submit for
certification 첫 클릭에 "Update in certification".

**패키지 플라이트(처음, 운영자 요청)**: TestFlight처럼 지정한 Microsoft 계정에만 배포하는 Store 기능. 그룹 **AgentZero insiders**
(Known user group, `psmon@live.co.kr`) → 플라이트 **Insiders**(순위 2) → 같은 1.35.0.0 MSIX 업로드(중복 오류 없음) → Save →
**Submit to the Store**(플라이트의 버튼 이름) → 인증 중(플라이트 제출 ID `1152921505702769661`, 통과 즉시 게시). 방법·함정·테스터 쪽
설치(SmartScreen 경고 없음): `harness/knowledge/_shared/ms-store-package-flight.md`.

## 참고

- 개인 개발자 무료 등록: <https://learn.microsoft.com/en-us/windows/apps/publish/whats-new-individual-developer>
- 회사 계정 무료화(2026-05): <https://blogs.windows.com/windowsdeveloper/2026/05/07/publish-to-microsoft-store-as-a-company-now-with-free-registration-and-faster-onboarding/>
- MSIX 패키지 요구사항(버전 규칙, Store 재서명): <https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements>
- EXE/MSI 요구사항: <https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements>
- Flexible virtualization(MSIX의 AppData 격리): <https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization>
- Desktop app 프로세스 정책(`PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY`): <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>
- 코드 서명 옵션: <https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options>
