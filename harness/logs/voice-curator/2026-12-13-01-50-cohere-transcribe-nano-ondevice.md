---
date: 2026-12-13T01:50:00+09:00
agent: voice-curator
type: recruit
mode: execution
trigger: "음성인식 다음 영상에 소개하는거 온디바이스 영입"
---

# Cohere Transcribe 2 Nano — on-device offline STT

## 실행 요약

- 영상(성공지식백과, 2026-12-07) 설명란에서 모델 확인: Cohere Transcribe 2 / 2 Nano (Apache-2.0, 14개 언어, 한국어 포함).
- 온디바이스 후보는 Nano(450 M). k2-fsa가 sherpa-onnx용 int8 변환본을 이미 공개했지만, 런타임 지원(PR #4481)은
  2026-12-12 병합으로 마지막 릴리스(2.0.4)보다 뒤 — 앱이 고정한 1.13.8로는 못 돌린다.
- 그래서 k2-fsa `test_onnx.py`를 C#으로 이식해 앱의 ONNX Runtime 1.23.2에서 직접 실행:
  `NemoFbank`(kaldi-native-fbank + librosa mel) → 인코더 → KV 캐시 탐욕 디코더. `SttProviderNames.CohereTranscribe`,
  Avalonia Settings → Voice에 다운로드 행. 다운로드/압축 해제는 스트리밍 STT와 공용 `SherpaModelArchive`로 합침.

## 결과

- 모델 카드 기준 클립: 한국어 25.8초 → 인코더 229 ms + 디코더 716 ms, 기준 전사와 동일. 한국어 10초 → 띄어쓰기 1곳 차이
  ("에어로스미스"), 영어 10초 동일, auto 언어로도 한국어 동일, 무음 → "".
- 설치기 실제 실행: k2-fsa 릴리스에서 2분 3초에 받아 `models/offline-stt/`에 설치, `CreateStt`가 찾음.
- ZeroCommon.Tests 1745 통과(39 skip), Avalonia.Tests 201 통과. WPF 미변경.

## 평가

| 축 | 평가 |
|---|---|
| 코드 안전성 | A — 모델 파일 외 네트워크 없음, 다운로드는 기존 k2-fsa 경로, 새 네이티브 의존성 없음 |
| 아키텍처 정합성 | A — ZeroCommon에 로직, 기존 `ISpeechToText`/`PortableVoiceRuntime` 경로 재사용, 다운로더 중복 제거 |
| 테스트 가능성 | A — 특징 추출을 모델 카드 기준 전사로 고정하는 live 테스트 + 모델 없이 도는 단위 테스트 |

## 다음 단계 제안

- GUI에서 Settings → Voice → CohereTranscribe 선택 후 AgentBot 🎙로 실제 마이크 확인(운영자).
- sherpa-onnx가 #4481을 포함해 릴리스되면 `OfflineRecognizer`로 대체할지 비교 — 같은 테스트로 판정.
- (완료) 봇 음성입력(배치 경로 `CreateStt`)과 웨어러블 귀(`WearableStt`, `--stt CohereTranscribe --hear`로 검증)에도 연결.
