---
date: 2026-12-14T22:55:00+09:00
agent: engine:orca-adoption
type: review
mode: execution
trigger: "ADE 기능 영입"
---

# ADE 기능 갭 분석 — Avalonia 기준 재조사 (2026-12)

## 실행 요약

operator 요청: "AgentZero에 ADE 개발툴 기준으로 추가로 적용되면 좋을 기능 조사, 이후 개발 착수 가능 — 워크트리 분리".
worktree `.claude/worktrees/ade-feature-research` (브랜치 `worktree-ade-feature-research`, main `bf574a4` 기준)에서 진행.

1. 내부 현황: `README-Avalonia.md` 변환표, Avalonia `-cli` 라우터, ZeroCommon 폴더를 대조. 2026-08 orca 1차 영입분(W1~W9) 중
   오케스트레이션·자동화·훅·trust preset·스킬 스텁은 **ZeroCommon 코어 + WPF 배선**으로만 존재하고 Avalonia에 없음을 확인.
   Avalonia `worktree`는 list/open/close만 있고 생성이 없다. diff 줄 주석 → 터미널은 이미 Avalonia에 있음.
2. 외부 조사: 웹 조사 에이전트 2개 병렬(독립/OSS 12종, 벤더 11종). 출처 URL 포함 보고.
3. 산출: `Docs/agent-ade/README.md` (공통 기능 / AgentZero 위치 / 갭 G1~G10 / 착수 후보 ADE-1~10 / 의존 관계 / 출처).
   `Docs/agent-orca/README.md`에 갱신 포인터 추가.

## 결과

- 2026 ADE table stakes: 작업=worktree 생성, 세션 인박스, diff 대화형 리뷰(직전 턴 범위), PR·CI·머지 앱 내 처리, 원격 알림·승인.
- AgentZero가 앞선 곳: 에이전트 상태를 상태 파일/rollout으로 읽음, 에이전트가 옮겨간 worktree 추적(`WorktreeAffiliation`),
  Cluster/Discord/Remote, Agent Stage 서브에이전트, 재개 중복 방지.
- 핵심 갭: G1 worktree 생성 흐름, G2 PR·CI 루프, G3 인박스, G4 턴 체크포인트, G5 오케스트레이션 이식, G6 자동화 이식.
- 권장 착수 순서: ADE-1 → ADE-3 → ADE-2 → ADE-4.
- 참조 클론 `E:\git-other\orca`는 현재 이 PC에 없음(드라이브 없음) — 문서에 기록.

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 코드 안전성 | N/A | 조사 단계, 코드 변경 없음. 제안에 머지 수동·토큰 미저장(gh 위임) 원칙을 명시 |
| 아키텍처 정합성 | Pass | 모든 후보가 ZeroCommon 기존 코어 재사용 + Avalonia 호스트 배선으로 설계됨, WPF 미변경 |
| 테스트 가능성 | B | ADE-1/3/4는 헤드리스 테스트 대상(이름 규칙·포트 할당·체크포인트 ref)을 명시. ADE-2는 `gh` 의존이라 파서만 헤드리스 |
| 이식 충실도 | Pass | orca/Conductor 등의 명세(.worktreeinclude, setup/archive, 포트 블록, private ref 체크포인트)를 개념으로만 옮김 |
| 스코프 규율 | Pass | ACP·클라우드 핸드오프·줄 작성자 표시·PR 스택은 보류로 분리 |

## 다음 단계 제안

- operator가 착수 후보를 고르면 같은 worktree에서 구현(권장: ADE-1).
- 착수 시 `orca-adoption` 엔진의 계획 정본을 `Docs/agent-ade/`로 확장할지 결정(엔진 cross-reference 갱신 + 하네스 patch 버전).
- CLAUDE.md 참조 프로젝트 표의 "orca, ADE" 행에 `Docs/agent-ade/` 추가 — main 체크아웃에 CLAUDE.md 미커밋 변경이 있어 이번엔 보류.

## 후속 수정 #1 (2026-12-15)

- operator 질문 "ADE-1이 해소하는 불편은?" → `Docs/agent-ade/README.md`에 "ADE-1이 없애는 불편" 절(지금 3가지 방식 / 비교표 / 해결하지 않는 것) 추가.
- **operator 결정: worktree 분리는 개발자 선택, 강제하지 않음 → ADE-1 보류.** ADE-5·ADE-8은 함께 보류.
- 개정 순서: ADE-4(턴 체크포인트 + 턴 diff, 단일 폴더 운용 기준 설계 추가) → ADE-3 → ADE-2(현재 브랜치 기준).

## 후속 수정 #2 (2026-12-15)

- "git 없이도 diff?" → 섀도 저장소 방식으로 설계 보강(git 실행 파일만 있으면 비-git 폴더도 가능, git 없는 PC는 꺼짐).
- 기존 Code view ± DIFF(Working tree / AI changes)와 비교표 추가 — ADE-4는 `AiChangeJournal`의 발상을 터미널 에이전트로 일반화. `TextDiff`가 이미 있음을 확인해 앞선 "diff 엔진 필요" 서술 정정.
- UX: Code view(폴더 계층)와 턴(작업 계층)은 표현 계층이 다르다는 operator 지적 → DIFF 세 번째 source 안 철회.
  **채택: 사이드바 워크스페이스/worktree 우클릭 → "⏱ 턴 기록…" → 워크스페이스당 별도 창(필터/턴 목록/diff 3단).** `Bot writes` 이름 변경 제안도 철회.
