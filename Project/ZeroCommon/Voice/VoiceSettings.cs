namespace Agent.Common.Voice;

/// <summary>
/// Stable string identifiers for STT (speech-to-text) providers. Stored as
/// strings in <see cref="VoiceSettings.SttProvider"/> so the JSON file remains
/// readable even when new providers are added.
///
/// AgentZeroLite differentiates from the AgentWin origin by exposing local
/// embedded models (Whisper.net + Gemma audio variants) alongside cloud APIs;
/// new built-in voices/STT models may be added over time.
/// </summary>
public static class SttProviderNames
{
    /// <summary>Whisper.net offline model (tiny / small / medium GGML).</summary>
    public const string WhisperLocal = "WhisperLocal";

    /// <summary>OpenAI cloud Whisper API (whisper-1).</summary>
    public const string OpenAIWhisper = "OpenAIWhisper";

    /// <summary>
    /// On-device Gemma audio variant loaded via the same self-built llama.dll
    /// runtime AgentZeroLite already ships. Active when an audio-capable GGUF
    /// is present in <c>LlmModelCatalog</c>; the local LLM must be loaded.
    /// </summary>
    public const string LocalGemma = "LocalGemma";

    /// <summary>
    /// On-device streaming recognizer (sherpa-onnx OnlineRecognizer): text appears while the person is still
    /// speaking and the utterance closes on the model's own endpoint, not on the VAD's silence hangover. The model
    /// is <see cref="VoiceSettings.StreamingSttModel"/> — see <see cref="Streaming.StreamingSttModelCatalog"/>.
    /// </summary>
    public const string SherpaStreaming = "SherpaStreaming";

    /// <summary>
    /// On-device Cohere Transcribe 2 Nano (450 M, 14 languages incl. Korean, punctuated) on the app's ONNX Runtime —
    /// batch like <see cref="WhisperLocal"/>: it hears the utterance the VAD closed, then answers. See
    /// <see cref="Offline.CohereTranscribeModel"/>.
    /// </summary>
    public const string CohereTranscribe = "CohereTranscribe";
}

/// <summary>Stable string identifiers for TTS (text-to-speech) providers.</summary>
public static class TtsProviderNames
{
    /// <summary>Voice output disabled. Default for fresh installs.</summary>
    public const string Off = "Off";

    /// <summary>Windows SAPI via System.Speech.Synthesis (offline, free).</summary>
    public const string WindowsTts = "WindowsTTS";

    /// <summary>OpenAI tts-1 cloud API.</summary>
    public const string OpenAITts = "OpenAITTS";

    /// <summary>
    /// Supertone Inc's local ONNX TTS, run natively through Microsoft.ML.OnnxRuntime
    /// (no Python / no pip). 10 builtin voices (M1..M5 / F1..F5), 31 languages
    /// incl. Korean, 44.1 kHz WAV. Models (~398 MB) are downloaded once from the
    /// Voice tab into <c>%LOCALAPPDATA%\AgentZeroLite\models\supertonic</c>.
    /// </summary>
    public const string Supertonic = "Supertonic";

    /// <summary>
    /// KittenML's KittenTTS 2 (speech LM + chatterbox-turbo decoder), multilingual incl. Korean, run on the app's own
    /// runtimes: the LM as a Q8_0 GGUF on llama.cpp (Vulkan), the decoder on CPU ONNX Runtime. Windows only; the
    /// ~3.3 GB bundle is installed from the Voice tab — see <see cref="KittenTts2.KittenTts2ModelStore"/>.
    /// </summary>
    public const string KittenTts2 = "KittenTTS2";
}

/// <summary>Values of <see cref="VoiceSettings.Kitten2Device"/>.</summary>
public static class Kitten2Devices
{
    public const string Auto = "Auto";
    public const string Gpu = "GPU";
    public const string Cpu = "CPU";
    public static readonly IReadOnlyList<string> All = [Auto, Gpu, Cpu];

    /// <summary>The stored value, or Auto for anything else.</summary>
    public static string Normalize(string? value) =>
        All.FirstOrDefault(d => string.Equals(d, value, StringComparison.OrdinalIgnoreCase)) ?? Auto;
}

/// <summary>
/// Capture sources for the Voice tab test pipeline. <c>Microphone</c> uses
/// NAudio <c>WaveInEvent</c> (the historical path Voice has always used);
/// <c>SystemLoopback</c> uses WASAPI loopback against a render endpoint —
/// added in M0024 for symmetry with the Music tab and to allow diarization
/// smoke tests against recorded meeting clips played back through the
/// speakers.
/// </summary>
public static class VoiceInputSourceNames
{
    public const string Microphone = "Microphone";
    public const string SystemLoopback = "SystemLoopback";
}

/// <summary>
/// Voice (STT/TTS + microphone capture) configuration. Persisted as JSON next
/// to the LLM settings — see <see cref="VoiceSettingsStore"/>. Voice prompts
/// are routed to the LLM that the user picked on the LLM tab via
/// <c>LlmGateway.OpenSession()</c>; this class therefore does NOT carry a
/// separate "voice LLM" provider — that's a deliberate split from the origin.
/// </summary>
public sealed class VoiceSettings
{
    // ── STT ──────────────────────────────────────────────────────────────
    public string SttProvider { get; set; } = SttProviderNames.WhisperLocal;

