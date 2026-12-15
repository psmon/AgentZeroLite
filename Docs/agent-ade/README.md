# ADE 기능 갭 분석 — AgentZero (Avalonia) 기준, 2026-12

> 스냅샷: 2026-12-14 · 대상 호스트: `Project/AgentZeroAvalonia` (정식 호스트)
> 선행 문서: `Docs/agent-orca/` (2026-08, WPF 시절 orca 1차 영입), `Docs/agent-herdr/` (상태 감지)
> 목적: 2026년 말 ADE(Agentic Development Environment) 도구들이 공통으로 갖춘 기능과 AgentZero의
> 현재 기능을 대조해, **다음 개발 착수 후보**를 우선순위로 정리한다.

## 1. 조사 범위

| 분류 | 도구 |
|---|---|
| 독립/OSS ADE | orca (v1.4.310, 2026-12-14), Conductor, Paradev(구 Superset), Emdash, Jean, Parallel Code, Nimbalyst(구 Crystal), Vibe Kanban, Sculptor, Claude Squad, Uzi, cmux |
| 벤더 | Claude Code (desktop / web / CLI), OpenAI Codex app, Cursor(→ "Grok Build"로 개명 보도), GitHub Copilot agent + VS Code Agents Window, Google Antigravity / Jules, Warp, Zed(ACP), JetBrains Air, Kiro, Amp |

시장 변동(같은 조사에서 확인, 각 출처 기준): Crystal은 Nimbalyst로 대체(2026-02), Vibe Kanban 운영사 종료
(2026-04, 커뮤니티 OSS로 지속), Terragon 종료, Dagger container-use 아카이브, Conductor는 Meta 합류 발표 후
번복(0.93 → 0.94.2). 출처 URL은 §6.

## 2. 2026년 ADE의 공통 기능 (합의된 방향)

조사한 도구 대부분이 갖춘 것(table stakes)과 드문 차별화 요소를 나눈다.

**Table stakes**
1. **작업 1개 = git worktree 1개 + 브랜치 + 에이전트** — 생성이 기본 동작이고, gitignore된 파일 복사 목록
   (`.worktreeinclude`: orca, Conductor, Claude Code desktop 공통), setup / archive 스크립트, 정리 명령이 붙는다.
2. **세션 인박스** — 여러 프로젝트의 세션을 상태(Working / Blocked / Needs-input / Done), 변경 +/− 수,
   읽지 않음 표시와 함께 한 곳에서 본다(VS Code Inbox mode, Warp 관리 패널, Parallel Code 보드).
3. **diff 리뷰가 대화가 됨** — 줄/범위 주석을 묶어 에이전트에 보내고, 리뷰 범위를 "이번 세션" / "**직전 턴**"으로 좁힌다.
4. **PR · CI · 머지를 앱 안에서** — PR 생성, CI 상태, 리뷰 스레드, 실패한 체크·리뷰 주석을 에이전트에 재투입,
   auto-merge(Conductor Checks 탭, Claude Code desktop, Paradev, Emdash, VS Code Agent merge).
5. **자리를 비워도 받는 알림·승인** — OS 알림, 모바일 푸시, 폰에서 승인. 사용 중이면 알림을 누름(presence).

**흔하지만 보편적이지 않음**: 이슈(GitHub/Linear/Jira) → worktree 시작, 내장 브라우저/프리뷰로 자기 검증,
스케줄·이벤트 자동화와 그 결과를 받는 **리뷰 큐**(Codex app), 계획/작업목록 등 검토 가능한 아티팩트.

**드문 차별화**: 턴 단위 체크포인트+되감기(Conductor: 매 응답 전 private git ref), 워크스페이스별 포트 블록
(Conductor `CONDUCTOR_PORT` 10개), 코디네이터↔워커 메일(orca orchestration), 줄 단위 AI 작성자 표시(orca),
다른 모델의 2차 리뷰(Parallel Code), 유휴 에이전트 hibernation(orca: 30분 유휴 → 종료, 포커스 시 `--resume`),
PR 스택(Conductor), ACP로 타사 에이전트 호스팅(Zed / JetBrains).

## 3. AgentZero 현재 위치

### 이미 갖췄거나 앞선 것

| ADE 기능 | AgentZero (Avalonia) | 비고 |
|---|---|---|
| 세션 상태 목록 + 주의 알림 | ACTIVE SESSIONS, 코너 팝업 + 작업표시줄 깜빡임, OSC 9/777/99 | Claude 상태 파일 · Codex rollout · Hermes state.db를 읽음 — 화면 스크래핑보다 정확 |
| 에이전트가 들어간 worktree 추적 | `WorktreeAffiliation` (탭은 그대로, 트리 표시가 따라감) | **다른 도구에 없음** — 대부분 "앱이 만든 worktree"만 안다 |
| diff 줄 주석 → 에이전트 | ± DIFF 탭 `DiffReviewViewModel.SendToTerminal` (+ AI 변경 Revert/Keep) | orca·Conductor와 동급 |
| 세션 재개 | 재개 대화상자, worktree 세션 포함, `OPEN IN` 중복 방지 | Conductor 0.99 auto-resume와 동급 이상 |
| 원격 / 모바일 | Remote(브라우저), Discord, Cluster(LAN의 여러 PC) | Cluster ≈ orca `--on <machine>`, Jean "Run on" |
| 서브에이전트 표시 | Agent Stage crew (Claude / Codex / Hermes) | Warp pills, Claude desktop 태스크 패널과 같은 방향 |
| 비용 | Settings → Budget (월 캡, 모델·프로젝트별) | |
| 앱을 도구로 (CLI/MCP) | `-cli` 표면 전체, MCP 클라이언트, 플러그인 브리지 | |
| 에이전트 간 대화 | 핸드셰이크 / `DONE()` 역채널, PeerSignalInbox | orca 메일과 다른 방식(터미널 경유) |

