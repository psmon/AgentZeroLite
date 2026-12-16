---
date: 2026-12-16T20:55:00Z
agent: tech-writer
type: creation
mode: execution
trigger: "PDSA Cycle #1 기록 + 노션 발행"
---

# PDSA Cycle #1 발행 — tool-call 자가복구 가설 & write_file 한계 발견

## 실행 요약
- ao(agent-one)로 `C:\code\zero-test` 웹채팅 빌드를 돌려 PDSA 1사이클 수행(가설→테스트→관찰→학습 확정).
- 결과를 tech-writer가 notion-cli 스킬로 "AgentZero PDSA 자가개선 로그"(`438b8545…`) 하위에 발행.
- 모델: basic gemma-4-26b-a4b(a1) / reasoning qwen4-35b-a3b(a3). 실행 `ask --jsonl --yes`(무인).

## 결과
- 노션 페이지 생성: **Cycle #1** = `438b85459d558189b52be38c4147e4df` (23블록)
  - https://app.notion.com/p/Cycle-1-tool-call-write_file-2026-12-16-438b85459d558189b52be38c4147e4df
- 세션 근거: `~/.agent-one/workspaces/zero-test-beaaeda5ea` · 디스크 산출 11파일 · e2e `test_runner.js`.

### Plan
자가복구 수정(`3bf21fa`)이 적용된 ao가 깨진 tool-call을 3회 이내 복구해 멀티파일 빌드를 완주한다(수정 전은 Repeat로 0파일 즉사).

### Do
1차 런: 전원 차단으로 a1 연결 3회 drop → ProviderError(환경 요인). resume: 같은 세션 재접속 → 11파일 모듈 생성(drop 0), 거대 재작성 churn으로 29분 cancel. e2e: 헤드리스 node+ws 통합테스트 작성·실행.

### Study
- 자가복구: 무죄·미발동(`Correction attempt` 0, 파싱 정상). 파일 0→11.
- resume 정상(끊긴 턴 복원·이어감, PC 깨어있으면 drop 없음).
- write_file 단일 한계 → 거대/중복 재작성 churn(90~102K자).
- Jev 작동(26 calls), 승인만 `--yes` 자동.
- **e2e 실측 결함**: 서버 `uuid` 의존성 에러로 미기동 → 메시지교환 미검증(turn3 Repeat). 테스트 스크립트 `WS_URL` 템플릿 버그. UI 팝업 흐름 미검증. → "파일 존재 ≠ 작동".

### Act
코드 변경 없이 학습 확정(구현은 Cycle #2 이월):
1. `edit_file(str_replace)` + `read_file` 부분읽기 도입 필요(거대 재작성 churn 제거).
2. **e2e(작동검증)를 사이클 필수 단계로 승격**.
3. 브라우저 e2e(팝업 UI) 셋업: Chrome 9222 + playwright-cli.

## 평가
| 축 | 등급 | 근거 |
|---|---|---|
| 정확성(사실 일치) | A | 수치·결함 전부 jsonl/디스크/세션상태 실측 근거 |
| 추적성(재현 가능) | A | 세션 id·커맨드·파일경로·노션 URL 명시 |
| 실행 연계(다음 행동) | B+ | Cycle #2 Plan 구체화. 단 구현·검증은 미수행(이월) |

## 다음 단계 제안
- **Cycle #2**: `edit_file(str_replace)` + `read_file(offset/limit)` 구현 → 동일 webchat에서 ① churn 감소 ② uuid 수정 후 e2e PASS ③ 브라우저 e2e 팝업 검증. (→ `harness/todo/` 승격 후보)
