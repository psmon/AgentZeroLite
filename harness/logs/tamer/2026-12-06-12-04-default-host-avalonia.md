---
date: 2026-12-06T12:04:00+09:00
agent: tamer
type: improvement
mode: log-eval
trigger: "하네스를 업데이트해"
---

# 기본 호스트를 Avalonia로 — 지식 갱신

## 실행 요약

운영자 결정: "WPF를 고치라고 하지 않는 이상 Avalonia가 표준 기본. WPF→Avalonia 전환 성공. 못 옮긴 것은 필요에 따라 추가 영입."
워크트리 `worktree-usability-improvements`(사용성 개선 작업 준비)에서, 이 결정을 프로젝트 지침과 정원 지식에 반영했다.

## 결과

- 새 지식 `knowledge/_shared/default-host.md`: 호스트 판정 표(호스트 언급 없음 → Avalonia), WPF 미러링 금지,
  WPF에만 남은 기능 목록(2026-12-06 시점, README-Avalonia의 ⏳ 행), 에이전트별 영향.
- `_shared/agentzerolite-architecture.md`: 프로젝트 표에 Avalonia와 그 테스트 추가, 기본 호스트 배너.
- `agents/build-doctor.md`: 1단계 빌드 대상이 Avalonia, WPF는 변경했거나 요청이 있을 때만.
- `agents/test-runner.md`: `AgentZeroAvalonia/**` → `AgentZeroAvalonia.Tests` 매핑, 전체 모드에 Avalonia 헤드리스 스위트 추가.
- 정원 밖: `CLAUDE.md` 상단 *Default host* 절과 전략 문단 교체, `README-Avalonia(-KR).md` 역할 행과 전략 절,
  `README(-KR).md`의 README-EX 행 — 짝 문서를 함께 고침.
- config 1.15.0 → 1.15.1, `docs/v1.15.1.md`.

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 워크플로우 개선도 | B | 앞으로의 요청이 호스트 질문 없이 Avalonia로 바로 간다. 빌드와 테스트 절차도 기본 호스트를 본다 |
| Claude 스킬 활용도 | 3 | `agentzero-cli` 스킬은 이미 Avalonia를 우선하므로 손대지 않았다. 스킬 연동은 새로 생기지 않았다 |
| 하네스 성숙도 | L4 | 정책이 지식 한 곳(canon)에 있고, 그것에 기대는 두 절차를 함께 맞췄다. 나머지 다섯 에이전트의 WPF 경로 예시는 아직 남아 있다 |

## 다음 단계 제안

- code-coach / security-guard / test-sentinel의 감시 경로 목록에 `Project/AgentZeroAvalonia`를 넣는다. Avalonia 변경을 처음 리뷰할 때 함께 한다.
- WPF 전용 기능을 영입할 때마다 `default-host.md`의 목록과 README-Avalonia 표를 같이 갱신한다.
