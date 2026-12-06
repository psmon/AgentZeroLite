---
date: 2026-12-06T23:42:00+09:00
agent: build-doctor
type: review
mode: execution
trigger: "release build"
---

# Pre-release build check — chat capture release

## 실행 요약

security-guard 게이트 통과 뒤 빌드 파이프라인을 점검했다.

## 결과

- `dotnet build Project/AgentZeroAvalonia -c Debug` → 오류 0.
- `-p:IncludeDesktopControl=false` 빌드 → 오류 0, dll에 `CaptureViewModel` 없음(Store 경로와 같은 조건).
- 테스트(운영자 요청 범위 밖이지만 개발 중 실행): ZeroCommon.Tests 1,619 통과 / 36 건너뜀, AgentZeroAvalonia.Tests 189 통과.
- `Project/version.txt` = 0.28.0, 최신 태그 v0.28.0 → 다음 버전은 역행하지 않음.
- 새 csproj 속성 `IncludeDesktopControl`은 Windows RID(또는 RID 없음)에서만 적용 → `release.yml`의 osx-arm64 / linux-x64 publish에서는 자동으로 빠진다.
- WPF 프로젝트 diff 없음(`git diff v0.28.0...HEAD -- Project/AgentZeroWpf` 비어 있음).
- 오디오 감시 경로 변경 없음 → audio-regression-review 레인은 해당 없음.

## 평가

- 빌드 파이프라인 정합성: 통과. 릴리스 진행 가능.

## 다음 단계 제안

- 태그 후 `release.yml`의 macOS·Linux 잡이 `IncludeDesktopControl` 조건을 실제로 건너뛰는지 아티팩트 크기·실행으로 확인.
