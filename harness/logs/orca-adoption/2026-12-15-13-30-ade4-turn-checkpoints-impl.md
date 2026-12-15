---
date: 2026-12-15T13:30:00+09:00
agent: engine:orca-adoption
type: improvement
mode: execution
trigger: "ADE 기능 영입"
---

# ADE-4 턴 체크포인트 + 턴 기록 창 구현 (Avalonia)

## 실행 요약

operator "구현시작해죠" — `Docs/agent-ade/README.md` ADE-4 UX(워크스페이스 우클릭 → 턴 기록 창)로 worktree
`ade-feature-research`에서 구현. 순서: ① ZeroCommon 섀도 저장소 + 헤드리스 테스트 → ② 감지 패스에서 턴 경계 →
③ 창 + 사이드바/탭 메뉴 → ④ `-cli turns` → GUI E2E(보조 모니터, operator 지침).

## 결과

- ZeroCommon `Workspace/Turns/`: `ShadowGit`(섀도 git 실행, LFS 필터·fsmonitor·CRLF 변환·`GIT_DIR` 차단),
  `TurnSnapshotStore`(스냅샷/고정/diff/복원/"턴 이후 바뀜" 검사, 10 MB·2만 파일 한도, 기본 제외 목록),
  `TurnRecorder`(Working = 시작, Blocked = 진행 중일 때만 유지, 트리 이동 = 끊고 새로, 변경 없는 턴 버림, 탭당 50개,
  겹침, 충돌 시 아무것도 안 쓰는 되돌리기, 저널).
- Avalonia: `MainWindowViewModel.Turns.cs`(감지 패스마다 Observe, `ITurnHost`, `-cli turns`), `TurnHistoryViewModel` +
  `TurnHistoryWindow`(필터 / 턴 목록 / diff 3단, 노트 → 턴을 만든 탭, 확인 줄), 메뉴 3곳(워크스페이스·worktree·탭),
  `DiffReviewViewModel.FillRows` 공유. WPF 변경 없음.
- CLI: `turns list|show|open|revert`, `agentzero-cli` 스킬 명령표 갱신.
- E2E 스크립트 `Docs/scripts/turns-gui-e2e.ps1`.

### 측정으로 고친 것 (E2E 5회)

1. 스크립트의 헬퍼 함수 `Git`이 `git.exe`를 가렸다(PowerShell 이름은 대소문자 무시) → 무한 재귀로 4분 정지, git init 실패.
   `Invoke-RepoGit`로 개명. (같은 함정이 `cli` = `Clear-Item` 별칭으로 이미 지식에 있음)
2. **제품 수정**: Claude가 신뢰 질문에서 종료된 뒤에도 화면에 남은 "enter to confirm"이 Blocked로 감지되어 턴이
   "running"으로 남았다 → **Blocked는 진행 중인 턴을 이어 갈 뿐 시작하지 않는다**(`TurnObservation.Blocked`, 테스트 추가).
3. `terminal-read --last N`은 줄이 아니라 **문자** 수 → 화면 전체를 읽도록.
4. Claude Code 2.1의 폴더 신뢰 질문은 새 폴더에서 기본값이 `> No, exit` — Enter만 보내면 Claude가 종료된다.
   아래 화살표 → 화면에서 `> Yes, I trust` 확인 → Enter.

### 검증

- `ZeroCommon.Tests` `Category=TurnCheckpoints` 12/12.
- `AgentZeroAvalonia.Tests` `TurnHistoryViewModelTests` 4/4 (선택 초기화 버그 1건 발견·수정).
- GUI E2E 16/16 (Debug `--instance turns`, 빈 프로필, 보조 모니터 최대화, agent-desk-test 패널): 실제 Claude 턴이
  hello.txt 생성 → 턴 기록(`paths:["hello.txt"]`) → `turns show` → 창 열림·캡처·워크스페이스당 하나 → 나중 편집 후
  `revert` 거절(conflicts, 아무것도 안 씀) → `--force`로 삭제 → 사람 repo의 HEAD·refs·stash·index 불변, status 깨끗.
- 전체 헤드리스 회귀: AgentZeroAvalonia.Tests 204/204, ZeroCommon.Tests 1739 통과 · 39 건너뜀(모델·라이브 전용) · 실패 0.

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 코드 안전성 | Pass | 사람의 저장소 불변을 테스트·E2E 양쪽에서 확인. 경로 `..`/절대경로 거부, 리터럴 pathspec, 필터/훅 차단, 충돌 시 무기록 되돌리기 |
| 아키텍처 정합성 | Pass | 로직은 ZeroCommon(헤드리스), Avalonia는 배선·뷰만, WPF 미변경(`git diff --stat main -- Project/AgentZeroWpf` 비어 있음) |
| 테스트 가능성 | A | 실제 git으로 도는 단위 테스트 12 + VM 4 + 실제 에이전트 E2E 16, git 없으면 Skip |
| 이식 충실도 | Pass | orca/Cursor의 private-ref 체크포인트 개념을 섀도 저장소로 옮김(사람 repo의 ref 공간도 쓰지 않음) |
| 스코프 규율 | Pass | ACTIVE SESSIONS 우클릭·팔레트·기간 필터는 미구현으로 문서에 명시, 범위 밖 기능 추가 없음 |

## 다음 단계 제안

- operator 확인 후 커밋(브랜치 `worktree-ade-feature-research`) — 미승인 상태로 커밋하지 않았다.
- 남은 입구: ACTIVE SESSIONS 행 우클릭, 명령 팔레트 `Turns:`; 상태줄 클릭 → 저장소 폴더 열기.
- Codex/Hermes 턴 E2E(이번엔 Claude만), worktree로 옮겨 간 탭의 트리 이동 E2E.
- 사람 UX 검증: 메뉴 → 창 → 노트 보내기 → 파일별 되돌리기를 운영자가 직접.
