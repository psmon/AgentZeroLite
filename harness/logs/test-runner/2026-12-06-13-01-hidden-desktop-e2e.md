---
date: 2026-12-06T13:01:00+09:00
agent: test-runner
type: improvement
mode: execution
command: "단일 모니터 — 테스트 데스크톱에서 e2e, 화면·키보드·마우스를 빼앗지 않고"
---

# 숨은 가상 데스크톱 e2e — 세션 복원 "Close terminal" 검증

## 실행 요약

단일 모니터, 가상 데스크톱 `Maiin`(운영자) / `테스트`. Avalonia Debug GUI를 `--desktop 테스트`로 띄우고
`-cli window list | press | capture`만으로 세션 복원 질문 창의 **Close terminal**(같은 브랜치의 1번 작업)을 검증했다.
0.05초 간격으로 포그라운드 pid와 현재 데스크톱을 감시했다.

## 결과

- 최종 실행: 질문 창 2개를 캡처하고 press 2회 → E2E-A, E2E-B가 시작 없이 닫힘. 45초 동안 포그라운드는 운영자 창,
  데스크톱은 `Maiin` 그대로 — **통과**.
- 거기까지 운영자 화면이 넘어간 경로 4개를 스택으로 찾아 막았다: 숨은 채 표시된 창의 활성화, 모달 종료 시
  Avalonia `owner.Activate()`, 웹뷰(터미널) 포커스 → WebView2 활성화, UIA `InvokePattern`의 선활성화.
- 운영자가 중간에 두 번 멈추고 알려 줬다("창이 전환되어 main 데스크 유지 안 됨", "시작하자마자 전환됨").
  두 번 다 그 피드백이 다음 경로를 찾는 단서였다.
- 단위 테스트: `VirtualDesktopsTests` 11개 통과. `AgentZeroAvalonia.Tests` 143개 통과.
- 부수 효과: Debug 프로필(`AgentZeroLite-Debug`)의 Claude 탭 5개가 테스트 중에 닫혔다(정식판 데이터는 무관).

## 평가

| 축 | 결과 | 근거 |
|---|---|---|
| 코드 안전성 | 양호 | 문서화된 API만 씀(자기 창만 이동). 고정하지 않은 앱의 동작은 그대로 |
| 아키텍처 정합성 | 양호 | 레지스트리·COM은 ZeroCommon `Os/`, 창 정책은 Avalonia 호스트. WPF 무변경 |
| 테스트 가능성 | 개선 | 단일 모니터에서도 화면을 빼앗지 않는 GUI e2e 경로가 생겼다. 새로 활성화되는 경로는 스택과 함께 로그에 남는다 |

## 다음 단계 제안

- 다른 대화상자나 팝업(알림 팝업, 팔레트, 플로팅 창)도 숨은 상태에서 한 번씩 돌려 보고, 새 경로가 로그에 나오면 막는다.
- `window press` 말고도 체크박스와 목록 선택이 필요해지면 같은 automation peer 방식으로 동사를 늘린다.
