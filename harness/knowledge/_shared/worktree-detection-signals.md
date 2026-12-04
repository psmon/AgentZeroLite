# 터미널의 워크트리 판정 — 어떤 신호를 믿을 수 있나

Avalonia 호스트는 탭의 에이전트가 **어느 워크트리에서 일하는지**를 에이전트가 보고하는 폴더로 정한다
(`ZeroCommon/Workspace/WorktreeAffiliation`, `MainWindowViewModel.TreeAffiliation.cs`). 이 문서는 그
"보고하는 폴더"를 어디서 읽을 수 있고, 어느 값이 언제 틀리는지를 실측으로 적는다.

> **상태: 적용됨 (2026-12-04), 관찰 계속.** §4의 방향을 Avalonia 호스트에 넣었다(§4-b). §5의 남은 재현은
> 규칙을 바꿀 근거가 생기면 다시 연다. 새 관찰은 §6에 날짜와 함께 덧붙인다.
> (개시 2026-12-03 — 그때의 문구 "§5의 재현이 끝나기 전에는 호스트 코드를 고치지 않는다"는 운영자 지시로 해제됐다.)

---

## 1. 지금 호스트가 쓰는 신호

| 에이전트 | 신호 | 읽는 곳 | 판정 |
|---|---|---|---|
| Claude Code | 대화 기록 최상위 `cwd`의 최신값 → `AgentSessionRef.WorkFolder` | `ClaudeTranscriptFolder` (`ClaudeLiveStatusSource`가 호출) | `WorktreeAffiliation.ClaudeAwayTree` |
| Codex | 스레드 롤아웃의 `session_meta.cwd` / 최신 `turn_context` cwd → `AgentSessionRef.Cwd` | `CodexLiveStatusSource` | `WorktreeAffiliation.AwayTree` (변경 없음) |

2026-12-03까지는 Claude도 상태 파일의 `cwd`(`state.Session?.Cwd`)를 `AwayTree`에 넘겼다 — §2의 빈틈이 그 결과다.
상태 파일의 `cwd`는 지금도 `AgentSessionRef.Cwd`에 남는다: 대화 기록 폴더(`projects/<slug>`)와 서브에이전트·
하네스 전문가 리더가 그 값으로 파일을 찾는다. 판정에만 쓰지 않는다.

## 2. 실측 — Claude가 워크트리에 들어가는 두 방식 (2026-12-03, music-harness)

같은 워크스페이스, 같은 날 밤, 둘 다 main에서 시작해 세션 도중에 들어갔다.

| | 이름으로 생성 | 기존 워크트리에 경로로 진입 |
|---|---|---|
| 도구 호출 | `EnterWorktree {"name":"anime-2d-lab"}` | Bash `git worktree add -b worktree-moa-ep7 .claude/worktrees/moa-ep7 main` → `EnterWorktree {"path":"…\moa-ep7"}` |
| 상태 파일 `cwd` | 워크트리 | **main 그대로** (진입 5분 뒤에도) |
| 대화 기록 위치 | `projects/<워크트리 slug>/` 로 이동 | `projects/<main slug>/` 그대로 |
| 대화 기록 레코드의 최상위 `cwd` | 워크트리 | 워크트리 (진입 직후부터) |
| `git worktree list` | `locked` | 잠금 없음 |
| 호스트 인식 | 됨 | **안 됨** |

- 경로 진입 세션의 Claude 버전은 2.1.335(상태 파일 `version`). 이름 생성 세션의 버전은 확인하지 않았다.
- 경로 진입은 사용자가 고른 것이 아니다. "워크트리로 분리해"라는 요청에 Claude가 스스로
  `git worktree add`를 먼저 실행했다(시작 지점 지정과 미커밋 파일 복사가 필요했던 작업).
- 탭은 `powershell.exe -NoExit -Command <claude>` 아래에서 뜬다. 셸의 폴더는 끝까지 탭의 시작 폴더라
  신호가 되지 못한다. 두 방식 모두 같다.

부수 현상: 스캔은 새 워크트리를 정상적으로 올렸지만 그 행의 터미널이 0개라, 행을 클릭하면 대체
동작(워크스페이스로 열기)이 실행되어 빈 워크스페이스가 하나 더 생겼다.

### 2-b. 세 번째 방식 — EnterWorktree 없이 Bash만 (2026-12-03, zero-test "제로T", Claude 2.1.335)

"워크트리로 분리해" 요청에 Claude가 **EnterWorktree를 한 번도 부르지 않았다.**

