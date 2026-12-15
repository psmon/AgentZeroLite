# 턴 기록(Turn checkpoints, ADE-4) — 계약과 실측

에이전트 탭의 **턴 하나**(일을 시작해서 끝낼 때까지)가 폴더에 무엇을 바꿨는지 스냅샷으로 남기고, 보고, 되돌리는
기능. Avalonia 호스트 전용, 2026-12-15 main 머지(`26e0f34`). 조사·제안·대안은 `Docs/agent-ade/README.md`(ADE-4 절),
구현 기록은 `harness/logs/orca-adoption/2026-12-15-13-30-ade4-turn-checkpoints-impl.md`.

> 이 문서는 "다음에 이 코드를 고치는 사람이 다시 알아내지 않아도 되는 것"만 적는다. 왜 그 규칙인지, 무엇을 재서 알았는지.

---

## 1. 지도

| 층 | 파일 | 책임 |
|---|---|---|
| ZeroCommon | `Workspace/Turns/ShadowGit.cs` | 섀도 저장소 전용 git 실행(환경·옵션 고정, 시간 제한, `AvailableAsync` 캐시) |
| ZeroCommon | `Workspace/Turns/TurnSnapshotStore.cs` | 스냅샷 · ref 고정/해제 · diff · 변경 목록 · 복원 · "턴 이후 바뀜" 검사 |
| ZeroCommon | `Workspace/Turns/TurnRecorder.cs` | 감지 패스 → 턴 경계, 보존(탭당 50), 겹침, 되돌리기, 저널 |
| Avalonia | `ViewModels/MainWindowViewModel.Turns.cs` | 1.5 s 감지 패스마다 `ObserveTurns()`, 창 요청, `ITurnHost`, `-cli turns` |
| Avalonia | `ViewModels/TurnHistoryViewModel.cs`, `Views/TurnHistoryWindow.axaml(.cs)` | 3단 창(필터 · 턴 목록 · diff) |
| 진입 | `MainWindow.axaml`(워크스페이스·worktree 우클릭), `TerminalsView.axaml.cs`(탭 메뉴) | `⏱ Turn history…` |
| CLI | `turns list [ws] · show <id> · open [ws] [--tab] [--tree] · revert <id> [path…] [--force]` | |

## 2. 섀도 저장소 — 사람의 저장소는 절대 건드리지 않는다

- 위치: `<DataRoot>/checkpoints/<sha1(폴더 경로)[..16]>.git`, `git init --bare`. 프로필을 따라가므로 Debug·`--instance`는 각자 따로.
- 실행은 언제나 `--git-dir=<섀도> --work-tree=<폴더>`(dotfiles 방식). 폴더에 `.git`이 있든 없든 같다 → **git 저장소가 아닌 폴더도 된다.** git 바이너리가 없으면 기능만 꺼진다(`DisabledReason`).
- 고정 옵션(`ShadowGit`): `core.quotepath=off`, `core.autocrlf=false`, `core.safecrlf=false`, `core.fsmonitor=false`, `core.longpaths=true`, LFS 필터 끔, `gc.auto=0`. 환경: `GIT_LITERAL_PATHSPECS=1`, `GIT_DIR`·`GIT_WORK_TREE`·`GIT_INDEX_FILE` 등 제거(Claude가 띄운 셸에서 상속되면 사람의 저장소를 가리킨다), 커밋 신원 `AgentZero`.
- `info/attributes` = `* -text -filter -ident` — 복원이 **스냅샷한 바이트 그대로** 쓰게 한다(CRLF 파일 테스트가 이것을 지킨다).
- `info/exclude`: 기본 제외(의존성·빌드 폴더) + git 저장소가 아닌 폴더용 추가 목록. git 저장소면 그 `.gitignore`도 `--exclude-standard`로 따른다.
- 섀도의 기본 인덱스는 **stat 캐시**로 쓴다 — 두 번째 스냅샷부터 바뀐 파일만 해시한다.
- 폴더별 `SemaphoreSlim`으로 직렬화(같은 폴더의 두 탭이 동시에 스냅샷해도 인덱스가 깨지지 않게).

## 3. 스냅샷 · 고정 · 복원

1. `ls-files -z --cached --others --exclude-standard` — 끝이 `/`인 항목(중첩 저장소)은 건너뛴다.
2. 후보가 **2만 개 넘으면 거절**(이유를 상태줄에), **10 MB 넘는 파일은 제외**(건너뛴 수를 기록).
3. `add -A --ignore-errors --pathspec-from-file=- --pathspec-file-nul` → `write-tree` → `commit-tree`.
4. 시작·끝 커밋을 `refs/agentzero/turns/<id>/start|end`로 고정. 보존에서 밀려난 턴은 ref를 풀고 `gc --auto`.
- diff = `diff-tree -r -p <start> <end>` → 기존 `GitDiffReader` 모델(± DIFF 탭과 같은 행 그리기, `DiffReviewViewModel.FillRows` 공유).
- 복원 = `checkout <start> -- <path>`, 시작 스냅샷에 없던 파일이면 삭제.
- **"턴 이후 바뀜" 검사**: 디스크의 `hash-object` vs `rev-parse <end>:<path>`. 하나라도 다르면 **아무것도 쓰지 않고** `conflicts`로 돌려준다 — 창은 위쪽 확인 줄(`Revert anyway`/`Cancel`), CLI는 `--force`.

