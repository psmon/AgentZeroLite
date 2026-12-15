---
date: 2026-12-15T21:09:49Z
agent: code-coach
type: review
mode: precommit
trigger: "auto: staged diff includes *.cs"
---

# agent-one settings screen probes with the key on screen — auto pre-commit review

## Staged scope

```
modified:   Project/AgentOne/Services/{AgentConfig,ApiKey}.cs
modified:   Project/AgentOne/Llm/Decision/JevClient.cs
modified:   Project/AgentOne/Tui/{ConfigTuiModel,ConfigTuiViewModel,ChatTuiModel,ChatTuiViewModel,InputViewport}.cs
modified:   Project/AgentOne.Tests/{ConfigTuiModelTests,ChatTuiTests}.cs
```

## What was wrong

A key typed on the settings screen waits in `_pendingKeys` until `s`. The model listing and the `t` test
resolved the key from `credentials.json`, so a new reasoning endpoint with its right key on screen was asked with
the previous endpoint's key: 401, and an advice line naming `$OPENAI_API_KEY`. Reproduced on the released v0.6.1
in a real pseudo-console; the same steps list the models with this change.

The first suspect was wrong and is recorded so it is not chased again: a paste **does** reach the screen on a
Windows console (it arrives as key presses). The `PasteEvent` handlers cover terminals that report a paste as its
own event.

## Lens scan

| Lens | Pass / flag | Notes |
|------|-------------|-------|
| .NET modern | Pass | `UnsavedKeys` is `[JsonIgnore]` with a private setter: it cannot reach `config.json`. No new serialized type, so nothing for the AOT JSON contexts. |
| Secrets | Pass | The typed key lives in memory only until `s`; messages name its source, never its value. The reasoning key is not handed to the everyday model's probe (test). |
| Behaviour | Pass | With no typed key `ProbeTarget` is the same object as before (existing test kept). |

## Findings

None at Suggestion or above, so no issue was filed.

## 평가

| 축 | 등급 | 근거 |
|----|------|------|
| 코드 안전성 | A | 키는 저장 전까지 메모리에만 있고 설정 파일로 나가지 않음 |
| 아키텍처 정합성 | A | 키 결정은 그대로 `ApiKey.Resolve` 한 곳 |
| 테스트 가능성 | B | 937개 통과, 목록 조회는 실제 콘솔로 확인. `PasteEvent` 배선은 모델 단위 테스트만 있음 |

## 다음 단계 제안

- Native AOT publish was not checked here (no C++ linker in this shell); the release workflow covers it.
- The npm release still has the bug until the next `agent-one-v*` tag.
