---
date: 2026-12-15T21:10:32Z
agent: code-coach
type: review
mode: precommit
trigger: "auto: staged diff includes *.cs"
---

# Cohere Transcribe 2 Nano as an on-device ear — auto pre-commit review

## Staged scope

ZeroCommon `Voice/Offline/` (model, features, recognizer), `Voice/SherpaModelArchive` (installer taken out of the
streaming downloader), provider wiring (`PortableVoiceRuntime`, `ModelResidency`, `WearableDiagnostics`), the
Settings → Voice row (Avalonia), the watch's ear (`WearableStt`, `--stt`), tests, docs. WPF untouched.
Implementation log: `harness/logs/voice-curator/2026-12-13-01-50-cohere-transcribe-nano-ondevice.md`.

## Lens scan

| Lens | Pass / flag | Notes |
|------|-------------|-------|
| .NET modern | Pass | Sessions and tensors are disposed on every path, including a failed decoder load; cancellation is checked per chunk and per token. |
| On-device model | Pass | Held once per process behind one gate; loads on first use, never downloads by itself; the decoder budget is capped by the cache length. |
| Refactor | Pass | `SherpaModelArchive` is the streaming installer's code moved as is; only the user agent and the missing-files message are now generic. |
| Privacy | Pass | Audio stays on the machine; the watch still refuses the cloud providers. |

## Findings

None at Suggestion or above, so no issue was filed. Noted: like the app's other k2-fsa models, the archive is checked
for its files, not against a hash.

## 평가

| 축 | 등급 | 근거 |
|----|------|------|
| 코드 안전성 | A | 해제·취소·실패 경로가 모두 처리됨 |
| 아키텍처 정합성 | A | 로직은 ZeroCommon, 기존 `ISpeechToText` 경로 재사용 |
| 테스트 가능성 | A | 모델 없이 도는 단위 테스트 + 모델 카드 기준 전사 테스트 |

## 다음 단계 제안

- AgentBot 🎙로 실제 마이크 확인 (운영자).
