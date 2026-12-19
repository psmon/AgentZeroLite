# MS Store 패키지 플라이트 — 한정 공유 배포 (AgentZero Lite)

Microsoft Store의 **package flight** 는 Apple TestFlight에 해당한다: 지정한 Microsoft 계정(테스터)에게만 다른 패키지를
Store로 배포한다. 일반 제출(non-flighted)과 **따로** 인증을 받고, 공개 Store 페이지·일반 사용자에게는 영향이 없다.
처음 만든 날: 2026-12-20 (v0.35.0 = MSIX 1.35.0.0, Store 33차 제출과 같은 날). 제출 기록 전체는
`Docs/avalonia-v2/microsoft-store.md`, 이 문서는 플라이트의 **방법**만.

## 지금 있는 것

| 항목 | 값 |
|---|---|
| 제품 | AgentZero Lite, Store ID `9NRHDFMD38H7` |
| 플라이트 그룹 | **AgentZero insiders** — Known user group(이메일로 지정), 멤버 `psmon@live.co.kr` 1명 (2026-12-20) |
| 플라이트 | **Insiders** — 그룹 AgentZero insiders, 순위 2(일반 제출은 항상 최하위 1), 첫 제출 ID `1152921505702769661` |
| 첫 패키지 | `AgentZeroLite_1.35.0.0_x64.msix` — 일반 33차 제출과 **같은 파일·같은 버전** (받아 줬다) |
| 게시 옵션 | Publish as soon as possible (인증 통과 즉시) — 일반 제출은 Publish now를 누를 때까지 보류 |

## 만드는 순서 (Partner Center, 9333 Edge)

1. **그룹** — 개요 → Manage package flights → *Create new package flight* → *Create a flight group* (새 탭,
   `…/dashboard/analytics/customers/add`). `#groupName`, 첫 라디오 = **Known user group**, `#NewFlightGroup_Emails`
   (쉼표·세미콜론·공백·줄바꿈 구분, 최대 10,000명), `#createNewFlightGroupSubmit`. 결과는 *Customer groups* 목록
   (`…/analytics/customers`)에 "Known user group · 인원 · 날짜". 다른 유형 **Device rollout group** 은 설치 기기의 %로
   나누는 것(Private Preview) — 쓰지 않았다.
2. **플라이트** — `…/products/9NRHDFMD38H7/flighttrains/create`: `#Flight_Name`, 그룹 체크박스, *Create flight* →
   플라이트 제출 페이지(`…/submissions/<id>`: Flight overview · Packages · Flight options)로 바로 간다.
3. **패키지** — `…/submissions/<id>/packages`에서 CDP `DOM.setFileInputFiles`(일반 제출과 같은 방법) → 약 55초 뒤
   `v1.35.0.0` 행 → **Save** → 개요에 `Validated · Complete`.
4. **제출** — 플라이트 개요의 버튼은 *Submit for certification* 이 아니라 **Submit to the Store**. 누르면
   `…/certificationstatus`(Pre-processing → Certification → Publishing).

다음 버전부터는 2~4만 한다(그룹·플라이트는 남아 있다): 플라이트를 열고 새 제출 → 패키지 → Submit to the Store.

## 자동화에서 걸린 것 (실측)

- **그룹 체크박스는 웹 컴포넌트 안에 있다** — `document.querySelectorAll('input[type=checkbox]')`는 0개, Playwright
  로케이터는 1개를 찾는다. 라벨 텍스트 클릭은 체크하지 않았다 → `locator('input[type=checkbox]').first().check({force:true})`
  후 `isChecked()`로 확인.
- 그룹 생성 링크는 **새 탭**으로 열린다(`ctx.pages()`에서 `/customers/add`를 찾는다). 만든 뒤 플라이트 생성 화면을 다시
  열어야 그룹이 목록에 나온다.
- 일반 제출에 이미 넣은 버전(1.35.0.0)을 플라이트에도 넣었는데 중복 오류가 없었다. 단, **누가 무엇을 받는지는 버전이
  정한다**: 그룹 사람은 자기에게 열린 것 중 **가장 높은 버전**을 받는다(같은 버전이면 둘 중 무엇이든 같은 패키지).
  플라이트가 의미 있으려면 다음부터는 **플라이트에 먼저, 더 높은 버전**을 올린다.
- 일반 제출이 인증 중이어도 플라이트는 따로 만들고 제출할 수 있었다.

## 테스터 쪽 (설치와 경고)

- 테스터는 그룹에 든 **Microsoft 계정으로 Store 앱에 로그인**한 PC에서, 평소 Store 페이지
  (`https://apps.microsoft.com/detail/9NRHDFMD38H7`)로 설치·업데이트한다. 플라이트 전용 링크는 없다. 게시 뒤 보이기까지
  최대 24시간, 이미 설치돼 있으면 Store → 라이브러리 → 업데이트 받기.
- **경고가 없다**: Store가 서명한 MSIX를 Store 앱이 설치하므로 SmartScreen("Windows의 PC 보호")도, 관리자 권한 창도
  뜨지 않는다. 다운로드판 `Setup.exe`는 Windows 코드 서명이 없어서 처음에 SmartScreen이 막고 "추가 정보 → 실행"을
  눌러야 한다(서명 계획은 `code-signing.md` — 보류 중). → **초대한 사람에게는 다운로드판 대신 플라이트**가 깨끗한 길이다.
- Store판의 한계는 그대로다: 데이터 폴더가 패키지 저장소로 격리되고, Remote(📡)·채팅 캡처는 Store판에 없다(디스코드·
  클러스터는 있다). 다운로드판과 데이터가 공유되지 않는다.

## 멤버 추가·운영

- 멤버 추가: Partner Center → *Customer groups* (`…/analytics/customers`) → AgentZero insiders → 이메일 추가 → 저장.
  플라이트를 다시 만들거나 다시 제출할 필요는 없다.
- 테스터에게는 동의를 받는다(Partner Center 안내: 일반 제출 대신 플라이트를 받는 데 동의한 사람만).
- 플라이트를 끝내려면 플라이트를 삭제하거나 그룹에서 뺀다 — 그 사람은 다음 업데이트부터 일반 제출을 받는다(MS 문서 기준, 아직 해 보지 않음;
  이미 더 높은 버전을 받은 사람은 일반 제출이 그 버전을 넘을 때까지 그대로일 것이다).
