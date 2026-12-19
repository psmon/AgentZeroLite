---
date: 2026-12-19T22:40:00+09:00
agent: engine:harness-view-publish
type: release
mode: execution
trigger: "Pages 갱신"
---

# Install page: on-device models section, published as doc-v1.71.0

## 실행 요약

The operator asked for the GitHub install page (`Home/index.html`) to present the on-device models AgentZero
supports, to show from the settings UI that they can be downloaded (from the axaml, without downloading anything),
to say where each lands and how agents outside the GUI use them, to add the music-making aids the voice/sound
models allow, to check the page on mobile, and to publish it.

Sources read (no model was downloaded):
- `Project/AgentZeroAvalonia/Views/SettingsView.axaml` — LLM, Decision AI, Voice, Models pages (labels copied as shown)
- `ZeroCommon/Llm/LlmModelCatalog.cs`, `Decisions/LocalDecisionModelCatalog.cs`, `Voice/Streaming/StreamingSttModelCatalog.cs`,
  `Voice/WhisperModelStore.cs`, `Voice/Offline/CohereTranscribeModel.cs`, `Voice/KittenTts2/KittenTts2ModelStore.cs`,
  `Voice/SuperTonicModelDownloader.cs`, `AgentZeroAvalonia/ViewModels/OnDeviceModelsViewModel.cs` — names, sizes, folders
- `AgentZeroAvalonia/Cli/DecideVerbs.cs` (`decide ask` prints one JSON object), `ZeroWearable/Program.cs`
  (`--speak/--hear/--stt/--hear-stream`, `heard:` on stdout), `installer/AgentZeroLite.iss` (`{autopf}` + lowest
  privileges → `%LOCALAPPDATA%\Programs\AgentZeroLite`), `Project/AgentOne/README.md` (local OpenAI-compatible server)

## 결과

- New section `#models` (KO/EN) + nav button: the Settings window drawn in HTML with four switchable pages; model
  cards in five groups (chat LLM, judgement, ear, voice, sound/picture) with "used by"; a path table; a command block
  for agents outside the GUI; three recipe boxes (lyrics fitted to a melody, music analysis, LLM + judgement on device).
- Claims kept to what the code supports: `agent-one decide` is Jev-only, so on-device judgement is shown as
  `-cli decide ask --engine local`; the wearable host is said to be absent from the Store edition; music aids are
  presented as recipes, not a shipped feature.
- Responsive check (Playwright, Edge): 1280 / 820 / 390 / 360 px × ko/en — no element of the section past the
  viewport (one long checkbox label found and set to wrap), all four settings pages switch.
- Commit `2cbd1d3` on main, tag `doc-v1.71.0`, `pages.yml` run 50493894714 success; the live page serves `id="models"`.

## 평가

| 축 | 등급 | 근거 |
|----|------|------|
| 워크플로우 개선도 | B | The engine's tag path ran as written in one pass; the responsive check is not part of the engine and had to be improvised. |
| Claude 스킬 활용도 | 3 | Playwright (installed) used directly instead of the `playwright-e2e` skill; `harness-view-build` not needed (no index change). |
| 하네스 성숙도 | L4 | Engine + CI path are stable; no checklist for `Home/` page edits (mobile, both languages). |

## 다음 단계 제안

- Add a "Home page edit" step to `harness-view-publish`: Playwright overflow check at 390/360 px for the changed
  section before tagging (the check used here: no element right of the viewport outside `pre`/tables).
- When a model is added to a catalog, the `#models` section and its path table need the same change — a pointer
  in `harness/knowledge/voice-curator/` would keep them from drifting.
