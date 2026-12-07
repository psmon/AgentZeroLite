---
date: 2026-12-07T21:57:00+09:00
agent: engine:release-build-pipeline
type: release
mode: execution
trigger: "배포페이지 한번진행하고.. MS STORE업데이트도 진행"
---

# Release pipeline — slim scroll bars, resizable sidebar, close buttons

## 실행 요약

| Step | Agent | Result |
|------|-------|--------|
| 1 | security-guard | pass — 0 critical / 0 high. `harness/logs/security-guard/2026-12-07-21-55-ui-layout-release.md` |
| 2 | audio-regression-review | no-op — 오디오 감시 경로 변경 없음 |
| 3 | build-doctor | pass — `harness/logs/build-doctor/2026-12-07-21-56-prerelease-ui-layout.md` |

## 결과

agent-zero-build 스킬로 넘김: version bump 0.29.1 → annotated tag `v0.29.1` → `release.yml`
(Windows Setup/ZIP + macOS .pkg + Linux .deb/.tar.gz). 같은 커밋에서 Store MSIX 1.29.1.0 빌드·제출.

## 평가

- 게이트 결정: passed. 웨이버 없음.

## 다음 단계 제안

- Store 인증 통과 후 운영자가 Partner Center에서 Publish now.