1. 22:28:05 `git worktree add -b harness-knowledge ../zero-test-harness-knowledge master` — 저장소 **밖**에 생성.
2. 22:32:50 `git worktree move … .claude/worktrees/harness-knowledge` + 브랜치를 `worktree-harness-knowledge`로 개명.
3. 22:32:54 Bash `cd /c/code/zero-test/.claude/worktrees/harness-knowledge` 후 그 안에서 작업·커밋.

| 신호 | 값 |
|---|---|
| 상태 파일 `cwd` | `C:\code\zero-test` (main 그대로) |
| 대화 기록 위치 | `projects/C--code-zero-test/` (main 쪽) |
| 대화 기록 레코드의 최상위 `cwd` | 22:32:54부터 워크트리 — Bash의 `cd`가 유지된 결과 |
| 대화 기록의 `gitBranch` | `master` (틀림) |
| 터미널 화면의 상태줄 | `harness-knowledge git:(worktree-harness-knowledge)` — 맞음 |
| `git worktree list` | 잠금 없음 |
| 호스트 인식 | 안 됨 |

경로 진입(§2)과 같은 계열이다: 상태 파일 `cwd`는 **Claude가 직접 워크트리를 만들 때만** 따라온다.
세션의 "공식" 위치는 main이고 실제 작업은 셸의 현재 폴더로만 워크트리에 있다 — 그래서 이 경우
최상위 `cwd`는 `cd` 한 번에 돌아올 수 있는 값이다(§4의 완충이 필요한 이유).

## 3. 신호 후보 평가

| 신호 | 이름 생성 | 경로 진입 | 판단 |
|---|---|---|---|
| 상태 파일 `cwd` | 맞음 | 틀림 | 1차 신호로 유지 (빠르고 이미 읽음) |
| 대화 기록 레코드의 최상위 `cwd` | 맞음(미대조) | 맞음 | **2차 신호 후보** |
| 대화 기록의 `gitBranch` | — | `main` (틀림) | 못 씀 |
| 대화 기록의 전용 워크트리 레코드 | — | 그런 레코드 종류가 없음 | 못 씀 |
| 대화 기록이 놓인 `projects` 폴더 | 워크트리 | main | 못 씀 |
| `git worktree` 잠금 | 있음 | 없음 | 못 씀 |
| 터미널 화면의 상태줄 | — | 진입 뒤 `logs git:(worktree-moa-ep7*)` — 맞음 | 값은 맞지만 사용자 HUD 설정에 달린 표시라 호스트 신호로는 쓰지 않음 |
| Claude 프로세스의 작업 폴더(PEB) | 미측정 | 미측정 | Windows에서 읽기가 무겁다. 뒤로 미룸 |

대화 기록을 읽을 때의 함정 두 가지:

- 줄 전체를 정규식으로 훑으면 본문 속 `/c/code/…` 같은 경로 문자열이 걸린다(Claude는 내부 명령을
  Git Bash로 돌린다). **레코드의 최상위 필드만** 읽는다.
- 최상위 `cwd`는 Bash의 `cd`만으로도 바뀐다(`…\music-harness\harness` 가 실제로 42건). 하위 폴더는
  `TreeOf`가 가장 깊은 트리로 정리하지만, 워크트리에 잠깐 들렀다 나오는 경우는 완충이 필요하다.

### 3-b. "현재 폴더"가 곧 판정 수단이다 (운영자 결정 2026-12-03)

에이전트에게 현재 폴더를 **물어볼 필요는 없다** — 터미널에 글자를 보내면 그것은 Claude에게 한 턴의
프롬프트가 되고(작업 중인 세션을 방해), 아래의 PowerShell은 Claude가 끝날 때까지 입력을 받지 않는다.
대화 기록 레코드의 최상위 `cwd`가 바로 그 값이다: Claude의 Bash 도구가 서 있는 폴더, `pwd`가 찍을 값.
세 케이스 모두에서 맞았고, 상태줄이 받는 값과도 일치했다.

**공식 워크트리 규칙**: Claude 세션의 워크트리로 인정하는 것은 `<저장소>/.claude/worktrees/<이름>` 과
그 아래뿐이다. 판정은 두 조건을 모두 요구한다.

1. 현재 폴더가 워크스페이스 저장소의 `.claude/worktrees/<이름>` 또는 그 하위다.
2. 그 `<이름>` 폴더가 git 스캔(`GitWorktreeScanner`)에 등록된 워크트리다 — 폴더만 있고 워크트리가
   아닌 경우를 거른다.

