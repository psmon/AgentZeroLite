---
date: 2026-12-20T02:10:00+09:00
agent: tamer
type: improvement
mode: log-eval
trigger: "하네스를 업데이트해"
---

# MS Store 패키지 플라이트 지식 정리 (v1.15.6)

## 실행 요약

운영자 요청: v0.35.0 배포(다운로드판 + Store 33차 제출) 뒤, Store의 한정 공유 배포(package flight)를 처음 만들어 같은 버전을
올리고, "중요한 배포 방법"이므로 하네스 지식으로 남길 것. 그룹 AgentZero insiders(Known user group, 1명) → 플라이트 Insiders →
1.35.0.0 업로드 → Submit to the Store(인증 중). 방법과 실측 함정을 `_shared/ms-store-package-flight.md` 로 정리했다.

## 결과

- 새 지식: `harness/knowledge/_shared/ms-store-package-flight.md` (README 목록 갱신)
- 정원 밖 연결: `Docs/avalonia-v2/microsoft-store.md` 33차 기록 → 이 문서
- 버전: 1.15.5 → 1.15.6 (`harness/docs/v1.15.6.md`)

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 워크플로우 개선도 | B | 다음 버전부터 플라이트 2~4단계만 반복하면 된다(그룹·플라이트는 남음). 아직 플라이트 → 일반 승격 흐름은 한 번도 돌리지 않았다 |
| Claude 스킬 활용도 | 3 | `agent-zero-build` 스킬로 릴리스, Store 제출·플라이트는 스킬 없이 Playwright CDP 스크립트 — 스킬화 여지 |
| 하네스 성숙도 | L4 | 배포 경로 셋(다운로드판, Store, 플라이트)이 모두 지식에 있다 |

## 다음 단계 제안

- 플라이트 인증 소요 시간과 테스터 PC에서 실제로 받는지(Store 로그인 계정, 24시간)를 확인해 문서에 채운다.
- 다음 릴리스에서 "플라이트 먼저(더 높은 버전) → 확인 → 일반 제출" 순서를 한 번 돌려 본다.
- Store 제출 Playwright 스크립트(개요 읽기 / 업로드 / 목록 채우기 / 제출 / 플라이트)를 저장소의 스크립트나 스킬로 옮긴다.
