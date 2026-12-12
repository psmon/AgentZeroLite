---
date: 2026-12-12T21:50:00+09:00
agent: build-doctor
type: review
mode: execution
trigger: "release build"
---

# Release build check — v0.33.0 (AgentZero Cluster)

## 실행 요약

security-guard 게이트 통과 뒤(`harness/logs/security-guard/2026-12-12-21-40-cluster-release-gate.md`) 빌드 파이프라인을 점검했다.

## 결과

| 항목 | 결과 |
|---|---|
| `Project/version.txt` | 0.32.0 → 0.33.0 (새 기능 → minor), 태그 `v0.33.0` |
| Avalonia Debug — 다운로드판 구성 | 오류 0 |
| Store MSIX 구성 (`IncludeRemote/DesktopControl/WearableHost=false`) | 오류 0, 클러스터 포함(`ClusterViewModel` 존재 — `build-msix.ps1`이 이제 이것을 요구) |
| Mac App Store 구성 (`IncludeRemote/ChatGateway/Cluster=false`) | 오류 0 |
| 새 패키지 | Akka.Cluster 1.5.67(ZeroCommon) — Akka 1.5.67과 같은 버전선, 관리 코드만, 새 네이티브 없음 |
| EF 마이그레이션 | 변경 없음 |
| WPF | `git diff --stat main -- Project/AgentZeroWpf` 비어 있음(참조 빌드 영향 없음 — ZeroCommon 변경은 공유) |
| 테스트(참고, 게이트 아님) | ZeroCommon 1725 + 클러스터 신규 2(untrusted), Avalonia 200 통과; 두 GUI E2E 23/23 |

## 평가

Pass — 태그 진행.

## 다음 단계 제안

- MSIX 스테이지 빌드(`build-msix.ps1`)는 Store 제출 때 로컬에서 실행.