따라서 §2-b의 1단계(저장소 밖 `../zero-test-harness-knowledge`)에 있던 5분은 "워크트리에서 작업 중"이
아니다. 그 위치는 Claude의 실수였고, Claude가 스스로 인정하고 표준 위치(`.claude/worktrees`)로
재조정한 것이 2단계다(운영자 확인) — 호스트가 비표준 위치까지 따라갈 이유가 없다는 근거. Codex의 `$CODEX_HOME/worktrees/<id>/<repo>` 풀은 별도 규칙(`IsTabsFolder`)으로 이미 다루며,
이 결정이 그것까지 빼는지는 운영자에게 확인할 것.

### 3-c. 거꾸로 묻기 — 워크트리가 "누가 잡고 있는지" 말해 주나 (2026-12-03)

워크스페이스의 워크트리 **목록**은 지금처럼 git 등록 파일(`.git/worktrees/<이름>/`)을 5초마다 읽는다 —
바꾸지 않는다(운영자 결정). 같은 스캔에서 소유 세션까지 읽을 수 있는지 등록 폴더를 실측했다.

| 워크트리 | 만든 방식 | 등록 폴더의 `locked` | `CLAUDE_BASE` |
|---|---|---|---|
| music-harness/anime-2d-lab | 이름 생성 | `claude session anime-2d-lab (pid 66148)` — 실행 중인 그 Claude | 있음 |
| zero-test/analysis-doc | 이름 생성(이전 세션) | `claude session analysis-doc (pid 70404)` — 세션이 끝난 뒤에도 남음 | 있음 |
| music-harness/moa-ep7 | 경로 진입 | 없음 | 없음 |
| zero-test/harness-knowledge | Bash만 | 없음 | 없음 |

- Claude가 만든 워크트리는 잠금 사유에 **소유 세션의 pid**가 있다. 탭 아래 Claude의 pid와 맞추면
  상태 파일 없이도 소유 탭을 알 수 있다 — 단 pid가 살아 있고 그 탭의 것일 때만(잠금은 세션이 끝나도 남는다).
- 그 밖의 방식에는 git 쪽에 아무 기록이 없다. 잠금은 상태 파일 `cwd`가 이미 맞는 경우만 다시 확인해 줄 뿐,
  빈틈(§2 경로 진입, §2-b)은 메우지 못한다. 그쪽은 대화 기록의 `cwd`(§3-b)가 유일한 근거다.
- `CLAUDE_BASE`의 유무는 "Claude가 만든 워크트리인가"의 표지로 쓸 수 있다.

## 4. 수정 방향 (확정 전 — 초안)

**운영자 방침 (2026-12-03): Claude 세션의 판정은 대화 기록의 현재 폴더 하나로 한다.** 워크스페이스의
워크트리 목록(git 등록 파일)은 그대로 둔다. 이름 생성 세션(Ani)의 대화 기록도 대조했다: 135행
(EnterWorktree 직후)부터 마지막 2022행까지 최상위 `cwd`가 전부 워크트리 또는 그 하위(11종) — 세
방식 모두에서 맞는다. 상태 파일은 계속 읽는다(바쁨/대기 상태와 `sessionId`의 출처). 버리는 것은 그
`cwd` 하나다 — **대체값으로도 쓰지 않는다**: 근거가 둘이면 Claude가 상태 파일을 OS·버전마다 다르게
갱신할 때 판정이 갈린다(운영자 지적: macOS 등에서 쪼개질 수 있음). 대화 기록이 아직 없는 세션(첫
프롬프트 전)은 제자리다.

OS별로 달라질 수 있는 것은 판정 규칙이 아니라 경로 표기뿐이고, 기존 코드가 이미 다룬다: 구분자는 양쪽
모두(`WorktreeAffiliation.MatchLength`), 대소문자는 Windows만 무시, 심볼릭 링크는 스캔의 `Real`
(macOS `/var` → `/private/var`), 설정 폴더는 기존 Claude 소스가 찾는 곳. macOS·Linux에서의 실측은 §5.

1. 상태 파일의 `sessionId`로 대화 기록을 찾아 최상위 `cwd`가 있는 마지막 레코드를 쓴다. 그 폴더가
   §3-b의 두 조건을 만족하면 그 워크트리, 아니면 제자리.