    /// <summary>Whisper GGML size: "tiny" | "small" | "medium" (WhisperLocal only).</summary>
    public string SttWhisperModel { get; set; } = "small";

    /// <summary>BCP-47 short tag or "auto". Origin defaults: auto/ko/en/ja/zh.</summary>
    public string SttLanguage { get; set; } = "auto";

    /// <summary>
    /// Try Vulkan (cross-vendor GPU) when loading Whisper.net. Falls back to
    /// CPU automatically if the Vulkan runtime/driver isn't available —
    /// purely an opt-in performance hint. CUDA is not bundled (cuBLAS DLLs
    /// are ~750 MB) so this flag never selects CUDA today.
    /// </summary>
    public bool SttUseGpu { get; set; } = false;

    /// <summary>
    /// Vulkan device index when <see cref="SttUseGpu"/> is true.
    /// <c>-1</c> = Auto (best by WMI vendor + VRAM heuristic — typical case).
    /// <c>0..N</c> = explicit physical-device index. Useful on dual-GPU
    /// systems (laptop dGPU+iGPU, multi-card workstations) when the auto
    /// pick lands on the wrong adapter.
    /// </summary>
    public int SttGpuDeviceIndex { get; set; } = -1;

    /// <summary>OpenAIWhisper provider API key. Stored even when another provider is active.</summary>
    public string SttOpenAIApiKey { get; set; } = "";

    /// <summary>
    /// Catalog id of the audio-capable local Gemma GGUF when LocalGemma is the
    /// active provider. Empty until the user picks one — the model list is
    /// derived at runtime from <c>LlmModelCatalog</c> entries flagged as audio.
    /// </summary>
    public string SttLocalGemmaModelId { get; set; } = "";

    /// <summary>Catalog id of the streaming model when <see cref="SttProviderNames.SherpaStreaming"/> is active.</summary>
    public string StreamingSttModel { get; set; } = Streaming.StreamingSttModelCatalog.Default.Id;

    /// <summary>
    /// Silence (ms) after speech that closes a streaming utterance and sends it on. Lower answers sooner and
    /// cuts a thinking pause in two; clamped 300–3000 by <see cref="ResolveStreamingEndpointMs"/>.
    /// </summary>
    public int StreamingEndpointMs { get; set; } = 800;

    public int ResolveStreamingEndpointMs() => Math.Clamp(StreamingEndpointMs, 300, 3000);

    // ── TTS ──────────────────────────────────────────────────────────────
    public string TtsProvider { get; set; } = TtsProviderNames.Off;

    /// <summary>Provider-specific voice id (e.g. "Microsoft Heami" / "alloy").</summary>
    public string TtsVoice { get; set; } = "";

    /// <summary>OpenAITTS provider API key. Stored even when another provider is active.</summary>
    public string TtsOpenAIApiKey { get; set; } = "";

    // ── Supertonic (native on-device ONNX — no Python) ───────────────────

    /// <summary>
    /// Override directory holding the Supertonic ONNX bundle. Empty → the
    /// convention path <see cref="SuperTonicModelStore.DefaultModelDirectory"/>
    /// (<c>%LOCALAPPDATA%\AgentZeroLite\models\supertonic</c>).
    /// </summary>
    public string SupertonicModelDir { get; set; } = "";

    /// <summary>Builtin voice id (M1..M5 / F1..F5). Default F1.</summary>
    public string SupertonicVoice { get; set; } = "F1";

    /// <summary>ONNX denoising steps, 5..12 (default 8 per Supertone model card).</summary>
    public int SupertonicSteps { get; set; } = 8;

    /// <summary>
    /// BCP-47 short tag. Unsupported tags auto-coerce to <c>"na"</c>
    /// (script auto-detect). Korean = <c>"ko"</c>.
    /// </summary>
    public string SupertonicLanguage { get; set; } = "ko";

    /// <summary>Speech speed factor, 0.7..2.0 (default 1.05 per reference).</summary>
    public float SupertonicSpeed { get; set; } = 1.05f;

    // ── KittenTTS 2 (on-device, multilingual; LM on llama.cpp Vulkan, decoder on ONNX) ──

    /// <summary>Voice from the installed bundle's manifest (Bruno, Bella, KoreanNewsAnchor…).</summary>
    public string Kitten2Voice { get; set; } = KittenTts2.KittenTts2ModelStore.DefaultVoice;

    /// <summary>
    /// The language answers are written in when KittenTTS 2 speaks them (the wearable brain answers in it). The model
    /// itself reads any of its languages; this only steers what it is given.
    /// </summary>
    public string Kitten2Language { get; set; } = "ko";

    /// <summary>Override for the bundle folder. Empty → <see cref="KittenTts2.KittenTts2ModelStore.DefaultDirectory"/>.</summary>
    public string Kitten2ModelDir { get; set; } = "";

