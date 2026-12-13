---
date: 2026-12-13T02:30:00+09:00
agent: tamer
type: improvement
mode: log-eval
command: "C:\\code\\psmon 하위에 카카오톡 대화하기/분석/카카오채널 검색/카카오로 상담하기 카카오제어 클로드 스킬 + 커스텀 hub(mod) 제작, github public, 하네스는 제작 기법 지식만 갱신"
---

# 카카오톡 PC 제어 플러그인(kakao-control) 제작 지원 — 지식만 정원에

## 실행 요약

이 정원(AgentZeroLite)에서 측정과 제작을 지원하고, 산출물은 **정원 밖** 새 저장소 `C:\code\psmon\kakao-control`
(→ https://github.com/psmon/kakao-control, public)에 두었다. 작업은 워크트리 `kakao-control-skill`에서 했다.
운영자 규칙에 따라 하네스에는 에이전트, 엔진, 트리거를 추가하지 않고 지식 한 장만 남겼다.

- 출발점: `ZeroCommon/Capture/Windows/WindowsChatCapture.cs`(카톡 = 클릭 + Ctrl+A/C), `Os/WindowsOsControl.Activate`.
- 측정 대상: 실제 카톡 PC(메인 창은 오른쪽 150% 모니터, 주 모니터는 200%). 보내기는 운영자가 허락한 "나와의 채팅"에서만 했고,
  읽기와 검색은 운영자가 지정한 친구 방에서만 했다.
- 산출물: `kakao.ps1` + `KakaoNative.cs`(PS 5.1 Add-Type, 설치 없음), 스킬 4종과 `GUIDE.md`, 허브 mod
  (`register.tsx`, 타입 계약, 테스트 4개), marketplace, README(한국어와 영어).

## 결과

| 항목 | 결과 |
|---|---|
| 읽기 | 목록에 게시한 Ctrl+A/C → 클립보드(복원). 친구 방 15줄, 나와의 채팅 전체. 실제 키보드는 안 씀 |
| 보내기 | WM_CHAR(W) 입력 + 전송 버튼에 게시한 클릭. 두 줄 메시지 전송 확인(줄바꿈 = VK_RETURN 키 메시지) |
| 검색 | 검색 Edit에 WM_SETTEXT + PrintWindow + Windows OCR(ko) → 행(title, detail, meta, 좌표) |
| 열기 | OCR 행 좌표에 게시한 더블클릭 → 새 방 → 메인 모니터로 이동 → 포커스 반환 |
| Spy 경로 | WM_GETTEXT, UIA, MSAA 모두 목록 텍스트 없음(실측) → OCR 채택 |
| 스크롤 | 게시한 휠로 PC에 불러와진 범위까지. "지난 대화 보기"는 게시 클릭과 실제 클릭 모두 실패 → 한계로 문서화 |
| DPI | 카톡 = System aware 192 → 스레드를 카톡 컨텍스트로 맞춰 좌표계를 통일 |
| 허브 | `claude plugin validate` 통과, `claude plugin test` 4/4, tsc 통과 |
| 공개 | 실제 이름 2개를 일반 예시로 교체, scan_secrets 깨끗, `gh repo create --public --push` |
| 부작용 | 측정 초반에 Enter가 첫 결과(오픈채팅방 1개)를 열었다가 즉시 닫음. 메시지는 보내지 않았지만 그 방이 읽음 처리됐을 수 있음 |

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 워크플로우 개선도 | B | 정원의 카톡 지식(WindowsChatCapture)이 독립 플러그인으로 이어졌고, 측정한 내용이 지식 한 장에 모였다. 정원 안의 흐름 자체는 바뀌지 않았다(의도된 범위) |
| Claude 스킬 활용도 | 4 | harness-creator(지식 갱신 절차), plugin-authoring(mod, validate, test, GitHub 절차)을 엮었다. 정원의 기존 스킬(agentzero-cli 등)은 쓸 필요가 없었다 |
| 하네스 성숙도 | L4 | 변화 없음. 지식 한 장 추가(_shared). 에이전트, 엔진, 트리거는 손대지 않음(운영자 규칙) |

## 다음 단계 제안

- AgentZero `KakaoClipboardCapture`를 게시 메시지 방식(PostCtrlKey, PostWheel)과 DPI 매칭으로 바꿀지는 운영자가 결정할 일이다.
  바꾸면 캡처 중에도 사람의 마우스와 키보드를 빼앗지 않는다(지식 문서의 "후보" 절).
- 플러그인 쪽에서 남은 일: 추가하지 않은 채널의 PC 앱 내 검색 경로 조사, "지난 대화 보기" 대안(모바일 백업 등) 조사, macOS 카톡은 범위 밖.

### 추가 실측 (2026-12-13, 6인 단톡 분석)

- `read -Room <멤버 이름 일부> -Pick 1 -Scroll 8`: 160개, 11/21~12/12(22일). 방은 메인 모니터로 옮겨졌고 포커스는 돌아옴.
- 검색 OCR 제목은 멤버 이름 한 글자를 잘못 읽었고 복사 텍스트는 정확했다 — 이름은 복사 결과를 따른다. 지식 문서 측정 표에 두 줄 추가.
