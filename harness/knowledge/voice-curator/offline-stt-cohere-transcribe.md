# Offline STT — Cohere Transcribe 2 Nano on our own ONNX Runtime

Owner: voice-curator. Snapshot: 2026-12-13. Code: `Project/ZeroCommon/Voice/Offline/`,
`Project/ZeroCommon/Voice/SherpaModelArchive.cs`, tests `Project/ZeroCommon.Tests/Voice/CohereTranscribeTests.cs`.

## What and why

The operator asked to bring in the model from a YouTube video ("음성인식 오픈소스 풀림.. 한국어까지 공짜로 받아쓰는
미친 모델", 성공지식백과, 2026-12-07) as an on-device ear. The video is about **Cohere Transcribe 2** and
**Transcribe 2 Nano** (CohereLabs, 2026-12-07, Apache-2.0):

| | Transcribe 2 | Transcribe 2 Nano (adopted) |
|---|---|---|
| Parameters | 2 B | 450 M |
| Languages | 14 (ar de el en es fr it ja **ko** nl pl pt vi zh) | same |
| FLEURS avg (14 langs, CER for ko/ja/zh) | 2.99 | 4.51 |
| Korean CER (video's figure) | 2.28 % | — |
| Code-switching (SwitchLingua) | 7.05 | 14.91 |
| Non-speech hallucination (HushBench) | — | 0.61 % |

Nano is the one the model card calls "suited to on-device use". It is an encoder–decoder that reads up to 35 s at
once: **batch, not streaming** — it is a better Whisper, not a replacement for the streaming ear. No speaker
diarization, no free-form prompting.

## Runtime decision — our ORT, not sherpa-onnx

- k2-fsa publishes the export: `sherpa-onnx-cohere-transcribe-2.0-nano{,-int8}.tar.bz2` on the `asr-models` release
  (int8 516 MB archive; encoder 755 MB + decoder 200 MB + tokens.txt on disk).
- sherpa-onnx's **runtime** support for it is PR #4481, merged 2026-12-12 — after v2.0.4 (2026-12-09), the newest
  NuGet. The app pins 1.13.8; the released recognizer refuses the model (`model_type` check) and would size the GQA
  cache wrong (it derived `head_dim` from `hidden/heads`).
- The export's I/O is small and documented by k2-fsa's own `scripts/cohere_transcribe/v2/test_onnx.py` (no torch, no
  HF: kaldi-native-fbank + onnxruntime). We ported that to C# on Microsoft.ML.OnnxRuntime 1.23.2, which the app
  already ships. When a sherpa-onnx release with #4481 is adopted, `OfflineRecognizer` could replace
  `CohereTranscribeStt` — keep `CohereTranscribeTests` as the gate.

## The contract (what must not drift)

- **Features** (`NemoFbank`): 16 kHz, 25 ms frames every 10 ms, `snip_edges = false` (frames = `(n + 80) / 160`,
  reflected ends), per-frame pre-emphasis 0.97 (`x[0] -= 0.97 x[0]`), no DC removal, no dither, **periodic** Hann
  (kaldi-native-fbank's "hann" is torch's), 512-point FFT, power spectrum, librosa mel: Slaney scale + Slaney norm,
  257 FFT bins, strict `left < hz < right`, **0–7600 Hz** (`high_freq = -400` is kaldi's offset from Nyquist — the
  test script's comment says "selects Nyquist", the code says otherwise), `log(x + 2^-24)` (additive, NeMo), then
  per-feature normalisation with population variance and `+1e-5` on the deviation. Layout (1, 128, T).
- **Encoder**: one input (features) → `n_layer_cross_k`, `n_layer_cross_v`.
- **Decoder**: `tokens` (1, N) int64, `in_n_layer_self_{k,v}_cache` (layers 4, 1, kv-heads 4, max-seq, head-dim 128),
  cross K/V, `offset` (int64 scalar) → logits, new caches. Prefill the prompt, then one token per call.
- **Prompt**: `▁ <|startofcontext|> <|startoftranscript|> <|pnc|> <|verbatim|> <|lang|>` (en → ids
  13764 7 4 5 221 62). `<|unklang|>` = detect; the card says pass the language on clips under 4 s.
- **Budget**: `max(32, frames/100 × 12)`, capped by max-seq − prompt; stop at id 3 (`<|endoftext|>`).
- **Text**: drop `<|…|>` tokens, `<0xNN>` pieces are UTF-8 bytes, `▁` → space, strip one leading space.
- **Silence**: normalised features with max |x| ≤ 1 skip the decoder (sherpa's guard; digital silence measures ~0.09).
- **Long audio**: cut at the quietest 100 ms between 20 s and 30 s (the window is 35 s).

## Measured (2026-12-13, this PC, CPU, int8, IntraOp = cores/2)

| Clip (model card's tests) | Audio | Encoder | Decoder | Result |
|---|---|---|---|---|
| ko_kr-1670 | 25.8 s | 229 ms | 716 ms / 92 tok | equal to the reference |
| ko_kr-1679 | 10.0 s | 77 ms | 155 ms / 25 tok | "에어로스미스" vs reference "에어로 스미스" |
| en_us-1671 | 10.0 s | 76 ms | 215 ms / 35 tok | equal |
| ko_kr-1670, language auto | 25.8 s | | | equal (Korean detected) |

First load (two sessions) ≈ 2 s — the first test (load + the 25.8 s clip) took 2–3 s; the sessions are then held per process (`ModelResidency`'s rule).

## Not done

- No GPU path (DirectML / CUDA) — CPU is already ~27× real time on the long Korean clip.
- (done 2026-12-13) The wearable host's ear: `WearableStt` uses it when Settings → Voice says CohereTranscribe; measured through `AgentZeroWearable.exe --stt CohereTranscribe --hear` on the card's Korean clips (normalised: the raw clips are at −53 dBFS RMS and the host's −45 dBFS level gate drops them) — 10 s in 2.1 s, 25.8 s in 2.7 s, cold process incl. load, both equal to the reference.
- WPF reference build not wired (Avalonia is the product).
- Word timestamps (the model's alignment heads) are not exported by k2-fsa and not used.