### 빠진 것 — 핵심 갭

| # | 갭 | 현황 / 재사용 가능한 부품 |
|---|---|---|
| G1 | **작업 → worktree 생성 흐름** | Avalonia `worktree`는 `list\|open\|close`만 있다. `ZeroCommon/Module/GitWorktreeBuilder`(add/remove, 테스트 있음)와 `TrustPresetWriter`가 있으나 호스트 UI·CLI가 없다 |
| G2 | **PR · CI · 머지 루프** | 없음. `gh` 연동 0건 |
| G3 | **인박스 강화** (변경 +/−, 읽음·완료, "다음 대기 세션" 이동) | ACTIVE SESSIONS의 상태만 있음 |
| G4 | **터미널 에이전트의 턴 단위 체크포인트** | 봇 AI 모드만 `AiChangeJournal`로 Revert. 턴 경계(busy→idle)는 이미 감지 중 |
| G5 | **오케스트레이션 (Run/Task/Dispatch)** | `ZeroCommon/Orchestration` 코어 + 메시지는 있으나 CLI·배선이 WPF에만 있음 |
| G6 | **스케줄 자동화 + 리뷰 큐** | `ZeroCommon/Automations/AutomationSchedule` + 엔티티는 있음, 스케줄러는 WPF `AutomationScheduler`에만 있음 |
| G7 | 유휴 에이전트 hibernation | 재개 카탈로그·`OpenSessionId`가 있어 기반은 있음 |
| G8 | 이슈 → worktree | 없음 (G1·G2 위에 얹힘) |
| G9 | 포트 블록 / 프리뷰 브라우저 | Browser 페이지 자체가 Avalonia ⏳ |
| G10 | 다른 모델의 2차 리뷰 | External LLM / Decision AI 자산 있음 |

## 4. 착수 후보 — 우선순위

비용은 기존 부품을 쓴다는 전제의 추정이다. 순서는 **레버리지 ÷ 비용**과 의존 관계로 정했다.

### Tier 1 — table stakes, 부품이 대부분 있음

**ADE-1 · 새 작업 = worktree + 에이전트 탭** (G1) — ⏸ **보류 (2026-12-15 operator: worktree 분리는 개발자 선택, 강제하지 않음)**
- 사이드바 저장소 행의 `＋ New task`, 팔레트, `-cli worktree create <name> [--agent claude|codex] [--prompt …]`.
- 흐름: 이름 → 브랜치 `az/<name>` (현재 HEAD에서) → `<repo>/.agentzero/worktrees/<name>` 생성(Claude의
  `.claude/worktrees/`, Codex의 `$CODEX_HOME/worktrees/`와 겹치지 않게) → `.worktreeinclude` 복사 → setup 스크립트
  → 중첩 워크스페이스로 열기 → 선택한 에이전트 탭 시작(Codex는 trust preset) → 첫 프롬프트는 `TerminalSubmit`.
- 설정 파일 `.agentzero/worktree.json`: `setup` / `archive` 명령, `defaultTabs`, `setupPolicy: wait-for-setup`.
  호환을 위해 `orca.yaml`의 `scripts.setup/archive`도 읽는 것을 검토.
- 환경 변수: `AGENTZERO_ROOT_PATH`, `AGENTZERO_WORKTREE_PATH`, `AGENTZERO_WORKSPACE_NAME`, `AGENTZERO_PORT`(10개 블록,
  작업별로 할당·저장). 터미널 환경은 `TerminalEnvironment`가 만든다(상속 아님).
- 보관(archive): archive 스크립트 → 커밋 안 된 변경이 있으면 거절(강제 옵션 있음) → `git worktree remove`, 브랜치는 남김.
- 헤드리스 테스트: 브랜치/경로 이름 규칙, include 패턴 매칭, 포트 할당 충돌, 설정 파싱.

#### ADE-1이 없애는 불편 — 개발자 입장에서

**상황**: 에이전트 두세 개에게 서로 다른 일을 동시에 맡기려 한다. 예를 들면 Claude에게 버그 수정, Codex에게 새
기능, 또 다른 Claude에게 리팩터링을 맡기는 경우다.

**지금 (ADE-1 없음)** — 방법은 둘이고, 둘 다 손이 많이 가거나 사고가 난다.

*방법 A: 모두 같은 폴더(main)에서 돌린다*
- 두 에이전트가 같은 파일을 동시에 고쳐 서로의 수정을 덮어쓴다. 한쪽 diff에 다른 쪽 변경이 섞여 리뷰·커밋이
  불가능해진다(어느 줄이 누구의 것인지 모름).
- 빌드 산출물이 부딪친다. .NET이면 한 에이전트가 `bin/obj`를 쓰는 동안 다른 쪽 빌드가 파일 잠금으로 실패하고,
  이 저장소처럼 Debug GUI가 떠 있으면 `bin/Debug`의 exe가 잠겨 있어 다른 에이전트의 빌드가 깨진다.
- 한 에이전트가 테스트를 돌리는 사이 다른 에이전트가 소스를 바꿔, 실패 원인이 자기 코드인지 아닌지 알 수 없다.

