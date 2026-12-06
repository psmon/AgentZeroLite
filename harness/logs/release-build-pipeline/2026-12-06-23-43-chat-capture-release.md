---
date: 2026-12-06T23:43:00+09:00
agent: engine:release-build-pipeline
type: release
mode: execution
trigger: "에이전트빌더 배포해"
---

# Release pipeline — chat capture + AI desktop control

## 실행 요약

| Step | Agent | Result |
|------|-------|--------|
| 1 | security-guard | pass — High 1건(S-1, 채팅 내용 → 터미널 타이핑 인젝션 경로)을 이 릴리스 안에서 수정 후 0 critical / 0 high. `harness/logs/security-guard/2026-12-06-23-40-chat-capture-desktop-control.md` |
| 2 | audio-regression-review | no-op — 오디오 감시 경로 변경 없음 |
| 3 | build-doctor | pass — `harness/logs/build-doctor/2026-12-06-23-42-prerelease-chat-capture.md` |

## 결과

agent-zero-build 스킬로 넘김: main fast-forward → version bump → annotated tag → `release.yml`
(Windows Setup/ZIP + macOS .pkg + Linux .deb/.tar.gz — 다운로드판 전체, Store 제외).

## 평가

- 게이트 결정: passed. 웨이버 없음.

## 다음 단계 제안

- 릴리스 후 홈 페이지 배포(`doc-v` 태그)로 설치 안내 페이지 갱신.
