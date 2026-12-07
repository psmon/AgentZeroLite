---
date: 2026-12-07T21:55:00+09:00
agent: security-guard
type: review
mode: execution
trigger: "release build"
---

# Release gate — slim scroll bars, resizable sidebar, close buttons (v0.29.0 → v0.29.1)

## 실행 요약

릴리스 diff(`v0.29.0...HEAD`)의 보안 표면을 점검했다. 바뀐 것은 Avalonia 호스트의 화면(XAML 스타일, 사이드바
레이아웃 code-behind), 터미널 페이지의 CSS, 새 파일 `Services/UiLayoutStore.cs`, 그리고 홈 페이지·README 문구다.

## 결과

| # | 심각도 | 항목 | 처리 |
|---|---|---|---|
| S-1 | Info | `UiLayoutStore`가 데이터 프로필의 `ui-layout.json`을 읽고 쓴다. 내용은 double 두 개(사이드바 너비, 목록 비율)뿐이고 읽은 값은 `Clamped()`로 범위 안에 넣는다(비유한값 → 기본값). 경로는 `AppPaths.File`(프로필 아래)로 고정되며 사용자 입력이 경로에 들어가지 않는다. | 변경 없음 |
| S-2 | Info | `Wasm/xterm/index.html`은 `<style>`에 스크롤바 CSS만 추가했다. CSP(`default-src 'none'`)와 스크립트는 그대로다. | 변경 없음 |
| S-3 | Info | 새 네트워크 흐름, 권한, 프로세스 실행, IPC 동사 없음. Store MSIX 구성(`IncludeDesktopControl=false`) 빌드 오류 0. | 변경 없음 |

## 평가

- Critical 0 / High 0 / Medium 0 / Low 0 / Info 3 → **게이트 통과**.

## 다음 단계 제안

- 없음. 개인정보 처리방침도 그대로 — 새로 저장하는 값은 창 레이아웃 크기 두 개이고 기기 밖으로 나가지 않는다.