*방법 B: worktree를 손으로 만든다* — 작업 하나마다 다음을 반복한다.
1. 셸에서 `git worktree add <경로> -b <브랜치>` (경로·브랜치 이름을 매번 정함)
2. git이 따라오지 않는 파일을 손으로 복사: `.env`, `.secret`, 로컬 설정 — 빠뜨리면 에이전트가 "API 키 없음"으로
   실패하거나, 키를 찾겠다고 다른 폴더를 뒤진다
3. 의존성 준비(`npm install`, `dotnet restore`, 모델·캐시 링크) — 빠뜨리면 에이전트의 첫 몇 턴이 환경 복구에 쓰인다
4. Codex라면 "이 폴더를 신뢰하시겠습니까?" 프롬프트에 답함 — 첫 프롬프트를 자동으로 보낼 때 이 질문이 키 입력을 가로챈다
5. AgentZero에서 그 폴더를 워크스페이스로 열고, 탭을 만들고, 에이전트를 고르고, 프롬프트를 붙여 넣음
6. dev 서버를 띄우는 작업이면 포트를 손으로 바꿈 — 두 worktree가 모두 5173/5000을 쓰려다 두 번째가 실패한다
7. 끝나면 정리: worktree 제거, 브랜치 정리. 잊으면 오래된 worktree와 브랜치가 쌓이고, 급하게 `--force`로 지우다
   커밋 안 한 작업을 잃는다

*방법 C: 에이전트에게 "worktree에서 해"라고 말한다* — Claude는 세션 중간에 `.claude/worktrees/<name>`을 만들고
Codex는 실행할 때 `--worktree`로 `$CODEX_HOME` 아래(저장소 밖, detached HEAD)에 만든다. 위치와 규칙이 에이전트마다
다르고, `.env` 복사·setup·포트는 여전히 아무도 해 주지 않는다. AgentZero는 그 이동을 사후에 *추적*할 뿐이다
(`WorktreeAffiliation`).

**ADE-1 이후** — `＋ New task`에서 이름·에이전트·첫 지시를 넣으면 끝이다.

| 불편 | 지금 | ADE-1 |
|---|---|---|
| 에이전트끼리 파일 충돌 | 같은 폴더면 피할 수 없음 | 작업마다 별도 폴더·브랜치가 기본 |
| 빌드 산출물·잠금 충돌 | `bin/obj`, 실행 중인 exe가 잠김 | worktree마다 산출물이 따로 |
| worktree 준비 | 명령 4~7단계를 매번 손으로 | 클릭 한 번(또는 `-cli worktree create`) |
| `.env` 등 git 밖 파일 | 손으로 복사, 자주 빠뜨림 | `.worktreeinclude` 목록대로 자동 복사 |
| 의존성 설치 | 에이전트 첫 턴이 환경 복구에 쓰임 | setup 스크립트를 먼저 실행하고, 성공한 뒤에 에이전트 시작 |
| Codex 신뢰 프롬프트 | 첫 프롬프트를 가로챔 | 시작 전에 trust preset 기록 |
| dev 서버 포트 충돌 | 손으로 바꿈 | 작업마다 `AGENTZERO_PORT` 10개 묶음 |
| 위치·이름 규칙 | 사람·에이전트마다 제각각 | `.agentzero/worktrees/<name>` + `az/<name>` 하나 |
| 정리 | 잊거나, 강제 삭제로 작업 손실 | archive: 스크립트 실행 → 미커밋 변경이 있으면 거절 → 제거(브랜치는 남김) |
| 리뷰 | 섞인 diff | 작업 = 브랜치 하나라 ± DIFF·PR(ADE-2)이 그 작업만 보여 줌 |

**한 문장으로**: 지금은 "에이전트 여러 개를 동시에 돌리는 것"이 *가능은 하지만 매번 준비·정리 비용을 내야 하고,
비용을 아끼면 충돌로 되돌아온다*. ADE-1은 그 비용을 0에 가깝게 만들어 병렬 실행을 기본값으로 바꾼다. 다른 ADE
도구들이 이것을 table stakes로 두는 이유이고, ADE-2(PR)·ADE-5(오케스트레이션의 워커)·ADE-6(자동화)·ADE-8(이슈)이
모두 "작업 하나 = worktree 하나"를 전제로 하는 이유다.

**ADE-1이 해결하지 않는 것**: 서로 다른 브랜치의 결과를 합칠 때의 머지 충돌(나중에 드러날 뿐 사라지지는 않음),
worktree마다 의존성을 새로 설치하는 디스크·시간 비용(공유 캐시 링크로 줄일 수 있으나 0은 아님), 에이전트가 만든
코드의 품질.

**ADE-3 · 인박스 강화** (G3, 작음)
- ACTIVE SESSIONS 행에 해당 트리의 `+n −m`(`git diff --numstat` 캐시, 1.5 s 패스에 맞춤), "확인함 / 완료" 표시,
  **다음 대기 세션으로 이동** 단축키(Parallel Code Ctrl+Tab 방식)와 팔레트 명령.

**ADE-2 · PR · CI 루프** (G2) — worktree 없이 현재 브랜치 기준으로도 동작
- `gh` CLI를 쓴다(토큰을 저장하지 않음, 설치 여부만 확인). worktree 브랜치별 PR 칩(없음 / 열림 / CI 실패 / 승인 / 머지),
  Checks 패널: CI 결과 + 리뷰 스레드 → **"에이전트에 보내기"**(기존 `DiffReviewPrompt` 경로) → PR 생성 / 머지.
- 머지는 버튼과 `-cli`로만 실행한다(자동 머지 없음 — 이 프로젝트의 "operator 승인" 규칙).

