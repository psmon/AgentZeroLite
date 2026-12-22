# Decision AI

> Moved verbatim from the root `CLAUDE.md` on 2026-12-22, which now keeps only the rules and an index.
> New findings on this subject go here, not into `CLAUDE.md`.

### Decision AI — a judgement engine beside the chat model (2026-12-11)

ZeroCommon `Decisions/` + Avalonia Settings → **Decision AI** + `-cli decide status|import-key|set-key|set|test|ask|bench|download`
(headless, no GUI). A *System One* engine: handed a state, a question and ≤ 16 options, it returns one option, a
confidence and the whole distribution (`IDecisionEngine.ChooseAsync` → `Decision`, agent-one's shape repeated, not
shared — agent-one references nothing here). Its own store, `decision-settings.json` (`DecisionSettingsStore`, key
sealed like the LLM keys; `$TYPESAFE_API_KEY` as fallback), kept off the LLM page on purpose: the chat model talks,
this one judges. Engines: **Jev** (`JevDecisionEngine`, TypeSafe's `/v1/systemone`, ported from agent-one's
`JevClient`; `import-key` copies agent-one's `jevApiKey` from `~/.agent-one/credentials.json`, never prints it) and
**on-device** (`LocalDecisionEngine`: one llama.cpp forward pass, logits at the option labels, softmax at the model's
temperature). **Only what was adopted is in the code** (operator, 2026-12-11): the catalog holds **Mica v0.5 4B** alone
(Qwen 3.5, Apache-2.0, Korean listed; Mica's own prompt from `akivet/Mica` `native.py`, pinned by `DecisionPromptTests`;
T = 1.0) and a stored id that is no longer offered reads as Mica. Measured on the 38 cases (28 Korean): Jev 38/38, Mica
37/38 (Brier 0.04) — at a floor of **0.8** Mica acts like Jev at 0.6 (no wrong action), so use 0.8 with a local engine;
it misses Korean sarcasm in an approval. Candidates measured and not adopted — JevK5 4B, Gemma 4 E4B as judge (wrong
at 0.98–1.00, no floor screens it), the chat models Gemma 4 E4B QAT and Nemotron 3 Nano 4B — are knowledge, with
their recipes and figures: `harness/knowledge/_shared/ondevice-model-candidates.md`. One local model per process,
loaded on first use, calls serialized. `DecisionBenchmark` is the fixed ko/en case set (`bench` compares local engines
with Jev; `--json` reports per-case `results`). Research and measurements: `Docs/agent-ondevice/README.md`. Not yet
wired into the agent loop — that is the next step, behind the confidence floor.

**Gemma 4's turn markers are `<|turn>` / `<turn|>`** (one special token each, from its GGUF chat template);
Gemma 2/3's `<start_of_turn>` is **seven plain-text tokens** in Gemma 4's vocabulary (measured).
`Llm/Tools/ChatTemplates.Gemma` (the bot's local AI mode) still sends the old ones, and stays: with the template swapped
(E4B old / new markers, Nemotron 3 Nano 4B on ChatML) the GBNF tool-loop suite gave identical results — the same two
failures (T4G picks `os_list_windows` over `list_terminals`, T7G makes no call), which are therefore the prompt's.
