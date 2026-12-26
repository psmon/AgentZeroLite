# Mac App Store 심사 대응 런북 (AgentZero Lite)

심사 결과(승인·반려·질문)가 오면 이 문서대로 대응한다. 배경·실측·등록 기록은
`Docs/avalonia-v2/macos-distribution.md` §4가 원본이고, 여기는 **다음 행동**만 둔다.
Windows 쪽 선례는 `Docs/avalonia-v2/microsoft-store.md` §6(4차 만에 통과 — 반려는 정상 과정이다).

---

## 0. 현재 상태 (2026-11-27)

| 항목 | 값 |
|---|---|
| 앱 | AgentZero Lite · App Store Connect 앱 ID **6825237056** · 번들 ID `com.psmon.agentzerolite` · 팀 `HA39FQRUZG`(sang man park, 개인) |
| 제출 | **4차** — 0.27.3 (빌드 **7**) · submission `470c4654-9dd1-4210-8663-c0e4fae6eaf9` · 2026-11-27 12:15 KST · `WAITING_FOR_REVIEW` |
| 버전 ID | `ec895cda-2710-4017-a0c7-dfaa1cc52f1d`(첫 출시라 0.25.8부터 같은 버전 레코드, 문자열만 바뀜) · 빌드 ID `fa5f606e-3f78-4b1c-9157-a9f26fd24513` · 심사 메모(review detail) `87f61568-ec0b-4507-988b-67ee3eb1d369` |
| 출시 방식 | **MANUAL** — 승인돼도 운영자가 출시를 눌러야 공개 |
| 판매 지역 | 전 지역 **중국 본토 제외**(가이드라인 5) |
| 남은 일 | 대한민국 연락처 확인(App Store Connect → 비즈니스) — Apple 측 오류로 미완. 제출은 막지 않았다. 빈 초안 submission `fe965f27-…`(항목 0, 취소 불가 상태) — 무시 |

### 심사 이력

| 차수 | 버전(빌드) | 결과 | 사유 → 조치 |
|---|---|---|---|
| 1 | 0.25.8 (2), 10-21 제출 | **반려** 2026-10-28 (MacBook Pro 14 Nov 2024) | **2.4.5(i)** 임시 예외 `home-relative-path.read-write "/"`·`absolute-path.read-write "/usr/local/"` 거부(`/opt/homebrew/`는 지적 없음) → 두 예외 삭제, 폴더 선택 + security-scoped bookmark(`SandboxFolderAccess`, `files.bookmarks.app-scope`). **5 Legal(중국)** 메타데이터의 "OpenAI" → 단어 삭제 + 중국 본토 판매 제외. Resolution Center에 조치 답변 |
| 2 | 0.26.6 (3), 10-30 재제출 `38e8bb1c` | **반려** 2026-10-31 (자동 분석, 사람 심사 전) | **2.4.5** `com.apple.security.network.server`에 맞는 기능이 안 보인다 → 실측(샌드박스 + 이 엔타이틀먼트 없음: `127.0.0.1` bind가 `EPERM`) 결과 터미널 렌더러(`LocalAssetServer`)·Markdown 미리보기·플러그인(`PluginAssetServer`)의 loopback 서버에 필수라 **삭제하지 않고 설명**: 심사 메모(`listing.md`)에 용도·검증법(`lsof`) 추가, Resolution Center 답변. 최신 소스 0.26.7 빌드 4로 재제출 |
| 2-1 | 0.26.7 (4), 11-03 같은 submission `38e8bb1c` 재제출 | **운영자 철회** 2026-11-14 (11일간 `WAITING_FOR_REVIEW`, 심사 시작 전) | 대기 중 개정 Apple Developer Program License Agreement 미수락으로 API·공증이 403("A required agreement is missing or has expired") → 계정 소유자가 developer.apple.com/account에서 수락. 수락 후 운영자 지시로 최신 소스로 교체: `asc review submissions-cancel`(→ `DEVELOPER_REJECTED`) → 버전 문자열 0.27.1 → 빌드 5 첨부 → 제출 |
| 3 | 0.27.1 (5), 11-14 제출 `fe965f27` | **운영자 철회** 2026-11-27 (13일 대기 중) | TestFlight에서 탭의 대화형 CLI가 샌드박스에서 동작하지 않음을 발견(claude `/tmp` EPERM, codex raw 모드 실패, Ctrl+C 무시, bash `/etc/profile`) → 0.27.2/0.27.3에서 수정 |
| 4 | 0.27.3 (7), 11-27 제출 `470c4654` | 대기 | 빌드 6·7 모두 **TestFlight 베타 심사 통과 + 내부 테스트** 후 제출. 새 예외 3종(`~/.local/` 읽기 전용, `/private/etc` 셸 시작 파일 읽기 전용, tty `sbpl`)을 심사 메모 맨 앞 재제출 문단과 함께 설명. **sbpl이 정식 심사에서 받아들여지는지가 관건** — 반려되면 §3의 2.4.5(i) 행처럼 Resolution Center 답변이 1차 대응(없으면 터미널 키 입력 자체가 불가) |