### Tier 2 — AgentZero 감지 자산과 잘 맞는 차별화

**ADE-4 · 턴 단위 체크포인트 + 직전 턴 diff** (G4)
- 턴 시작(Claude `busy`, Codex `task_started`, Hermes 사용자 행)마다 그 탭 트리의 작업 상태를 임시 인덱스
  (`GIT_INDEX_FILE` + `add -A` + `write-tree` + `commit-tree`)로 `refs/agentzero/cp/<tab-uid>/<seq>`에 기록한다.
  브랜치·HEAD·사용자 인덱스는 건드리지 않는다.
- ± DIFF에 **"직전 턴"** 범위, 턴 목록에서 **파일 되돌리기**(대화는 되돌리지 않음).
- Claude `/rewind`는 Bash로 고친 파일을 잡지 못한다. 이 방식은 셸 편집까지 포함한다. Conductor만 가진 기능이다.

#### 단일 폴더 운용에서의 ADE-4 (2026-12-15 operator 결정 이후 1순위)

worktree 분리를 강제하지 않으므로, 여러 에이전트가 **한 폴더**에서 일하는 것이 정상 운용 방식 중 하나다. 이때
가장 아픈 곳은 "누가 무엇을 바꿨는지 모르는 것"과 "한 턴이 망친 것을 골라 되돌릴 수 없는 것"이다. ADE-4는 이 두
가지를 worktree 없이 해결한다.

- **턴 경계에서 두 번 찍는다**: 턴 시작(busy 진입)과 턴 끝(done)에 그 탭의 트리를 스냅샷한다. 턴 diff = 시작→끝.
  커밋이 없어도, 에이전트가 무엇으로 고쳤든(Edit 도구, 셸, 스크립트) 그 턴에 바뀐 파일과 줄이 정확히 나온다.
- **겹침을 정직하게 표시**: 같은 트리에서 다른 탭이 같은 시간대에 working이었으면(ACTIVE SESSIONS가 이미 안다)
  턴 diff에 "겹침: <ws/tab>이 동시에 작업 중 — 이 diff에 그쪽 변경이 섞였을 수 있음"을 붙인다. 겹치지 않은 턴의
  diff는 그 에이전트의 것이다. 단일 폴더에서도 대부분의 턴은 귀속이 확정된다.
- **파일 단위 되돌리기, 남의 변경은 보호**: 되돌리기는 그 턴이 바꾼 파일만 시작 스냅샷으로 돌린다. 턴 끝 이후
  그 파일이 다시 바뀌었으면(다른 에이전트나 사람이) 거절하고 차이를 보여 준 뒤 확인을 받는다.
- **저장소 상태 무간섭**: 섀도 저장소(아래)의 인덱스 + `commit-tree` + 전용 ref만 쓴다. 브랜치, HEAD, 사용자의 스테이징, stash
  스택(다른 세션과 공유됨)은 건드리지 않는다. 탭당 최근 N개(기본 50)만 남기고 오래된 ref를 지운다.
- 큰 저장소에서 스냅샷 비용을 실측해 상한을 둔다.

#### "커밋 없이"와 "git 없이"는 다르다 (2026-12-15 보강)

| 조건 | 턴 diff · 되돌리기 | 방법 |
|---|---|---|
| git 저장소 폴더, 커밋 안 함 | ✅ | 커밋은 필요 없다. 작업 트리 그대로를 스냅샷 |
| **git 저장소가 아닌 폴더** (PC에 git은 설치됨) | ✅ (섀도 저장소) | 아래 참고 |
| PC에 git 자체가 없음 | ❌ (기능 꺼짐) | 자체 스냅샷 엔진이 필요 — 비용 대비 보류 |

**섀도 저장소 방식** — 스냅샷을 사용자 폴더의 `.git`이 아니라 앱 데이터 아래 전용 저장소
(`%LOCALAPPDATA%\AgentZeroLite\checkpoints\<폴더 해시>.git`)에 둔다. git을
`--git-dir=<섀도> --work-tree=<사용자 폴더>`로 부르면 사용자 폴더에는 아무것도 생기지 않는다.
- **git 저장소가 아닌 폴더도 된다**: 그 폴더에 `.git`이 없어도 섀도 저장소가 작업 트리로 삼는다.
- **git 저장소도 같은 방식으로 처리하기를 권장한다**: 사용자 저장소의 object store와 ref 목록(`git log --all`, `--mirror`
  push)에 체크포인트가 섞이지 않는다. 작업 트리 안의 `.gitignore`는 섀도 저장소에서도 그대로 적용되고, 저장소의
  `.git/info/exclude`는 `core.excludesFile`로 넘긴다. `.git` 폴더 자체는 git이 항상 제외한다.
- **git 저장소가 아닌 폴더의 위험**: `.gitignore`가 없으므로 `node_modules`, `bin/obj`, `.venv` 같은 폴더가 통째로
  스냅샷에 들어갈 수 있다. 기본 제외 목록 + 파일 크기 상한(예: 10 MB 넘는 파일 제외) + 파일 수 상한(넘으면 그 폴더는
  기능 끄고 이유 표시)을 둔다.
- PC에 git이 없으면: 기능을 끄고 "git 설치 시 사용 가능"을 표시한다(설치는 하지 않음 — 에이전트 CLI 설치처럼
  사람이 고른다). git 없는 자체 스냅샷 저장소는 diff 엔진은 이미 있으나(`ZeroCommon/Module/TextDiff`, 아래) 파일
  보관·무시 규칙·용량 관리를 직접 만들어야 해서 보류.

