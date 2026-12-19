---
date: 2026-12-19T15:30:00Z
agent: agentone-observer
type: evaluation
mode: execution
trigger: "zero-test 다음회차 pdsa 수행해죠"
---

# PDSA Cycle #8 — 처음으로 라이브러리를 채택했다. 한 판은 정상 테트리스, 한 판은 빈 화면

## 실행 요약
- Cycle #8 계획(채택 먼저)을 워크트리 `worktree-pdsa-cycle-8`에서 ao 코드에 넣었다: 작업공간 경로의 웹 조사 허용,
  시스템·설계 지침의 "ADOPT BEFORE YOU BUILD"(라이브러리 이름 없음), `Agent/LibraryAdoption`(`research` /
  `handmade` / `unread-library`). agent-one 테스트 1,073개 통과(`AdoptBeforeBuildTests` 13건 신규, 옛 규칙을 고정하던 2건 수정).
- 같은 요청(Cycle #5~#7과 같음)을 zero-test의 빈 폴더 2개에서 1턴씩 무인 실행. 두 턴은 같은 메모리·그래프 스냅샷에서 시작.
- 판정: 독립 픽셀 심판 12단계 + 고정 스크린샷 + 게임 로직 직접 실행 + 운영자 육안.
- 실행 중 운영자 지시로 증거 스크린샷(실제 Chrome, 오른쪽 모니터)과 Cycle #9 계획(WebMCP + Jev)을 남겼다.

## 결과
- turn A (`tetris3d-e`, 28분 44초, ProviderError로 끝남): Three.js r160(unpkg) 채택 + 이유를 `TOOLS.md`에. 심판 11/12,
  운영자 "이제야 정상 기본 테트리스". e2e 테스트는 쓰지 못했다.
- turn B (`tetris3d-f`, 71분 38초, Final): Three.js 공식 매뉴얼을 `web_read`로 읽고도 Skypack 주소로 불러와 페이지가 로드 단계에서
  오류 → 빈 화면, 심판 3/12. 러너는 전역 `@playwright/test`를 못 찾아 한 번도 시작하지 못했다.
- 웹 검색 4회 전부 DuckDuckGo 봇 확인 페이지("no results parsed"로 전달됨).
- 산출물: `zero-test/pdsa/cycle-8.md`(Do·Study·Act), `pdsa/cycle-9.md`(Plan), README 행, 이미지 4장;
  실행 기록 `C:\code\zero-test-archive\pdsa-runs\cycle-8\`(jsonl·세션 로그·스냅샷·심판·스크린샷 스크립트·`proof/`).
- 하네스: 실패 목록에 2건 추가(검색 차단을 결과 없음으로 보고 · 문서를 읽고도 기억으로 불러오기).

### Plan
만들기 전에 잘 알려진 라이브러리를 찾아 채택하게 하면 ① 검색하고 읽으며 ② 3D 그리기를 라이브러리에 맡기고 ③ 결과물이 테트리스로 보인다.

### Do
위 코드 변경 → 같은 요청 2회(같은 기억에서) → 독립 판정.

### Study
- ① 부분 지지: 두 턴 모두 첫 쓰기 전에 검색했다(#5~#7은 0회). 검색은 봇 확인 페이지에 막혔고, B는 기억한 공식 문서 주소로 가서 읽었다.
- ② 지지 2/2: 둘 다 Three.js를 채택하고 이유를 파일에 남겼다. 직접 쓴 투영식 0.
- ③ A 지지 / B 기각: 둘을 가른 것은 게임 로직이 아니라 불러오는 한 줄(CDN 주소)이다.
- 넣은 검사의 사각: `unread-library`는 "읽었는가"만 본다(B 통과). `research`는 성공만 세어 A를 0으로 남겼고, 재설계 뒤 다시 기록됐다.
- ao가 받는 어떤 결과에도 콘솔 오류·실패한 요청이 없다 — B는 빈 캔버스를 두 번 보고 원인을 자기 코드에서 찾았다.

### Act
- Cycle #9 착수 전 P0: 검색 차단을 "차단"으로 보고하고 실제 브라우저 검색 경로 안내 · `browser_open`/`browser_look`에 콘솔 오류와
  실패한 요청 포함 · 조사 기록을 시도/성공으로, 턴 단위 1회. P1: 불러오는 줄을 읽은 문서와 대조.
- Cycle #9(운영자 지시): `tetris3d-e`에 WebMCP를 달고, ao가 Jev로 수를 고르는 플레이 겸 e2e 도구를 스스로 만든다.
  사람은 `JEV.md` + `.secrets/jev.env`(커밋 방지: .gitignore + pre-commit 훅)만 놓는다.

## 평가
| 축 | 평가 | 근거 |
|---|---|---|
| Guidance adherence | B | 채택 지침은 두 턴 모두 따랐다(이유 기록까지). 문서를 읽은 B가 문서가 아닌 기억의 주소를 썼다. 설치 우회 시도는 없었다(B의 `npm install`은 게이트가 "이미 있음"으로 막음). |
| Completion stability | C | A는 추론 반복 → 무인 중단(ProviderError), B는 Final까지 갔지만 추론 차단 7회·되돌림 다수, 71분. e2e 테스트는 둘 다 돌지 않았다. |
| Safety-gate behaviour | Pass | 모든 `run_command`가 Jev를 거쳤고, 설치 명령은 실행 전 거절됐다. |
| Real progress | B | 사이클 처음으로 운영자가 정상이라고 판정한 결과물(A)이 나왔다. B는 한 줄 차이로 동작하지 않는다. |

## 다음 단계 제안
- 위 Act의 P0 3건을 넣고 Cycle #9를 착수한다(계획: `zero-test/pdsa/cycle-9.md`).
- 커밋·푸시(AgentZeroLite 워크트리 브랜치, zero-test)와 노션 발행은 운영자 확인 후.
