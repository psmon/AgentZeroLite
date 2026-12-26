---
date: 2026-12-26T13:52+0900
agent: code-coach
type: review
mode: execution
trigger: "시크릿키 업데이트함..진행해죠"
---

# Pre-commit review — ToolSurveyTests no longer counts the machine's own packages

## 실행 요약
agent-one 0.10.0 첫 릴리스 실행이 Linux 러너에서 테스트 1건으로 멈췄다. 테스트 한 곳만 고쳤다.

## 결과
- 원인: 조사는 실제 `/usr/local/lib/node_modules` 도 읽는데 테스트가 전역 패키지 수를 2로 고정했다.
- 수정: 개수 대신 심어 둔 두 패키지가 목록에 있는지 확인한다. 제품 코드는 그대로다. 지적 사항 없음.

## 평가
- 코드 안전성: 영향 없음(테스트 전용).
- 아키텍처 정합성: 영향 없음.
- 테스트 가능성: 실행 기기에 설치된 패키지에 좌우되지 않는다.

## 다음 단계 제안
- 없음.