2. 대화 기록은 `projects/*/<sessionId>.jsonl`로 찾고 경로를 캐시한다 — 위치가 방식마다 다르다.
3. 파일 길이가 바뀐 패스에서만 끝부분을 읽는다(`CodexLiveStatusSource`의 `TurnTail`과 같은 방식).
4. 같은 값이 연속 2~3패스 유지될 때만 탭의 트리를 바꾼다.
5. 로직은 ZeroCommon(`ClaudeLiveStatusSource` 쪽)에 둔다. WPF 프로젝트는 건드리지 않는다.

### 4-b. 적용 내용 (2026-12-04)

| 초안 항목 | 구현 |
|---|---|
| 1. `sessionId`로 대화 기록을 찾아 최상위 `cwd` 사용 | `ZeroCommon/Agents/ClaudeTranscriptFolder.FolderOf` → `ClaudeLiveStatusSource.Map`이 `Session.WorkFolder`에 채움. 최상위 필드만 `Utf8JsonReader`로 읽고 중첩 객체는 `Skip()` |
| 2. `projects/*/<sessionId>.jsonl`, 경로 캐시 | 상태 파일 `cwd`의 slug를 먼저, 없으면 `projects/*` 전부. 찾은 경로는 세션별 캐시, 파일이 사라지면(이동) 다시 찾음, 못 찾으면 3초 뒤 재시도 |
| 3. 길이가 바뀐 패스에서만 끝부분 읽기 | 첫 읽기는 마지막 256 KB, 이후 추가분만. 덜 쓴 줄은 다음 패스로 넘김 |
| 4. 연속 2~3패스 유지 시에만 변경 | `TreeSettlePasses = 2` (`TerminalTabViewModel.Settle`) — 새 트리, 귀가, 트리 간 이동 모두 같은 판정이 2패스(3초) 연속이어야 적용. 한 패스짜리 방문은 무시 |
| 5. 로직은 ZeroCommon, WPF 무변경 | 규칙은 ZeroCommon `WorktreeAffiliation.ClaudeAwayTree` / `IsClaudePoolTree`, 호스트는 `MainWindowViewModel.TreeAffiliation.cs`의 선택과 완충만. `Project/AgentZeroWpf` diff 없음 |
| §3-b 공식 워크트리 규칙 | `ClaudeAwayTree`: 대상은 메인 트리, 또는 **메인 트리의 `.claude/worktrees` 바로 아래**이면서 스캔에 등록된 트리뿐. 저장소 밖 트리(`../repo-x`), 다른 하위 폴더의 `.claude/worktrees`, 등록 안 된 폴더는 제자리 |
| 대체값 금지 | Claude는 `WorkFolder`가 null이면(대화 기록 없음/첫 프롬프트 전) 제자리. 상태 파일 `cwd`로 대신하지 않음. 이미 워크트리에 있던 탭은 기존 `TreeMissLimit`(4패스)만큼 버팀 |

실데이터 대조 (이 PC, `~/.claude-sam`, 2026-12-04): 모아게임 `1e2484b2` → `…\.claude\worktrees\moa-ep7`,
제로T `b7426f02` → `…\.claude\worktrees\harness-knowledge`, Ani `7bcbb621` → `…\music-harness` (2201행
`ExitWorktree {"action":"keep"}` 이후 main — 맞는 값). 세 파일의 최상위 `cwd` 2,098건은 전부 Windows 표기였고,
`/c/…` 표기 67건은 모두 중첩 필드였다(§3의 함정 확인).

Codex는 바꾸지 않았다 — §3-b 끝의 질문("Codex 풀까지 빼는가")은 운영자 확인 대기.

테스트: `ZeroCommon.Tests/ClaudeWorkFolderTests` (최상위 필드만, 추가분 추적·덜 쓴 줄, 다른 slug의 대화 기록,
첫 읽기 꼬리만, 상태 소스 경유, `ClaudeAwayTree` 규칙), `AgentZeroAvalonia.Tests/TabTreeSettleTests` (2패스 완충).

## 5. 확정 전에 볼 것

- [ ] 테스트 저장소에서 **같은 Claude 버전**으로 두 방식을 한 번씩 재현 — 차이가 진입 방식 때문인지
      버전 때문인지 가른다.
- [ ] 경로 진입 세션을 main에서 `--resume` 했을 때 워크트리로 돌아가는지(대화 기록이 main 쪽에 있어
      재개는 main에서만 된다). 결과에 따라 재개 목록의 `⎇` 표시를 정한다.
