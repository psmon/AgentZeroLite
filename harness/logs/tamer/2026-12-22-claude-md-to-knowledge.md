---
date: 2026-12-22
agent: tamer
type: improvement
mode: log-eval
trigger: "하네스에 영입하고 메모리 청소"
---

# CLAUDE.md 상세 내용을 하네스 지식으로 영입 (v1.15.7)

## 실행 요약

세션 시작만으로 컨텍스트 28%(113k / 400k)가 찼고, 그중 `CLAUDE.md` 가 60.3k 토큰이었다. 영역별 설계 노트와 실측 함정을
`_shared/codebase/` 13개 파일로 원문 그대로 옮기고, 루트에는 규칙과 색인만 남겼다.

## 결과

- `CLAUDE.md`: 151,750 → 약 11.7 KB
- 하네스에 없던 내용(BotCards, PdsaMemory, HermesLiveStatusSource, KakashiHarness 등)을 보존
- 낡은 지식 정정: `agentzerolite-architecture.md` 의 Native DLL pinning

## 다음 단계 제안

- build-doctor / security-guard 의 conpty.dll 점검 항목 정리
- README-Avalonia, AgentOne README 와 `codebase/` 사이의 중복 정리
