---
date: 2026-12-26T21:50+0900
agent: code-coach
type: review
mode: execution
trigger: "이 워크트리에서 계속 커밋푸시하며 작업을 이어갈게"
---

# Pre-commit review — a program written this turn is run before the turn ends

## 실행 요약
`Agent/UnrunScript`를 종료 조건으로 더하고, Node 내장 모듈을 라이브러리 확인에서 뺐다.

## 결과
- 되돌림은 두 번까지라 턴이 갇히지 않는다. 실행하지 않았다고 밝힌 답은 바로 나간다. 실행 명령은 지금처럼 안전 게이트를 거친다.
- 대상은 Node 전용 흔적이 있고 아무것도 export하지 않는 스크립트와 `__main__`이 있는 Python뿐이다.
- 남는 한계: "실행하지 않았다"는 문장이 다른 일을 가리켜도 통과한다. `.ps1`·`.sh`는 보지 않는다.

## 평가
- 코드 안전성: 파일을 읽기만 한다. 위험한 스크립트의 실행을 강요하지 않는다는 문구를 넣었다.
- 아키텍처 정합성: 기존 종료 조건과 같은 방식(안내 → 사실 덧붙이기).
- 테스트 가능성: `UnrunScriptTests` 13개, agent-one 전체 1,129개 통과. AOT 게시는 이번에 돌리지 않음.

## 다음 단계 제안
- 다음 실행에서 되돌림이 실제 실행으로 이어지는 비율을 본다.
