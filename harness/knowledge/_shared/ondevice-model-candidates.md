# 온디바이스 모델 — 추후 채택 후보 (2026-12-11 측정)

2026-12-11 온디바이스 영입 검토(`Docs/agent-ondevice/README.md`, 로그 `harness/logs/tamer/2026-12-11-09-10-ondevice-jev-adoption.md`)에서
**채택한 것만 코드에 들어갔다**: Decision AI 설정(Jev 호스팅 + 온디바이스 **Mica v0.5 4B**). 아래는 측정했지만 채택하지 않은 후보와,
다시 영입할 때 필요한 레시피·수치다. 코드는 지웠으므로 이 문서가 유일한 기록이다.

측정 기기: Ryzen AI MAX+ 395 / Radeon 8060S (Vulkan) / 96 GB — "소형 노트북"보다 강하므로 소형 노트북 판단은 파일 크기와
**CPU 4스레드** 수치로 한다. llama.cpp는 LLamaSharp 0.26.0 ABI 자체 빌드.

## 1. 채팅 모델 후보 (`LlmModelCatalog`에 아직 없음)

| 후보 | 파일 | 로드 | GPU | CPU 4스레드 | 판정 / 영입 조건 |
|---|---|---|---|---|---|
| 현재: Gemma 4 E4B UD-Q4_K_XL | 5.1 GB | 2.4–2.6 s | 45–48 tok/s | 12.7 tok/s | 기준 |
| **Gemma 4 E4B QAT UD-Q4_K_XL** (`unsloth/gemma-4-E4B-it-qat-GGUF`, `gemma-4-E4B-it-qat-UD-Q4_K_XL.gguf`, 4,215,695,776 B) | 4.2 GB | 2.2–2.4 s | **56 tok/s** | **17.2 tok/s** | **1순위 후보.** 구조 동일(`gemma4`), Unsloth 측정 BF16 top-1 일치 98.5%. 영입 = 카탈로그 항목 하나 추가 + 기본값 전환 결정. 도구 루프 스위트(D/E)는 아직 안 돌림 |
| NVIDIA Nemotron 3 Nano 4B Q4_K_M (`nvidia/NVIDIA-Nemotron-3-Nano-4B-GGUF`, 2,837,072,864 B) | 2.8 GB | 1.8 s | 51 tok/s | 12.0 tok/s | 영어·경량 대안. `nemotron_h`(Mamba-2 하이브리드) 로드 확인, NVIDIA Open Model License(상용 가능). 한국어 답이 일반론 → 한국어 기본으로는 부적합 |
| Gemma 4 12B QAT UD-Q4_K_XL | 6.7 GB | — | — | — | 미측정. MMLU-Pro 77.2 / Tau2 69.0. 소형 노트북 기본값으로는 무거움 |

**Nemotron 3 Nano 4B 영입 시 필요한 템플릿** — ChatML, `<|im_start|>`가 1토큰, 생각 끄기:
`<|im_start|>user\n{0}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n`, 이어쓰기는 앞에 `\n`, anti-prompt `<|im_end|>`·`<|endoftext|>`.

## 2. Gemma 4 대화 마커 — 바꾸지 않음 (근거 기록)

Gemma 4 GGUF의 정식 마커는 `<|turn>user\n…<turn|>\n<|turn>model\n`(각 1토큰). `ChatTemplates.Gemma`는 Gemma 2/3의
`<start_of_turn>`(Gemma 4 어휘에서 평문 7토큰)을 보낸다. **GBNF 도구 루프 스위트에서 두 마커의 결과가 한 문항도 다르지 않아** 유지.

| 구성 (CPU, GBNF, AgentLoopTests Gemma 경로) | 통과 | T4G "터미널 목록"→`list_terminals` | T7G 막연한 중계→`send_to_terminal` |
|---|---|---|---|
| E4B + `<start_of_turn>` (현재) | 파서 6, T0, T0Native, T1G, T2G, T3G, T5G, T6G | 0/5 (`os_list_windows`) | 0/3 (호출 없음) |
| E4B + `<\|turn>` | 같음 | 0/5 | 0/3 |
| Nemotron 3 Nano 4B + ChatML | 같음 | 0/5 | 0/3 |

