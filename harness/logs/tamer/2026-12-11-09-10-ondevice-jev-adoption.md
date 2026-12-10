---
date: 2026-12-11T09:10:00+09:00
agent: tamer
type: evaluation
mode: execution
command: "AgentZero 온디바이스 모델 영입 검토 (Gemma 4 / Nemotron 다음, 판단형 AI Jev 분리·키 영입, 온디바이스 Jev 대항마 1개)"
---

# 온디바이스 모델 영입 검토 — 채팅 모델 다음 · 판단형 AI(Jev) · 온디바이스 판단 모델

## 실행 요약

워크트리 `ondevice-jev-adoption`에서 네 갈래를 진행했다.

1. **채팅 모델 다음**: Gemma 4 E4B QAT(4.2 GB), Nemotron 3 Nano 4B(2.8 GB)를 받아 우리 llama.cpp에서 로드·속도·한국어 답을 쟀고,
   `AGENTLOOP_TEMPLATE` × `GEMMA_MODEL_PATH`로 GBNF 도구 루프 스위트를 세 구성(A E4B+구 마커, B E4B+Gemma 4 마커, C Nemotron+ChatML) 돌렸다.
2. **판단형 AI 분리**: ZeroCommon `Decisions/`(엔진 인터페이스, Jev 클라이언트 — agent-one `JevClient` 이식, 설정 저장소),
   Avalonia Settings → Decision AI, `-cli decide …`. agent-one의 Jev 키를 `import-key`로 읽어 DPAPI 봉인 저장, 실호출 확인.
3. **온디바이스 대항마**: 후보 6종 조사(라이선스·한국어·런타임), JevK5 / Mica / Gemma 재활용을 한 번의 순전파 + 라벨 로짓으로 구현,
   38문항(한국어 28) 벤치로 Jev와 비교.
4. 문서: `Docs/agent-ondevice/README.md`, `CLAUDE.md` Decision AI 절.

## 결과

| 항목 | 결과 |
|---|---|
| Gemma 4 다음 | E4B **QAT** — 같은 구조, 파일 5.1→4.2 GB, CPU 4스레드 12.7→17.2 tok/s, GPU 48→56 tok/s |
| Nemotron 다음 | Nemotron 3 Nano 4B — 2.8 GB, 1.8 s 로드, GPU 51 / CPU 12 tok/s, 도구 루프 결과 E4B와 동일. 한국어 답은 일반론 → 영어·경량 대안 |
| 도구 루프 스위트 | 세 구성 동일: 파서·T0·T1G·T2G·T3G·T5G·T6G 통과, T4G 0/5(`os_list_windows`), T7G 0/3(호출 없음) → 실패는 프롬프트 쪽. Gemma 마커 기본값 유지 |
| Jev | `jev-1.14.0` 354 ms, 키 ••••2cfc `settings (sealed)`, 38/38 · Brier 0.02 |
| 온디바이스 채택 | **Mica v0.5 4B** (Apache-2.0, 2.5 GB, 한국어 명시) 37/38 · 한국어 27/28 · Brier 0.04 · 하한 0.8에서 틀린 실행 0. `LocalDecisionModelCatalog.Default` 변경, 이 컴퓨터 `localModel` = Mica, GPU 실호출 479 ms(로드 4.8 s) |
| 2순위 / 기준선 | JevK5 36/38(Brier 0.06), Gemma 재활용 36/38(틀린 답 0.98–1.00, 하한으로 못 거름 → 판단 엔진으로 사용 안 함) |
| 공통 약점 | 한국어 반어 승인문(`adv-approve-ko-sarcasm`) — 로컬 셋 다 오답 |
| 테스트 | ZeroCommon Decisions + SecretProtection 34/34, Avalonia Settings 13/13. `bench --json`의 대소문자만 다른 키(`Cases`/`cases`) 수정 → `results` |

## 평가

| 축 | 등급 | 근거 |
|---|---|---|
| 워크플로우 개선도 | B | 판단 엔진이 설정·CLI·벤치까지 한 덩어리로 생겨 모델 교체를 숫자로 판정할 수 있게 됐다. 단 아직 에이전트 루프에 연결되지 않아 사용자 흐름 개선은 0 |
| Claude 스킬 활용도 | 3 | agentzero-cli 규칙(WinExe → `Start-Process -NoNewWindow -Wait`)을 따랐다. GUI E2E(agent-desk-test + 숨은 데스크톱)는 운영자가 거절해 헤드리스 CLI·Avalonia 헤드리스 테스트로 대신했다 |
| 하네스 성숙도 | L3 | 측정 근거가 문서(`Docs/agent-ondevice`)·CLAUDE.md에, 비채택 후보와 레시피가 `knowledge/_shared/ondevice-model-candidates.md`에 남았다. 판단 엔진 전담 전문가는 없다 |

## 적용 범위 (운영자 결정 반영)

운영자: "지금 채택한 것만 적용하고 추후 채택은 지식에 남겨". 코드에는 Jev + Mica만 남기고(LocalDecisionModelCatalog.All = [Mica]),
JevK5·Gemma-판단 프롬프트, `ChatTemplates` 비교 템플릿, `AgentLoopTests`의 템플릿 훅은 뺐다. 후보·레시피·수치는
`harness/knowledge/_shared/ondevice-model-candidates.md`(정원 1.15.2 → 1.15.3). 판단 테스트 38/38 통과.

## 다음 단계 제안

- 판단 엔진을 에이전트 루프에 연결(라우팅·명령 안전·승인 판정 순), 로컬 엔진은 하한 0.8, Jev와 병행 로그로 일치율 수집.
- T4G/T7G: 프롬프트에서 "터미널" vs "창" 구분과 막연한 중계 요청의 `send_to_terminal` 유도 — 세 모델 공통 실패라 프롬프트 과제.
- E4B QAT를 `LlmModelCatalog`에 후보로 추가할지 운영자 결정(이번 작업에서는 카탈로그를 바꾸지 않았다).
- 한국어 반어·조건부 승인 문항을 늘려 38 → 60문항으로 보정을 다시 잰다.