#### 기존 Code view ± DIFF 탭과의 비교 (2026-12-15)

Code view의 ± DIFF 탭(`DiffReviewViewModel`)에는 이미 비교 대상(source)이 둘 있다. ADE-4는 같은 탭의 **세 번째 source**다.

| | ① Working tree (기존) | ② AI changes (기존) | ③ 턴 (ADE-4) |
|---|---|---|---|
| 무엇과 무엇을 비교 | `git diff HEAD` + untracked = **마지막 커밋 이후 전부** | 봇 AI 모드가 처음 쓰기 전 원본 ↔ 지금 파일 | 탭의 **턴 시작 스냅샷 ↔ 턴 끝 스냅샷** |
| 누구의 변경 | 모두 섞임(사람, 모든 에이전트) | **봇 AI 모드만** (`write_file`/`edit_file`) | **특정 탭의 에이전트 한 턴** (겹침은 표시) |
| 어떻게 아는가 | git에 묻는다 | 쓰기 직전 가로채기(`WorkspaceToolHost` → `AiChangeJournal.BeforeWrite`) | 턴 경계 감지(상태 파일/rollout) + 스냅샷 |
| 터미널 에이전트(Claude/Codex 탭) | 보이지만 구분 불가 | **안 보임** — 외부 프로세스라 쓰기를 가로챌 수 없음 | 보임, 턴별로 |
| 셸·스크립트로 바뀐 파일 | 보임 | 안 보임 (도구 경유 쓰기만) | 보임 |
| 단위 | 커밋 이후 누적 하나 | 파일별 누적 하나 | **턴별 목록** |
| 되돌리기 | 없음 | 파일별 Revert / Keep | 턴의 파일별 되돌리기 (이후 변경 있으면 확인) |
| 수명 | git 상태 그대로 | **메모리, 앱 실행 동안만** | 디스크(섀도 저장소), 재시작 후에도, 탭당 50개 |
| git 저장소 아닌 폴더 | ❌ "not a git repository" | ✅ | ✅ (섀도 저장소, git 실행 파일 필요) |
| 줄 주석 → 에이전트 | ✅ | ✅ | ✅ (같은 경로 재사용) |

**정리**: ②가 가장 가깝다 — "원본을 기억했다가 보여 주고 되돌린다"는 발상이 같다. 차이는 ②가 **앱이 직접 쓰는
경우에만** 원본을 잡을 수 있다는 점이다. 터미널 탭의 Claude·Codex는 별도 프로세스라 쓰기 직전에 끼어들 수 없으므로,
ADE-4는 가로채기 대신 **턴 경계 스냅샷**으로 같은 결과를 얻는다. ①은 "지금 무엇이 바뀌어 있나"에는 답하지만
"누가 언제 바꿨나"에는 답하지 못한다.

**재사용 (새로 만들 것이 줄어듦)**: diff 파서 `GitDiffReader`, 텍스트 diff `TextDiff.Compute`, git 실행 규칙
(`GitDiffRunner`의 셸 없음·프롬프트 끔·시간 제한), 행 view-model·줄 주석·`SendToTerminal`·Revert/Keep UI 전부.
**새로 만들 것**: 섀도 저장소 스냅샷/복원(ZeroCommon, 헤드리스 테스트), 턴 경계 → 스냅샷 트리거 배선, 턴 목록 UI,
겹침 판정. ②를 ③으로 대체하지는 않는다 — ②는 턴 감지와 무관하게 봇 쓰기를 즉시 잡는다.

#### UX — 워크스페이스 우클릭 → 턴 기록 창 (2026-12-15 operator 방향)

**표현 계층이 다르다.** Code view(`📄 CODE | ⎇ GIT LOG | ± DIFF`)는 **폴더(트리) 계층**이다 — 포커스된 터미널이
일하는 트리(워크스페이스 또는 그 worktree)를 따라가며 그 폴더의 파일·커밋·변경을 보여 준다. 턴은 **작업 계층**이다 —
워크스페이스의 탭(에이전트)이 소유하고, 에이전트가 worktree로 옮겨 가면 한 탭의 턴이 여러 트리에 걸친다
(`WorktreeAffiliation`). 그래서 Code view의 DIFF에 넣는 안(초안: DIFF의 세 번째 source)은 **철회**하고, 턴 기록은
**워크스페이스에 붙은 별도 창**으로 둔다. Code view는 바꾸지 않는다.

**진입 — 사이드바 우클릭 메뉴** (지금 메뉴: Open folder / 경로 복사)

```
워크스페이스 행 우클릭                      worktree 행 우클릭
┌──────────────────────────────┐          ┌──────────────────────────────┐
│ ⏱ 턴 기록…              ← 신규│          │ ⏱ 이 worktree의 턴 기록… ← 신규│
│ ──────────────────────────── │          │ ──────────────────────────── │
│ Open folder                  │          │ Open as its own workspace    │
│ ──────────────────────────── │          │ Open worktree folder         │
│ Copy absolute path           │          │ ──────────────────────────── │
│ Copy relative path           │          │ Copy absolute / relative     │
└──────────────────────────────┘          └──────────────────────────────┘
```

- 워크스페이스 메뉴 → 그 워크스페이스 전체(모든 탭, 모든 트리)의 턴 기록 창.
- worktree 메뉴 → 같은 워크스페이스 창을 **그 트리로 필터한 상태**로 연다(창은 워크스페이스당 하나).
- 보조 입구: 탭 우클릭 "이 탭의 턴 기록…", ACTIVE SESSIONS 행 우클릭, 명령 팔레트 `Turns: <workspace>`,
  `-cli turns open <workspace> [--tab <uid>] [--tree <path>]`. 모두 같은 창을 열고 필터만 다르다.