확인 기록: 2026-10-25 웹(App Store Connect → 앱 심사)으로 확인 — 여전히 `심사 대기 중`, 메시지 없음.

`.secret/apple-asc.json`에 모든 ID가 있다. `asc`는 `agentzero` 프로필로 로그인돼 있다(시스템 키체인).

## 0-1. TestFlight (공개 베타) — 공유 링크와 운영

| 항목 | 값 |
|---|---|
| 공개 링크 | **https://testflight.apple.com/join/j6yhYKsa** (외부 그룹 *Public Beta*, 인원 제한 꺼짐) |
| 그룹 ID | `cee51229-c726-489a-be68-d6820d944fb8` |
| 설치 페이지 | 2026-12-06부터 **macOS 공식 설치 경로** — `Home/index.html`(Mac 방문자에게 맨 앞 버튼·카드)과 README 설치 표가 이 링크를 가리킨다. 정식판 출시 때 App Store 링크로 바꾼다 |
| 현재 빌드 | 0.29.1 (**9**) 2026-12-08 업로드 · 빌드 ID `31b4360b-6f57-48c2-ae2c-705231f87202` · 12-08 베타 승인(`IN_BETA_TESTING`) — 공개 링크로 배포 중. 0.27.3 (7)은 정식 심사 4차에 붙어 있음 |

- 받는 사람: Mac에 TestFlight 앱(Mac App Store, 무료) 설치 → 링크 열기. 링크는 그룹의 **최신 베타 승인 빌드**를 준다.
- **업로드만으로는 링크에 안 보인다**: 외부 그룹에 추가 + 베타 앱 심사 제출이 필요하다(보통 하루 이내).
  `asc builds add-groups --build-id <ID> --group cee51229-c726-489a-be68-d6820d944fb8 --submit --confirm`
  → `asc testflight distribution view --build-id <ID>`의 `externalBuildState`가 `WAITING_FOR_BETA_REVIEW` → `IN_BETA_TESTING`.
- 빌드 유효기간 **업로드 후 90일**. 새 빌드를 올리면 그 빌드부터 다시 90일.
- **TestFlight와 정식 스토어는 별개 경로**다: 베타 심사 통과가 정식 심사 통과를 뜻하지 않는다(정식이 훨씬 엄격). 두 판은
  번들 ID가 같아 한 Mac에 하나만 깔리고 서로 덮어쓰며, 샌드박스 컨테이너(설정·로그인)는 이어진다. 정식 출시 뒤에도
  링크는 다음 버전의 베타 채널로 남는다.
- **정식 심사 중인 빌드와 무관하게** 새 빌드를 TestFlight에 올려도 된다(정식 제출에 붙은 빌드는 바뀌지 않는다).
- 올리기 전 검증: `MAS_SANDBOX_TEST=1` 테스트 번들로 탭(zsh·bash·claude·codex·hermes)과 웹 플러그인, E2E 패널
  (`harness/knowledge/test-runner/gui-e2e-display.md` macOS 절). 테스트 번들은 TestFlight판과 컨테이너를 같이 쓴다.

## 1. 상태 확인

```sh
asc versions list --app 6825237056 --output table          # WAITING_FOR_REVIEW → IN_REVIEW → PENDING_DEVELOPER_RELEASE | REJECTED
asc submit status --app 6825237056 2>/dev/null || true
```
반려 사유 본문은 App Store Connect 웹 → 앱 → **앱 심사(Resolution Center)** 에 있다(메일은 요약만). 웹은
Playwright로 연다: 스크래치패드의 `apple-pw/browser.mjs`(정식 Chrome `channel: 'chrome'` + 별도 프로필 —
번들 Chromium은 패스키를 USB 키로만 받는다). 로그인은 운영자가 직접.
**Windows PC**(asc·Apple 키 없음): Playwright `launchPersistentContext` + `channel: 'msedge'` 전용 프로필로
`https://appstoreconnect.apple.com/apps/6825237056/distribution/reviewsubmissions`를 열고 운영자 로그인 후
본문 텍스트를 읽는다 — 2026-10-25 이 방식으로 확인했다.

## 2. 승인됐을 때

1. 운영자 확인 후 출시: 웹 → 버전 → **이 버전 출시**(또는 `asc` 해당 명령). 자동 출시하지 않는다.
2. 기록: `macos-distribution.md` §4.4에 승인 일시, 이 문서 §0 갱신.
3. 홈페이지·README(영/한 짝)에 Mac App Store 링크 추가 → `doc-v*` 태그로 Pages 배포.

