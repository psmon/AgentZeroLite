---
date: 2026-12-07T21:56:00+09:00
agent: build-doctor
type: review
mode: execution
trigger: "release build"
---

# Pre-release build check — v0.29.1 (UI layout)

## 실행 요약

security-guard 게이트 통과 뒤 빌드 파이프라인을 점검했다.

## 결과

- `dotnet build Project/AgentZeroAvalonia -c Debug` → 오류 0.
- `-p:IncludeDesktopControl=false` 빌드(Store MSIX와 같은 조건) → 오류 0.
- 테스트(운영자 요청 범위 밖이지만 개발 중 실행): AgentZeroAvalonia.Tests 189 통과.
- `Project/version.txt` = 0.29.0, 최신 태그 v0.29.0 → 다음 버전 0.29.1은 역행하지 않음.
- csproj·워크플로·마이그레이션 변경 없음. WPF 프로젝트 diff 없음.
- 오디오 감시 경로 변경 없음 → audio-regression-review 레인 해당 없음.

## 평가

- 빌드 파이프라인 정합성: 통과. 릴리스 진행 가능.

## 다음 단계 제안

- 같은 커밋에서 Store MSIX(1.29.1.0)를 빌드해 제출.
