---
date: 2026-12-15T22:17:15Z
agent: code-coach
type: review
mode: precommit
trigger: "auto: staged diff includes *.cs"
---

# agent-one tool-error self-recovery (up to 3 tries) — auto pre-commit review

## Staged scope

```
modified: Project/AgentOne/Tools/LocalFileToolbelt.cs   (write_file missing-path → teaching envelope)
modified: Project/AgentOne/Agent/SystemPrompt.cs        (RECOVERING FROM A TOOL ERROR rule)
modified: Project/AgentOne/Agent/AgentLoopGuards.cs     (FixNudge budget = 3)
modified: Project/AgentOne/Agent/AgentLoop.cs           (failed-call repeat → 3 correction tries)
modified: Project/AgentOne.Tests/{AgentLoopTests,LocalFileToolbeltTests,DevToolsTests}.cs
```

## What was measured

gemma-4-26b on LM Studio, request "projects 하위에 웹채팅 플랫폼": the model emitted a malformed `write_file`
— the file's fields (name, version, dependencies) as arguments, no `path` — and **resent it identically** until the
run died on the repeat guard (StopReason.Repeat). It is sampling variance (the same request also produced valid JSON),
not a format difference: the big model uses the same JSON envelope as the small one. Most tool failures the operator
sees are shell/JSON quoting on Windows.

## The fix

- `write_file` with no `path` now returns a correction that NAMES the stray fields and shows the exact envelope.
- The system prompt gains a "RECOVERING FROM A TOOL ERROR" rule: read the error, change the one thing it names, retry
  at most 3 times, else stop and report plainly — with the Windows JSON/PowerShell specifics.
- A repeated call whose last result **failed when it ran** gets its own 3-try correction budget with escalating,
  error-naming nudges, instead of dying at the first repeat. A **held** call (NotRun — script not read, file absent)
  is excluded so its fast-fail (the 27× bug) is preserved.

## Lens scan

| Lens | Pass / flag | Notes |
|------|-------------|-------|
| Correctness | Pass | held calls excluded from the fix path (test); corrected calls (different signature) already run freely. |
| Loop safety | Pass | the 3-try budget is bounded and ends in StopReason.Repeat; step budget still caps the rest. |
| Tests | Pass | 940 pass; two existing repeat tests updated to the new wording, three new tests added. |

## Findings

None at Suggestion or above. Noted: this is a safety net — a model can still emit a new broken shape; the parser
(`ToolCall.Repair`) and these nudges together cover the measured cases.

## 평가

| 축 | 등급 | 근거 |
|----|------|------|
| 코드 안전성 | A | held/failed 구분, 예산 상한, 기존 fast-fail 보존 |
| 아키텍처 정합성 | A | 가드/루프/프롬프트 각자 자리에, 단일 책임 유지 |
| 테스트 가능성 | A | 재현 케이스를 단위 테스트로 고정 (3-try, 교정 성공, held 제외) |

## 다음 단계 제안

- `ao`로 같은 "웹채팅" 요청을 다시 돌려, 깨진 호출이 3회 안에 교정되는지 세션 로그로 확인 (운영자).