## 3. 반려됐을 때 — 예상 사유와 준비된 대응

| 가이드라인 | 예상 지적 | 1차 대응(코드 변경 없이) | 2차 대응(변경) |
|---|---|---|---|
| **2.4.5(i)/임시 예외** | `home-relative-path ["/"]`, `/opt/homebrew/`·`/usr/local/` 예외가 과하다 | Resolution Center에 답변: 터미널 호스트이고 자식 셸이 샌드박스를 상속하며, 접근은 사용자가 탭에 입력한 명령에서만 일어난다(심사 메모와 같은 논리, `macos/appstore/listing.md` Notes) | 홈 전체 → 사용자가 고른 폴더만(`files.user-selected` + security-scoped bookmark) + `~/.zshrc`·`~/.claude` 등 명시 경로로 축소. 실측 필요 |
| **2.4.5(iv)** | Settings → CLI Definitions의 Install이 추가 코드를 설치한다 | 사용자의 npm을 사용자가 누를 때만 실행, 앱 기능을 바꾸지 않음을 설명 | 스토어판(샌드박스 감지: `APP_SANDBOX_CONTAINER_ID`)에서는 설치 버튼 대신 **명령 복사/터미널 탭에 입력만** 하도록 변경 |
| **2.1 / 4.2 (기능)** | 심사자가 claude/codex가 안 돈다고 지적 | 해당 도구는 사용자가 설치·인증하는 외부 CLI이며 앱의 핵심은 터미널(zsh) 호스트임을 설명(운영자 결정 2026-10-21: AgentZero는 동작하는 터미널을 띄우는 역할) | 설명문·심사 메모에 제약을 더 명확히 |
| **2.3 (메타데이터)** | 스크린샷·설명 불일치(예: 플러그인·봇이 설정 없이 비어 보임) | 해당 문구 수정 후 재제출(빌드 불필요) | 스크린샷 교체(`macos/appstore/screenshots/`, 1440×900, 알파 없음) |
| **5.1.1 (개인정보)** | "데이터 수집 안 함"과 외부 LLM 전송 | 프롬프트는 사용자가 설정한 엔드포인트로만 가고 개발자는 받지 않음을 설명 | — |
| **2.4.5 엔타이틀먼트 자동 분석** | `network.server` 등 "맞는 기능이 없다"(자동 메시지) | 쓰는 엔타이틀먼트면 Resolution Center 답변 + 심사 메모(App Review Information)에 용도 기재 — 메시지가 두 곳 모두 요구한다. `network.server`의 근거: loopback 서버(2차 반려 참고) | 정말 안 쓰면 삭제 |
| 2.4.5(viii) 등 기타 | — | 사유 원문을 `macos-distribution.md` §4.4에 그대로 기록 후 판단 | — |

원칙: **반려 원문 → 기록 → 답변으로 풀리는지 먼저 → 안 되면 최소 변경**. 메타데이터만 바꾸면 빌드 재업로드 없이
재제출된다. 바이너리를 바꾸면 빌드 번호를 올린다.

## 4. 재빌드·재제출 절차

**대기 중인 제출을 새 빌드로 바꾸기** (2026-11-27 실측 — 반려가 아니라 우리가 철회하는 경우):
```sh
asc review submissions-update --id <대기 submission> --canceled=true --confirm   # CANCELING → COMPLETE, 버전은 DEVELOPER_REJECTED
asc versions update --version-id <버전ID> --version <ver>
asc versions attach-build --app 6825237056 --platform MAC_OS --version-id <버전ID> --build-id <새 빌드ID>
asc review details-update --id <review detail ID> --notes "$(cat notes.txt)"     # 4000자 이하, listing.md Notes와 같게
asc review submit --app 6825237056 --version-id <버전ID> --build-id <새 빌드ID> --dry-run → --confirm
```
첫 출시 전 버전에는 What's New가 없다(로캘에 whatsNew 필드 없음 — 정상).