    /// <summary>
    /// Where the speech LM runs: <see cref="Kitten2Devices.Auto"/> (the GPU when a Vulkan device exists, else the
    /// CPU), <see cref="Kitten2Devices.Gpu"/> or <see cref="Kitten2Devices.Cpu"/> — for a machine with no usable GPU,
    /// or a GPU the local LLM needs. The decoder always runs on the CPU.
    /// </summary>
    public string Kitten2Device { get; set; } = Kitten2Devices.Auto;

    // ── Capture / VAD ────────────────────────────────────────────────────

    /// <summary>
    /// Where audio comes from for the Voice test (M0024). One of
    /// <see cref="VoiceInputSourceNames"/>. Defaults to Microphone so
    /// every pre-M0024 install keeps working without a settings migration.
    /// </summary>
    public string InputSource { get; set; } = VoiceInputSourceNames.Microphone;

    /// <summary>NAudio device index serialised as string. Empty → system default mic.</summary>
    public string InputDeviceId { get; set; } = "";

    /// <summary>
    /// MMDevice render-endpoint ID used when <see cref="InputSource"/> is
    /// <c>SystemLoopback</c>. Empty → current Windows default playback
    /// device. Reuses the same MMDevice ID format the Music tab persists.
    /// </summary>
    public string LoopbackDeviceId { get; set; } = "";

    /// <summary>
    /// Amplitude threshold (0–100) below which audio is treated as silence.
    /// The Voice Test slider exposes the inverse ("sensitivity"): UI 100 →
    /// stored 0, UI 0 → stored 100. Origin proven default is 25.
    /// </summary>
    public int VadThreshold { get; set; } = 25;

    /// <summary>
    /// VAD calibration curve. Three accepted tokens:
    /// <list type="bullet">
    ///   <item><c>"Strict"</c> (default) — reproduces the origin-proven
    ///   personal-mic tuning byte-for-byte.</item>
    ///   <item><c>"Loose"</c> — scales the threshold down and lengthens
    ///   the hangover for lecture-style audio (distant speaker, ambient
    ///   noise, longer pauses).</item>
    ///   <item><c>"Auto"</c> — context-aware: AgentBot AiMode and the
    ///   voice-note plugin resolve to Loose, ChatMode / Key resolve to
    ///   Strict. Routed via
    ///   <see cref="VoiceSensitivityProfile.ResolveAuto"/>.</item>
    /// </list>
    /// Stored as a string so the JSON file stays readable when new
    /// profiles are added — the runtime falls back to Strict on unknown
    /// values rather than silently switching the user's curve.
    /// </summary>
    public string SensitivityProfile { get; set; } = "Strict";

    /// <summary>true = VAD auto-segment by silence, false = manual START/STOP.</summary>
    public bool VoiceTestAutoMode { get; set; } = true;

    /// <summary>
    /// Cap on the LLM response length when the Voice Test pipeline is the caller.
    /// Voice replies need to be short — TTS playback time scales linearly with
    /// token count, so a 1024-token answer is 30~60 s of speech the user must
    /// sit through (and wait for) before they can interrupt naturally.
    /// 128 tokens ≈ 5~10 s TTS, the sweet spot for QA cycles.
    ///
    /// Applies to <c>External</c> LLM only — for <c>Local</c>, <c>LlmService</c>
    /// is loaded with a global <c>MaxTokens</c> at model-load time and there's
    /// no per-call override path, so this knob is silently ignored. The Voice
    /// tab surfaces that asymmetry in the field's tooltip.
    /// </summary>
    public int LlmMaxTokens { get; set; } = 128;

    // ── Mic mute + volume (user convenience + clean test-mode prerequisite) ──

    /// <summary>
    /// Persisted soft-mute state for AskBot's mic. Applied on every mic-on
    /// transition so a user who toggled mute (e.g. for a clean virtual-voice
    /// test session) doesn't lose the state across app restarts.
    /// Soft-mute = NAudio capture stays alive so the level meter still moves,
    /// but VAD / FrameAvailable / pipeline stay frozen.
    /// </summary>
    public bool MicMuted { get; set; } = false;

    /// <summary>
    /// Persisted target for the system input device's master volume, 0–100.
    /// -1 = "leave Windows alone" (default — first launch doesn't override
    /// the user's existing system level). Any 0–100 value gets applied
    /// to the default capture endpoint via WASAPI on mic-on.
    /// </summary>
    public int MicVolumePercent { get; set; } = -1;

    // ── Stream pipeline (P1+) ─────────────────────────────────────────────

    /// <summary>
    /// Opt-in flag for the new Akka.Streams-based voice pipeline
    /// (VoiceStreamActor + INPUT graph). Default false — existing batch
    /// path stays primary until P3 lands and the new path proves itself
    /// across restart-on-failure / barge-in scenarios. Voice settings UI
    /// surfaces this as an "Experimental: streaming pipeline" toggle.
    /// </summary>
    public bool UseStreamPipeline { get; set; } = false;

    /// <summary>STT pool size for the streaming pipeline (default 1).</summary>
    public int StreamSttParallelism { get; set; } = 1;
}
