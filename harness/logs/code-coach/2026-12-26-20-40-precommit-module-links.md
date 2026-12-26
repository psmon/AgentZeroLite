---
date: 2026-12-26T20:40+0900
agent: code-coach
type: review
mode: execution
trigger: "이 워크트리에서 계속 커밋푸시하며 작업을 이어갈게"
---

# Pre-commit review — a write says when an import lost its export

## 실행 요약
`Tools/ModuleLinks`를 새로 두고 `AgentLoop`의 쓰기 결과에 안내로 붙였다.

## 결과
- 파일을 읽기만 한다. 결과는 `[note]`이며 쓰기를 실패로 만들지 않는다(여러 파일을 고치는 중간 상태는 정상이므로).
- 확신할 수 없는 경우(CommonJS, `export *`, 구조 분해, 여러 줄 선언, 아직 없는 파일, 외부 주소)는 말하지 않는다.
- 탐색은 파일의 폴더 또는 한 단계 위에서 시작하고 파일 300개·500 KB로 제한한다. `node_modules`와 링크 폴더는 건너뛴다.
- 실제 결과물 확인: Cycle #9 재실행에서 깨진 두 파일만 지적했고, 다른 테트리스 폴더 3개에서는 지적이 없었다.

## 평가
- 코드 안전성: 읽기 전용, 접근 오류는 검사 생략으로 처리.
- 아키텍처 정합성: `WriteCheck`와 같은 자리·같은 방식. 정규식은 소스 생성(AOT 게시는 이번에 돌리지 않음).
- 테스트 가능성: `ModuleLinksTests` 20개, agent-one 전체 1,116개 통과.

## 다음 단계 제안
- 다음 실행에서 이 안내가 실제 수정으로 이어지는지 본다.