```sh
export DOTNET_ROOT=$HOME/.dotnet PATH=$HOME/.dotnet:$PATH          # 이 맥: PATH의 dotnet은 9.0뿐
security unlock-keychain -p "$(cat .secret/certs/signing-keychain-password.txt)" ~/Library/Keychains/agentzero-signing.keychain-db
# 스토어판은 Remote(브라우저 원격 제어, LAN listen)를 빼고 publish한다 — build-appstore.sh가 Wasm/remote가 있으면 거부
dotnet publish Project/AgentZeroAvalonia/AgentZeroAvalonia.csproj -c Release -r osx-arm64 --self-contained true -p:UseAppHost=true -p:IncludeRemote=false -p:IncludeChatGateway=false -o publish-avalonia/osx-arm64-mas
# 로컬 샌드박스 확인(선택): MAS_SANDBOX_TEST=1 … build-appstore.sh … → open publish-avalonia/appstore-test/AgentZeroLite.app
MAS_SIGN_ID="Apple Distribution: sang man park (HA39FQRUZG)" \
MAS_PKG_ID="3rd Party Mac Developer Installer: sang man park (HA39FQRUZG)" \
MAS_PROFILE=.secret/certs/AgentZeroLite_MAS.provisionprofile \
  sh Project/AgentZeroAvalonia/macos/appstore/build-appstore.sh publish-avalonia/osx-arm64-mas publish-avalonia/appstore <ver> <build+1>
asc builds upload --app 6825237056 --pkg publish-avalonia/appstore/AgentZeroLite-<ver>-<build>-appstore.pkg --version <ver> --build-number <build> --wait
asc versions attach-build --app 6825237056 --platform MAC_OS --version-id <버전ID> --build-id <새 빌드ID>
asc review submit --app 6825237056 --version-id <버전ID> --build-id <새 빌드ID> --dry-run   # wouldSubmit:true 확인
asc review submit --app 6825237056 --version-id <버전ID> --build-id <새 빌드ID> --confirm   # 첫 제출만
```

**반려 뒤 재제출은 위 마지막 줄이 아니다** (2026-10-30 실측): 반려된 submission(`UNRESOLVED_ISSUES`)이 버전을 계속
잡고 있어 `asc review submit`은 새 초안을 만들고 "could not be safely reused" 충돌로 끝나며, 웹의 "앱 심사에 다시 제출"
버튼도 비활성이 된다. 기존 submission을 다시 내는 것이 맞다:
```sh
asc review items list --submission <반려된 submission ID>                 # 항목 ID, state REJECTED
asc review items update --id <항목 ID> --resolved true                    # → READY_FOR_REVIEW
asc review submissions-submit --id <반려된 submission ID> --confirm       # → WAITING_FOR_REVIEW
```
버전 문자열을 새 빌드에 맞춘 뒤(`asc versions update --version-id … --version <ver>`) 빌드를 붙이고, 그다음 위 세 줄.

- 빌드 번호는 실패한 업로드까지 포함해 매번 올린다. 마지막 업로드는 TestFlight 빌드 9(0.29.1, 2026-12-08) → 다음은 **10**
  (올리기 전에 §0-1의 현재 빌드를 확인).
- 제출한 빌드의 소스 커밋에 `mas-<버전>-b<빌드>` 태그를 단다(`git tag -a … && git push origin <태그>` — `v*`·`ci-*`가 아니라
  어떤 워크플로도 돌지 않는다). 재제출 때 `git log --oneline <태그>..origin/main`으로 그 사이 변경을 본다. 있는 태그: `mas-0.27.1-b5`.
- 대기 중인 제출을 철회하고 새 빌드로 바꾸면 대기 순서는 처음부터 다시 시작한다.
- 심사 맥에서 `.secret/`은 메인 체크아웃(`~/code/AgentZeroLite/.secret`)에만 있다 — 워크트리에서 빌드하면 절대 경로로 넘긴다.
- `dotnet publish`가 `Project/version.txt`나 `Project/AgentOne/version.txt`를 올리면 커밋 전에 되돌린다.
- 반려 대응으로 엔타이틀먼트를 바꾸면 `MAS_SANDBOX_TEST=1` 번들로 GUI 기동·`-cli status`·zsh 탭을 먼저 확인한다
  (워크스페이스는 컨테이너 DB `CliGroups`에 한 줄 넣으면 된다). 확인 뒤 테스트 데이터는 지운다.
- 심사 메모 수정: `asc review details-update --id 87f61568-ec0b-4507-988b-67ee3eb1d369 --notes "…"`
  (원본 `macos/appstore/listing.md`를 먼저 고치고 같은 내용을 넣는다).

## 5. 함정 (이미 한 번씩 밟은 것)

- 샌드박스 GUI가 즉시 abort → apphost가 아니라 `macos/launcher` 런처가 들어갔는지(`otool -L … | grep AppKit`).
- 번들 안 모든 실행 파일에 샌드박스 엔타이틀먼트(ITMS-90296) — 보조 실행 파일은 `inherit.entitlements`.
- `com.apple.application-identifier`가 든 엔타이틀먼트를 프로파일 없이 ad-hoc 서명하면 실행 즉시 죽는다(테스트 모드는 빼고 서명).
- 스크린샷 업로드는 알파 채널 PNG를 거부한다.
- `.github/workflows/` 수정을 푸시하려면 gh 토큰에 `workflow` 권한.
- 인증서·프로파일 만료 2027-10-21(Developer ID는 2027-11-20) — 만료 전 재발급, CI Secrets도 교체.
