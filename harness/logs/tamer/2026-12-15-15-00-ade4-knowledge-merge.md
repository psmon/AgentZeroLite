---
date: 2026-12-15T15:00:00+09:00
agent: tamer
type: improvement
mode: log-eval
command: "취합해서 지식도 머지해죠.."
---

# ADE-4 턴 기록 — 흩어진 지식을 취합해 main에

## 실행 요약

ADE-4 구현(`26e0f34`)이 main에 들어간 뒤, 조사 문서·구현 로그·E2E 실측·코드에 흩어진 것을 "다음 사람이 다시
알아내지 않아도 되는 것" 기준으로 한 문서에 모았다. 정원 밖 진입점(CLAUDE.md, README-Avalonia 쌍)은 그 문서를
가리키게만 했다.

## 결과

| 파일 | 변경 |
|---|---|
| `harness/knowledge/_shared/turn-checkpoints.md` | 신규 — 지도, 섀도 git 계약, 스냅샷·복원·충돌, 턴 경계 표, 실측 규칙, 검증법, 미구현 |
| `harness/knowledge/README.md` | 레이아웃에 추가 |
| `CLAUDE.md` | Reference projects에 `Docs/agent-ade/` 행(세션 초 보류분 — worktree의 CLAUDE.md는 깨끗해서 여기서 처리), Avalonia 절에 턴 기록 항목 |
| `README-Avalonia.md` / `README-Avalonia-KR.md` | ± DIFF 아래 ⏱ Turn history 행(두 언어 같은 내용) |
| `harness/harness.config.json`, `harness/docs/v1.15.5.md` | 1.15.4 → 1.15.5 (지식 패치) |

처음 표 행을 awk로 넣다가 `\|`가 `|`로 풀려 표가 깨지고 줄 끝이 섞여, 세 파일을 되돌리고 Edit으로 다시 넣었다.

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 워크플로우 개선도 | A | 턴 기록을 고치거나 확장할 때 조사 문서·로그·코드를 오갈 필요 없이 한 문서에서 시작 |
| Claude 스킬 활용도 | 4 | `agentzero-cli` 스킬 명령표는 구현 커밋에서 이미 갱신, 이번엔 지식만 |
| 하네스 성숙도 | L4 | `_shared` 지식이 실측 규칙·검증 절차·한계까지 갖춤; 에이전트/엔진 변경 없음 |

## 다음 단계 제안

- 처음 여는 Turn history 창 크기(보조 모니터를 거의 채움) 조정.
- Codex/Hermes 턴, worktree 이동 E2E — 결과는 `turn-checkpoints.md` §5에 날짜와 함께.
