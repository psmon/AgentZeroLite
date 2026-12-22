# harness/knowledge — per-agent expert knowledge

This is the **sunlight layer** of the harness (per `tamer.md` metaphor).
Each `.md` here is domain expertise an agent reaches for to do its
work — *what's correct*, *why*, *how the field thinks about this*.

## Layout (since 2026-05-04)

Knowledge is owned by the agent that uses it most. Cross-cutting docs
that every agent reads sit in `_shared/`.

```
harness/knowledge/
├── _shared/
│   ├── agentzerolite-architecture.md       # project map every agent anchors against
│   ├── codebase/                           # per-area design notes moved out of CLAUDE.md (13 files; index in root CLAUDE.md)
│   ├── worktree-detection-signals.md       # which signal says what worktree a tab's agent is in (applied 2026-12-04, still observed)
│   ├── turn-checkpoints.md                 # ADE-4 turn snapshots: shadow git contract, turn boundaries, measured rules, E2E
│   └── ms-store-package-flight.md          # MS Store package flight (Insiders): group, flight, upload, testers, no SmartScreen
├── tamer/
│   ├── missions-protocol.md                 # mission file/log contract
│   ├── agent-origin-reference.md            # AgentWin lookup procedure
│   └── pdsa-cli.md                          # @webnori/pdsa improvement-loop CLI contract
├── code-coach/
│   ├── llm-prompt-conventions.md            # prompts default to English (R-1..R-5)
│   ├── wpf-xaml-resource-and-window-pitfalls.md   # 6 review-time XAML traps
│   ├── avalondock-float-redock-patterns.md  # AvalonDock 4.72 float/redock
│   ├── ondevice-tool-calling-survey.md      # Gemma 4 vs Nemotron Nano survey
│   └── cases/                               # narrative incident records
├── security-guard/
│   ├── security-surface.md                  # prompt-injection → OS-exec map
│   └── crash-dump-forensics.md              # *.stackdump / *.dmp playbook
├── test-runner/
│   ├── unit-test-policy.md                  # explicit-trigger-only rule
│   ├── dotnet-test-execution.md             # serialization, host-cleanup
│   └── gui-e2e-display.md                   # Debug GUI e2e → secondary monitor, maximized
├── test-sentinel/
│   └── voice-roundtrip-testing.md           # TTS↔STT methodology
├── music-curator/
│   ├── ast-audioset-model-serving.md        # AST model card + I/O contract
│   ├── audio-capture-pipeline.md            # mic + WASAPI loopback paths
│   ├── spectrum-sensitivity-conventions.md  # SpectrumBars normalization
│   ├── agent-band-mapping.md                # AudioSet label → performer sprite
│   └── agent-band-youtube-stage.md          # youtube.oembed / llm.classify host ops
└── voice-curator/
    ├── sherpa-onnx-integration.md           # model pair + integration contract
    ├── speaker-diarization-pipeline.md      # capture→STT+diarize→merge→render
    ├── native-inference-lifetime.md         # chunk-scoped lifetime + _noteInferGate
    └── streaming-stt-models.md              # streaming STT: model pick, serving contract, Phase 2
```

`build-doctor/` is reserved — currently has no agent-specific knowledge
file dedicated to it (its operational rules live in the agent file
itself + `harness/engine/release-build-pipeline.md`).

## Rules — what knowledge is, what it isn't

1. **Knowledge documents the contract / domain expertise.** Procedures,
   thresholds, anti-patterns, references, comparative surveys. Static
   facts a new agent of the same type would need to do its job.

2. **Knowledge does NOT carry trigger phrases.** *When* an agent
   activates is owned by `harness/agents/<name>.md` (frontmatter
   `triggers:`). *How* the workflow flows is owned by
   `harness/engine/<name>.md`. Knowledge is the **what / why** layer
   only — drop trigger tables, "Trigger on:" sections, and "type
   `xyz` to start" lines on sight.

3. **Owner = primary agent.** Multi-agent docs go under the primary
   owner; cross-references for secondary readers stay as inline links.
   Genuinely cross-cutting docs (architecture map) go to `_shared/`.

4. **Don't move docs casually.** `git mv` preserves history; if you do
   move, fix every backlink in `agents/`, `engine/`, the skills under
   `.claude/skills/`, and `harness/first-world.md` (the harness-internal
   welcome pointer).

5. **`CLAUDE.md` is an index, not a store.** It is loaded into every session, so findings about the code go to
   `_shared/codebase/<area>.md` (or the owner's folder); `CLAUDE.md` gets at most a one-line rule. Keep it under ~15 KB.

6. **The viewer reads recursively.** `harness/knowledge/**/*.md` is
   scanned by `Home/harness-view/scripts/build-indexes.js`, so new
   subdirectories don't need any indexer change — they show up in the
   Knowledge → Expert tree automatically.

## When to add a new file vs extend an existing one

- **New file** — a topic that's its own bounded domain (a new pitfall
  set, a new comparative survey, a new policy with its own override
  protocol).
- **Extend existing** — a new pitfall in an established collection,
  another rule appended to a policy, a new case under
  `code-coach/cases/`.

## Cross-references checklist

When you add or rename a knowledge file, update:

- [ ] Primary owner agent file (`harness/agents/<name>.md` "Owned
      convention sets" or similar section)
- [ ] Any engine that references it
      (`harness/engine/<name>.md` "Cross-references")
- [ ] Other knowledge files with cross-refs
- [ ] `harness/first-world.md` welcome pointer if the addition is
      load-bearing enough to surface there
- [ ] Memory files under `~/.claude/projects/.../memory/` if the
      knowledge enforces a binding rule

The viewer indexes refresh automatically on the next build.