- [ ] 경로 진입 뒤 `ExitWorktree` 또는 세션 종료 시 각 신호가 어떻게 바뀌는지. (이름 생성 쪽은 일부 확인:
      Ani가 `ExitWorktree keep` 한 뒤 대화 기록 최상위 `cwd`는 main으로 돌아왔고, 대화 기록 파일도 main slug
      폴더에 있다 — 워크트리 slug 폴더는 비었음. §6 2026-12-04.)
- [ ] Bash `cd`로 워크트리에 잠깐 들어갔다 나올 때 최상위 `cwd`가 얼마나 머무는지 — 완충 패스 수의 근거.
- [ ] macOS(가능하면 Linux)에서 대화 기록 최상위 `cwd`의 표기 — 심볼릭 링크가 풀린 경로인지, 세 방식에서
      Windows와 같은 값이 적히는지.
- [ ] Codex에 같은 종류의 빈틈이 있는지(롤아웃의 cwd가 실제 작업 폴더와 어긋나는 경우).
- [ ] Claude가 이후 버전에서 상태 파일 `cwd`를 고치는지 — 고쳐지면 2차 신호는 안전망으로만 남는다.

## 6. 관찰 기록

| 날짜 | 관찰 | 근거 |
|---|---|---|
| 2026-12-03 | 경로 진입 세션(모아게임, pid 59040)이 호스트에서 main으로 표시됨. 상태 파일 `cwd`=main, 대화 기록 `cwd`=워크트리 | `~/.claude-sam/sessions/59040.json`, 대화 기록 `1e2484b2-…`, 앱 로그에 `[Worktrees] … works in worktree` 줄 없음 |
| 2026-12-03 | 이름 생성 세션(Ani, pid 66148)은 정상 인식 | 상태 파일 `cwd`=`…\worktrees\anime-2d-lab`, `-cli worktree list`의 해당 행에 터미널 표시 |
| 2026-12-03 | Bash만으로 분리한 세션(zero-test/제로T, pid 63148)도 main으로 표시됨. EnterWorktree 호출 0회 | `~/.claude-sam/sessions/63148.json`, 대화 기록 `b7426f02-…` 182·298·304행, 앱 로그 22:28~22:33 |
| 2026-12-03 | 3건 중 2건에서 Claude가 스스로 `git worktree add`를 골랐다 — 요청 문구로 막지 않으면 흔한 경로 | 위 두 대화 기록 |
| 2026-12-04 | 이름 생성 세션(Ani)이 `ExitWorktree {"action":"keep"}`(2201행, 13:54Z) 후 main으로 돌아옴. 대화 기록은 main slug 폴더에 있고 워크트리 slug 폴더(`…--claude-worktrees-anime-2d-lab`)는 비어 있다 — 대화 기록 위치는 방식뿐 아니라 시점에 따라서도 바뀐다(`projects/*` 탐색이 필요한 근거) | `~/.claude-sam/projects/C--code-psmon-music-harness/7bcbb621-….jsonl` |
| 2026-12-04 | §4 적용. 세 세션의 실제 대화 기록에 `ClaudeTranscriptFolder`를 돌려 기대값과 일치 | §4-b |
| 2026-12-04 | GUI 실측(Avalonia Debug): Bash만으로 분리한 제로T 세션(`b7426f02`)을 main 폴더 탭에서 `--resume`하자 시작 4초 뒤 `worktree-harness-knowledge`로 인식됨(이전 빌드는 main). `-cli worktree list`에서 그 행의 터미널로 잡히고, 이름 생성 세션(analysis-doc)도 그대로 인식. 운영자 확인 "인식 잘 됨" | 앱 로그 17:53:09→17:53:13 `[Worktrees] zero-test/Claude-Sam works in worktree 'worktree-harness-knowledge'` |

## 운영 메모 — 지금 버전에서 확실히 인식시키려면

(2026-12-04 이후 빌드에는 필요 없다 — 경로 진입과 Bash `cd`도 인식한다. 단, 워크트리는
`<저장소>/.claude/worktrees/<이름>`에 있어야 한다.) 그 이전 빌드에서는 Claude에게 워크트리를 **이름으로 만들면서 들어가도록** 요청한다("`git worktree add`는 쓰지 말고
EnterWorktree에 이름으로 넘겨 생성해"). 이미 있는 워크트리는 앱의 워크트리 행에서 워크스페이스로 열고
그 탭에서 에이전트를 새로 시작한다.