- 이미 열려 있으면 새로 만들지 않고 그 창을 앞으로 가져와 필터만 바꾼다.

**창 구성** — 새 창이라 도크보다 넓다. 3단(필터 / 턴 목록 / diff).

```
┌ ⏱ 턴 기록 — AgentZeroLite ─────────────────────────────────────────── 📌 ─ □ ✕ ┐
│ 탭:  [전체 ▾]   트리: [전체 ▾]   기간: [오늘 ▾]          ↶ 턴 되돌리기   ⟳        │
├──────────────┬────────────────────────────┬─────────────────────────────────────┤
│ 탭            │ 14:12  claude-1   진행 중   │ ⚠ 14:02–14:05 codex-2도 같은 폴더에서 │
│ ● claude-1  3 │   ⎇ main · 3 files +41 −8  │   작업 중 — 변경이 섞였을 수 있음       │
│ ● codex-2   2 │ 14:02  claude-1   2m10s ⚠  │ ─ src/Foo.cs    +12 −3 [↶ 이 턴 전으로]│
│ ○ hermes    0 │   ⎇ main · 5 files +120 −30│   @@ -10,6 +10,9 @@                  │
│               │ 13:58  codex-2    4m02s    │ 💬 10   public void Run() {          │
│ 트리          │   ⎇ AD · 1 file +6 −0      │ 💬 11 + if (x is null) return;       │
│ ⎇ main     5 │ 13:40  claude-1   48s      │ ─ tests/FooTests.cs (new) +29 [↶ 삭제]│
│ ⎇ AD       1 │   …                        │                                     │
│               │                            │       ➤ Send 2 to claude-1  ⇢ 탭으로 │
├──────────────┴────────────────────────────┴─────────────────────────────────────┤
│ 7 turns · 스냅샷 38 MB (섀도 저장소) · 탭당 최근 50개 보존                          │
└──────────────────────────────────────────────────────────────────────────────────┘
```

- **왼쪽 필터 패널**: 워크스페이스의 탭(상태 점 + 턴 수)과 트리(main + worktree, `WorktreeTag` 약어)를 나열.
  클릭하면 가운데 목록이 그 탭/트리로 좁혀진다. 상단 드롭다운과 같은 상태다.
- **가운데 턴 목록**: 시간 역순. 행 = 시각 · 탭 · 걸린 시간 또는 `진행 중` · **어느 트리에서 일했는지(⎇)** · 파일 수 ·
  `+n −m` · 겹침 ⚠. 진행 중인 턴은 시작 스냅샷 ↔ 지금으로 실시간 갱신.
- **오른쪽 diff**: 기존 ± DIFF의 행 view-model과 뷰(`DiffReviewView` 행 템플릿)를 재사용 — 파일 헤더 / 헌크 / 줄 / 💬 노트.
  겹침이면 위에 배너.
- **되돌리기**: 파일별 `↶ 이 턴 전으로`(턴이 만든 파일은 `↶ 삭제`), 툴바 `↶ 턴 되돌리기`. 턴 이후 그 파일이 또
  바뀌었으면 확인 대화상자(차이 표시). 되돌린 결과도 기록에 남는다("14:20 되돌림: src/Foo.cs").
- **노트 보내기**: 대상은 **그 턴을 만든 탭** — `➤ Send 2 to claude-1`. 그 탭이 화면에 없어도 보낸다(`TerminalSubmit`).
  `⇢ 탭으로`는 메인 창에서 그 탭을 포커스한다.
- **아래 상태줄**: 턴 수, 섀도 저장소 크기·위치(클릭 시 폴더 열기), 보존 규칙. git이 없으면 여기에 이유를 표시.
- **창 관례**: 워크스페이스당 한 창, 크기·위치 기억, 📌 항상 위(플러그인 창과 같은 방식), 메인 창을 닫으면 함께 닫힘.
  숨은 가상 데스크톱 테스트 규칙(`DesktopPin`: 숨은 데스크톱에서는 `ShowActivated` 끔, 대화상자는
  `DesktopPin.ShowDialogAsync`)을 따른다. 창은 떠 있는 동안만 갱신하고, 스냅샷 기록 자체는 창과 무관하게 항상 돈다.

**Code view와의 관계**
- Code view(CODE / GIT LOG / DIFF)는 **그대로**다. DIFF의 `AI changes`(봇 쓰기)도 그대로 둔다.
- 서로 가는 길만 둔다: 턴 기록 창의 파일 헤더에 `📄 코드에서 열기`(Code view에서 그 파일 열기), Code view에는 연결을
  두지 않는다(계층을 섞지 않음).
- 앞서 제안한 `AI changes` → `Bot writes` 이름 변경은 같은 화면에 세 source가 나란히 놓이는 것을 전제로 한 것이라
  **필요 없어져 철회**.

**검토한 다른 배치** (기록)

| 안 | 판정 |
|---|---|
| Code view DIFF의 세 번째 source (`⏱ Turns`) | 철회 — 폴더 계층 화면에 작업 계층 데이터가 섞임. worktree로 옮겨 간 탭의 턴이 "지금 보는 트리"에 따라 보였다 안 보였다 함 |
| 하단 도크의 새 탭 `⏱ TURNS` | 기각 — 도크 높이(280 px)에서 3단 구성이 안 되고, 탭 줄이 길어짐 |
| 활동 바(왼쪽 아이콘 줄)의 새 페이지 | 기각 — 워크스페이스와 무관한 전역 페이지가 되어, "어느 워크스페이스의 턴인가"를 다시 골라야 함 |
| **워크스페이스 우클릭 → 새 창** | **채택** — 소유자(워크스페이스)에서 열리고, 넓은 창에서 3단 구성, 메인 창의 터미널을 가리지 않음 |

