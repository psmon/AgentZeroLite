---
date: 2026-12-04T10:30:00+09:00
agent: meta:worktree-detection
type: improvement
mode: execution
trigger: "해당 내용읽어봐 워크트리 인식개선을 위한 지침으로 이제 수행해야함"
---

# 워크트리 인식 개선 — Claude 판정을 대화 기록의 현재 폴더로

## 실행 요약

지침 `harness/knowledge/_shared/worktree-detection-signals.md`(2026-12-03, 관찰 중)의 §4 초안을 Avalonia 호스트에
적용했다. 운영자가 "이제 수행"을 지시하면서 문서의 "§5 재현 전 코드 수정 금지" 문구가 해제됐다.

문제: Claude가 워크트리에 **경로로 진입**하거나 **Bash `cd`만으로** 옮겨 가면, 상태 파일(`sessions/<pid>.json`)의
`cwd`가 main에 머문다. 그래서 탭이 "제자리"로 표시됐다(3건 중 2건, 2026-12-03 실측).

## 결과

- **ZeroCommon `Agents/ClaudeTranscriptFolder`** (신규): `sessionId`로 대화 기록을 찾는다. 상태 cwd의 slug를 먼저
  보고, 없으면 `projects/*`를 뒤진다. 찾은 파일은 증분으로 읽는다(첫 읽기는 마지막 256 KB, 이후에는 추가분만).
  가장 최신 레코드의 **최상위** `cwd`를 고르며, 중첩 필드는 `Utf8JsonReader.Skip()`으로 건너뛴다.
- **`AgentSessionRef.WorkFolder`** (신규 init 속성): `ClaudeLiveStatusSource.Map`이 채운다. `Cwd`는 상태 파일 값을
  그대로 둔다. 대화 기록, 서브에이전트, 하네스 전문가 리더가 `Cwd`로 파일을 찾기 때문이다.
- **`WorktreeAffiliation.ClaudeAwayTree` / `IsClaudePoolTree`**: §3-b 규칙. 인정하는 위치는 메인 트리와
  `<main>/.claude/worktrees/<name>`(스캔에 등록된 것)뿐이다.
- **Avalonia `UpdateTabTrees`**: Claude는 `WorkFolder` + `ClaudeAwayTree`로 판정하고, Codex는 기존대로
  `Cwd` + `AwayTree`를 쓴다. `TerminalTabViewModel.Settle`로 같은 판정이 2패스 연속 나와야 반영한다.
  상태 파일 cwd를 대체값으로 쓰지 않는다.
- 테스트: `ClaudeWorkFolderTests` 6건, `TabTreeSettleTests` 3건. 전체 결과: ZeroCommon 1577 통과(건너뜀 37),
  Avalonia 143 통과.
- 실데이터 대조: moa-ep7(경로 진입)과 harness-knowledge(Bash만)는 각자의 워크트리로 나왔다. Ani(이름 생성)는
  `ExitWorktree keep` 이후라 main으로 나왔는데, 이것이 맞는 값이다. 최상위 cwd는 전부 Windows 표기였고,
  `/c/…` 형태는 중첩 필드에만 있었다.
- 문서: 지침 상태를 "적용됨, 관찰 계속"으로 바꾸고 §1 표, §4-b 적용표, §5·§6을 갱신했다. 그 밖에
  `harness/knowledge/README.md` 색인과 `CLAUDE.md` Avalonia 워크트리 항목도 고쳤다.
- WPF 프로젝트 diff 없음(변환 게이트 준수).

## 평가

평가축: 이 작업에 매칭되는 에이전트·엔진 정의가 없고 config에 `evaluation`도 없어서, 기본 수행 3축을 썼다.

| 축 | 등급 | 근거 |
|---|---|---|
| 코드 안전성 | A | 읽기 전용 IO이고 `FileShare.ReadWrite|Delete`로 연다. 파일을 못 찾으면 3초 동안 재시도하지 않는다(throttle). 덜 쓴 줄은 다음 패스로 넘긴다. JSON 예외를 삼키며 UI 스레드 비용은 패스당 추가분만 |
| 아키텍처 정합성 | A | 규칙과 IO는 ZeroCommon에, 호스트에는 선택과 완충만 둔다. `Cwd`의 기존 의미를 지켜 다른 리더에 영향이 없다. WPF 무변경 |
| 테스트 가능성 | A | 리더, 규칙, 완충 모두 헤드리스 단위 테스트가 있다. 통합 경로(트래커 → 탭)는 Debug GUI에서 실측했고 운영자가 확인했다(아래 GUI 실측) |

## GUI 실측 (2026-12-04 17:52~)

Avalonia Debug 빌드를 Store판과 나란히 구동했다. 제로T의 Bash만으로 분리한 세션 `b7426f02`는 상태 파일 cwd가 main인데,
`--resume`하자 4초 뒤 `worktree-harness-knowledge`로 인식됐다. `-cli worktree list`에서도 그 행에 `zero-test/Claude-Sam`이
잡혔다. 이름 생성 세션 analysis-doc의 두 탭도 그대로 인식됐다. 운영자 확인: "인식 잘 된 것 같아".

## 다음 단계 제안

- Codex: 기존 방식 유지(운영자 결정 2026-12-04). 개선 사항이 생기면 운영자가 전달한다.
- 진행 중인 세션이 이동하는 경우(경로 진입 직후, 잠깐 `cd`했다 나오기, ExitWorktree 후 귀가)는 아직 로그로 확인하지 않았다.
  실사용 중에 `[Worktrees]` 줄을 지켜본다.
- §5에 남은 항목: 같은 버전에서 두 방식 재현, `--resume` 동작, macOS의 cwd 표기, `cd` 체류 시간(완충 2패스의 근거).