## 4. 턴 경계 — 감지 패스가 정한다

`AgentActivityTracker`(1.5 s)의 상태를 탭마다 `TurnObservation`으로 넘긴다. 폴더는 `tab.Tree?.Path ?? 워크스페이스 폴더`(에이전트가 실제로 일하는 worktree).

| 상황 | 규칙 |
|---|---|
| Working 진입 | 턴 시작(시작 스냅샷) |
| Blocked(승인 대기) | **진행 중인 턴을 이어 갈 뿐, 턴을 시작하지 않는다** |
| Working/Blocked 이탈, 탭 사라짐 | 턴 끝(끝 스냅샷) |
| 턴 도중 다른 트리로 이동 | 지금 턴을 끝내고 새 트리에서 새 턴 |
| 바뀐 파일 없음 | 버린다(대부분의 턴은 답변 — 쌓으면 쓴 턴이 묻힌다). 진행 중인 턴은 변경이 없어도 목록에 보인다 |
| 같은 폴더·겹치는 시간의 다른 탭 | 변경이 섞인다 — 숨기지 않고 ⚠로 표시(`Overlapping`) |

- 진행 중인 턴의 diff는 **고정하지 않는 새 스냅샷**과 비교한다(창은 6 s마다 갱신).
- 저널: `checkpoints/journal/<key>.json` — 재시작 후에도 목록이 남는다. 실패는 10분 기억(`FailureFor`)해 같은 폴더를 매 패스 두드리지 않는다.
- 첫 `Observe`는 git 존재만 확인하고 끝난다(시작 지연 없음).

## 5. 실측으로 정해진 것

- **Blocked는 턴을 시작하지 않는다** (2026-12-15 E2E). Claude가 폴더 신뢰 질문에서 종료된 뒤에도 화면에 남은
  "enter to confirm"이 Blocked로 감지되어, 빈 턴이 영원히 "running"으로 남았다. 단위 테스트
  `Blocked_continues_a_turn_but_never_starts_one`이 지킨다.
- **시작 스냅샷은 상태가 감지된 시점**이다 — 최대 한 패스(1.5 s) 늦다. 그 사이의 쓰기는 "턴 이전"으로 들어간다.
  실측 E2E에서 Claude는 시작 3 s 뒤에 썼고 정상 기록됐다(start 14:27:06 → kept 14:27:09). 아주 빠른 첫 쓰기는 놓칠 수 있다(한계로 문서화).
- 경계의 정확도 = 감지의 정확도: Claude는 상태 파일, Codex는 rollout, Hermes는 state.db, 나머지는 화면.
  **E2E는 Claude로만 했다** — Codex·Hermes 턴은 미검증.

## 6. 검증 방법

- 단위: `dotnet test Project/ZeroCommon.Tests --filter "Category=TurnCheckpoints"` (12개 — 사람의 저장소 불변, 바이트 복원, 충돌 거절, 제외·대용량, 답변 턴 버림+저널, 진행 중 diff, 겹침, 트리 이동, Blocked 규칙).
- VM: `AgentZeroAvalonia.Tests` `TurnHistoryViewModelTests` (4개 — 필터, 충돌 → `RevertAnyway`, 노트는 턴을 만든 탭으로, 빈 상태 문구).
- GUI E2E: `pwsh Docs/scripts/turns-gui-e2e.ps1 [-Hold 8]` — 빈 프로필 `--instance turns`, 보조 모니터, **실제 Claude 턴 한 번**(비용 발생),
  기록 → show → 창(UIA·캡처) → 손 편집 → 충돌 거절 → `--force` → 사람 repo(HEAD·refs·stash·index) 비교. `-Hold`는 사람이 지켜볼 때 장면마다 멈춘다.
  실제 Claude E2E의 함정(신뢰 질문 기본값 `No, exit`, `--last N`은 문자 수, `Git` 헬퍼 이름)은 `test-runner/gui-e2e-display.md`.
  2026-12-15 두 번 16/16 — 두 번째 실행은 Claude가 승인을 묻지 않아 "Blocked 중 턴 유지"는 그 실행에서 재현되지 않았다.

## 7. 아직 없는 것

ACTIVE SESSIONS 행 우클릭 · 명령 팔레트 `Turns:` · 상태줄 클릭으로 스냅샷 폴더 열기 · 기간 필터 · 되돌린 기록의 시각 표시(지금은 `↶n` 개수) ·
처음 여는 창의 크기(보조 모니터를 거의 채운다 — 기억된 크기가 없을 때 더 작게) · Codex/Hermes/worktree 이동 E2E · WPF(요청 없음).