- 턴당 92–120 s(CPU). 세 구성 동일 → T4G/T7G 실패는 **프롬프트 과제**(터미널 vs 창 구분, 막연한 중계 유도)이지 모델이 아니다.
- 다시 재려면: `AgentLoopTests`에 `ChatTemplates`를 환경 변수로 고르는 훅(측정 때 `AGENTLOOP_TEMPLATE`)을 다시 넣고 `GEMMA_MODEL_PATH`로
  모델을 바꿔 `--filter "FullyQualifiedName~AgentLoopTests&Name!~nemotron"`(구성당 약 29분).
- 바꿀 근거가 생기는 곳: GBNF 없이 자유 생성하는 경로(외부 모드나 네이티브 도구 호출) 측정.

## 3. 판단(Decision) 모델 후보 — 채택: Mica / 비채택: 아래

38문항(한국어 28) 결과, GPU:

| 엔진 | 정답 | 한국어 | Brier | 틀린 답의 확신도 | 하한 0.8에서 행동/오답/넘김 |
|---|---|---|---|---|---|
| Jev (호스팅) | 38/38 | 28/28 | 0.02 | — | 35 / 0 / 3 |
| **Mica v0.5 4B (채택)** | 37/38 | 27/28 | 0.04 | 0.80 | 36 / 0 / 2 |
| JevK5 4B v0.3 | 36/38 | 26/28 | 0.06 | 0.57, 0.61 | 31 / 0 / 7 |
| Gemma 4 E4B를 판단에 | 36/38 | 27/28 | 0.12 | 0.98, 1.00 | 37 / **2** / 1 |

### JevK5 4B v0.3 — 2순위 (재영입 레시피)
- `https://huggingface.co/alibiserikbay/JevK5-GGUF/resolve/main/jevk5-4b-v0.3-Q4_K_M.gguf`, 2,708,804,000 B, Apache-2.0,
  작성자 "영어 전용". 원본 코드 `allebee/jevk5` `prompt.py`·`gguf.py`.
- 프롬프트(Qwen 3.5 ChatML + 빈 think):
  `<|im_start|>system\n{SYS}<|im_end|>\n<|im_start|>user\n{payload}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n`
- SYS = `Apply the supplied criterion to the supplied evidence. Choose exactly one listed option. Respond with only its uppercase letter, with no explanation or reasoning.`
- payload = Python `json.dumps({"evidence": state, "criterion": question, "options": [{"letter": "A", "description": "<id>: <text>"}, …]}, ensure_ascii=False)` —
  기본 구분자(`", "`, `": "`), 비ASCII 유지, 제어문자 `\uXXXX`.
- 읽기: 다음 토큰 로짓을 A–P에서, `softmax(z / 1.22)`, 없는 글자는 최솟값 − 2.
- 영입 조건: 틀릴 때 확신도가 낮다는 장점(모르는 걸 안다)이 필요한 곳 — 예: 하한 0.7로 넘김을 많이 허용하는 보수적 경로.

### Gemma 4 E4B를 판단에 재활용 — 쓰지 않음
- 채팅 모델 파일 그대로, 마커 `<|turn>system\n{SYS}<turn|>\n<|turn>user\n{payload}<turn|>\n<|turn>model\n`, T = 1.0, GPU에서 `NoKqvOffload`.
- 틀린 답 둘 다 0.98 이상 → **어떤 하한으로도 못 거른다**. 다운로드 0이라는 장점만 있다. 영입하지 않는다(재측정 기준선으로만).

### 조사만 하고 제외한 것
- Kanana-2-v-decide-3b(kakaocorp): 라이선스 §4.1(iii) 온디바이스 탑재에 별도 상용 라이선스 + 포크 llama.cpp 필요.
- Laya multilingual: GGUF 없음, 판단 벤치 0.342. Strands Decider 2B / Clef-Flash 9B / d1 2B: 한국어 근거 없음.

## 4. 다음 측정 거리
- 판단 엔진을 에이전트 루프에 연결(라우팅 → 명령 안전 → 승인), 로컬은 하한 0.8, Jev와 병행 로그로 일치율.
- 공통 약점 **한국어 반어 승인문**(로컬 3종 모두 오답) — 문항을 늘려(38 → 60) 다시 잰다. 그때까지 반어 섞인 승인은 사람 확인.
- E4B QAT 채택 결정 시 도구 루프 스위트를 QAT로 한 번 돌려 회귀 없음을 확인.