#### 구현 (2026-12-15, worktree `ade-feature-research`)

| 층 | 파일 | 하는 일 |
|---|---|---|
| ZeroCommon | `Workspace/Turns/ShadowGit.cs` | 섀도 저장소 전용 git 실행: `--git-dir=<섀도> --work-tree=<폴더>`, 프롬프트 끔, 시간 제한, LFS 필터·fsmonitor·CRLF 변환 끔, `GIT_DIR` 등 환경 변수 제거, 커밋 신원은 `AgentZero` |
| ZeroCommon | `Workspace/Turns/TurnSnapshotStore.cs` | 스냅샷(`ls-files --cached --others --exclude-standard` → 크기 필터 → `add -A --pathspec-from-file` → `write-tree` → `commit-tree`), 고정(`update-ref refs/agentzero/turns/<id>/start`·`end`), diff(`diff-tree -p` → `GitDiffReader`), 복원(`checkout <c> -- <path>` / 없던 파일은 삭제), "턴 이후 바뀜" 검사(`hash-object` vs 끝 스냅샷 blob) |
| ZeroCommon | `Workspace/Turns/TurnRecorder.cs` | 감지 패스 → 턴 경계(Working/Blocked 진입 = 시작, 이탈·탭 사라짐 = 끝, 트리 이동 = 끊고 새로), 파일 변경 없는 턴은 버림, 탭당 50개 보존(넘치면 ref 해제), 겹침 계산, 되돌리기(충돌이 하나라도 있으면 아무것도 안 씀), `checkpoints/journal/<key>.json` |
| Avalonia | `ViewModels/MainWindowViewModel.Turns.cs` | 1.5 s 감지 패스마다 `Observe`, 창 요청 이벤트, `ITurnHost`(탭 제목·노트 보내기·탭으로 이동·코드에서 열기), `-cli turns` 응답 |
| Avalonia | `ViewModels/TurnHistoryViewModel.cs`, `Views/TurnHistoryWindow.axaml(.cs)` | 3단 창: 필터(탭/트리) · 턴 목록(진행 중은 2 s마다 시간, 6 s마다 diff 갱신) · diff(`DiffReviewViewModel.FillRows` 공유, 💬 노트 → 턴을 만든 탭) |
| Avalonia | `MainWindow.axaml`, `TerminalsView.axaml.cs`, `MainWindow.axaml.cs` | 워크스페이스 행 `⏱ Turn history…`, worktree 행 `⏱ Turn history of this worktree…`, 탭 메뉴 `⏱ Turn history of this tab…`; 창은 워크스페이스당 하나(다시 열면 앞으로 + 필터) |
| CLI | `Cli/CliMain.cs`, `Cli/CliCommandRouter.cs` | `turns list [ws]` · `show <id>` · `open [ws] [--tab] [--tree]` · `revert <id> [path…] [--force]` |

**제안과 달라진 점**
- **턴은 Working에서만 시작한다.** Blocked(승인 대기)는 진행 중인 턴을 이어 갈 뿐이다 — E2E에서 Claude가 신뢰 질문에서
  종료된 뒤에도 화면에 남은 "enter to confirm"이 Blocked로 감지되어 빈 턴이 "running"으로 남았다(측정).
- 메뉴·창 문구는 영어 — 앱 UI 언어를 따랐다(위 목업의 한국어는 설명용).
- 되돌리기 확인은 대화상자가 아니라 **창 위쪽 확인 줄**(`Revert anyway` / `Cancel`). 모달은 숨은 데스크톱에서
  `DesktopPin.ShowDialogAsync` 경로를 타야 하고, 이 확인은 창 안에서 끝나는 일이라 줄 하나로 충분했다.
- 필터는 왼쪽 패널만(상단 드롭다운·기간 필터 없음). **파일을 바꾸지 않은 턴은 기록하지 않는다** — 대부분의 턴은
  답변이고, 그것까지 쌓으면 쓴 턴이 묻힌다. 진행 중인 턴은 변경이 없어도 목록에 보인다.
- 아직 없음: ACTIVE SESSIONS 행 우클릭, 명령 팔레트 `Turns:`, 상태줄 클릭으로 폴더 열기, 되돌린 기록의 시각 표시(개수만).

**한계(문서화)**: 시작 스냅샷은 상태가 **감지된 시점**에 찍힌다(최대 한 패스 1.5 s 늦음 — 그 사이의 쓰기는 이전
상태로 들어감). 턴의 경계는 감지 품질만큼 정확하다(Claude는 상태 파일, Codex는 rollout, Hermes는 state.db, 나머지는
화면). 같은 트리에서 동시에 일한 탭의 변경은 섞이며, 숨기지 않고 ⚠로 표시한다. 10 MB 넘는 파일과 2만 개 넘는
후보 폴더는 담지 않는다(이유를 상태줄에 표시). git 바이너리가 없으면 기능이 꺼진다.

**검증**: `ZeroCommon.Tests` `Category=TurnCheckpoints` 12개(Blocked는 턴을 시작하지 않음, 일반 폴더 diff, 같은 트리 재스냅샷, 정확한 바이트 복원(CRLF),
충돌 거절, 의존성 폴더·대용량 제외, **사람의 저장소 불변**(status·HEAD·refs·실제 파일), 답변 턴 버림 + 재시작 후 저널,
진행 중 diff, 겹침, 되돌리기 확인, 트리 이동) · `AgentZeroAvalonia.Tests` `TurnHistoryViewModelTests` 4개 ·
GUI E2E `Docs/scripts/turns-gui-e2e.ps1` 16/16(2026-12-15, 보조 모니터, 실제 Claude 턴: 기록 → show → 창 → 충돌 거절 → `--force` 되돌리기 → 사람 repo 불변).

**ADE-5 · 오케스트레이션 Avalonia 이식** (G5, ADE-1에 의존)
- ZeroCommon 코어 재사용 + `-cli orchestrate` 이식 + **worker-start = 새 하위 worktree + 에이전트 탭**.
- 워커 보고는 터미널에 타이핑하지 않고 `check`로 읽는다(orca 원칙). 기존 PeerSignalInbox와의 관계 정리 필요.

**ADE-6 · 스케줄 자동화 이식 + 리뷰 큐** (G6)
- `AutomationSchedule` 재사용. 실행은 새 worktree(ADE-1)에서 하고, 결과는 ADE-3 인박스에 "검토 대기"로 올린다.

### Tier 3 — 나중에, 또는 선행 조건 대기

- **ADE-7 hibernation** — 유휴 N분 지난 재개 가능 에이전트 종료 → 탭 포커스 시 `--resume <id>`.
- **ADE-8 이슈 → worktree** — `gh issue list` → 이슈 본문을 첫 프롬프트로 ADE-1 호출.
- **ADE-9 포트 감지 + 프리뷰** — Browser 페이지 이식(⏳) 이후.
- **ADE-10 2차 리뷰** — 다른 모델(External LLM)이 diff를 검토하고 확신도를 붙임.
- **보류**: ACP 호스팅, 클라우드 핸드오프, 줄 단위 AI 작성자 표시, PR 스택 — 비용 대비 Lite 범위 밖.

## 5. 의존 관계

```mermaid
flowchart LR
  A1[ADE-1 worktree 작업] --> A2[ADE-2 PR·CI]
  A1 --> A5[ADE-5 오케스트레이션]
  A1 --> A6[ADE-6 자동화]
  A3[ADE-3 인박스] --> A6
  A1 --> A8[ADE-8 이슈→worktree]
  A2 --> A8
  A4[ADE-4 체크포인트] -.독립.-> A3
```

~~권장 착수 순서: ADE-1 → ADE-3 → ADE-2 → ADE-4~~ (2026-12-14 초안)

**2026-12-15 operator 결정**: worktree 분리는 개발자의 선택이다 — 역량과 상황에 따라 worktree를 쓰든 한 폴더에서
충돌 없이 일하든 자율에 맡기고, 앱이 강제하지 않는다. **ADE-1 도입 보류.** 이에 따라 worktree를 전제하지 않는
후보를 앞으로 당긴다.

개정 순서: **ADE-4(턴 체크포인트 + 턴 diff) → ADE-3(인박스, 턴 +/− 표시 포함) → ADE-2(현재 브랜치 기준 PR·CI)**.
ADE-5(워커마다 worktree)와 ADE-8(이슈→worktree)은 ADE-1에 묶여 함께 보류. ADE-6(자동화)은 기존 워크스페이스에서
실행하는 형태로만 후보에 남긴다.

## 6. 출처 (조사 에이전트 보고 기준, 2026-12-14)

- orca: https://github.com/stablyai/orca/releases · https://www.orca.dev/docs/model/orca-yaml ·
  https://www.orca.dev/docs/cli/orchestration · https://www.orca.dev/docs/agents/hibernation · https://www.orca.dev/docs/review/attribution
- Conductor: https://www.conductor.build/docs/reference/scripts · https://www.conductor.build/docs/reference/checks ·
  https://blog.conductor.build/checkpointing · https://www.conductor.build/changelog
- Paradev(Superset): https://github.com/superset-sh/superset · Emdash: https://github.com/generalaction/emdash ·
  Jean: https://github.com/coollabsio/jean · Parallel Code: https://github.com/johannesjo/parallel-code ·
  Nimbalyst: https://nimbalyst.com · Uzi: https://github.com/devflowinc/uzi · cmux: https://github.com/manaflow-ai/cmux
- Claude Code: https://code.claude.com/docs/en/desktop · https://code.claude.com/docs/en/checkpointing · https://code.claude.com/docs/en/hooks
- Codex: https://openai.com/index/introducing-the-codex-app/ · https://developers.openai.com/codex/app/worktrees
- VS Code: https://code.visualstudio.com/docs/agents/run/agents-window.md · GitHub: https://docs.github.com/en/copilot/concepts/agents/cloud-agent/agent-management
- Cursor / Grok Build: https://cursor.com/changelog/3-0 · https://docs.grok.com/build/agents-window/bugbot
- Antigravity: https://antigravity.google/docs/overview · Warp: https://docs.warp.dev/agents/using-agents/managing-agents ·
  Zed ACP: https://zed.dev/acp · Amp: https://ampcode.com/chronicle · Kiro: https://kiro.dev/blog/introducing-kiro-autonomous-agent/

미검증으로 표시된 항목(보고서 기준): Conductor Spotlight·routines 세부, Paradev 포트 변수, orca 기능별 도입 시점,
Cursor 개명·인수 보도(정식 사이트 리디렉트로만 확인). 착수 전 해당 기능을 참조할 때는 원문을 다시 연다.
