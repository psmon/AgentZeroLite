// ───────────────────────────────────────────────────────────
// Cohere Transcribe 2 Nano — the parts that need no model (prompt language, token decoding, chunking, features),
// and a live pass over the reference clips the model ships with when it is installed (Settings → Voice → Download)
// or AGENTZERO_COHERE_MODEL_DIR names an unpacked sherpa-onnx-cohere-transcribe-2.0-nano(-int8) folder.
// ───────────────────────────────────────────────────────────

using Agent.Common.Voice;
using Agent.Common.Voice.Offline;
using Xunit.Abstractions;

namespace ZeroCommon.Tests.Voice;

public sealed class CohereTranscribeTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("ko", "ko")]
    [InlineData("ko-KR", "ko")]
    [InlineData("EN", "en")]
    [InlineData("zh_CN", "zh")]
    [InlineData("auto", "unklang")]
    [InlineData("", "unklang")]
    [InlineData(null, "unklang")]
    [InlineData("ru", "unklang")] // not one of the fourteen: let the model detect
    public void Prompt_language_is_a_supported_code_or_detect(string? setting, string expected)
        => Assert.Equal(expected, CohereTranscribeModel.PromptLanguage(setting));

    [Fact]
    public void Decoding_drops_control_tokens_joins_byte_fallback_and_turns_the_marker_into_spaces()
    {
        // "▁안녕" "<0xED><0x95><0x98>" = "하" as three UTF-8 bytes, then a control token and "▁world".
        string[] vocab = ["<unk>", "<|endoftext|>", "▁안녕", "<0xED>", "<0x95>", "<0x98>", "<|ko|>", "▁world", "."];
        var text = CohereTranscribeStt.DecodeIds([6, 2, 3, 4, 5, 7, 8], vocab);
        Assert.Equal("안녕하 world.", text);
    }

    [Fact]
    public void A_clip_over_thirty_seconds_is_cut_at_its_quietest_point()
    {
        const int rate = NemoFbank.SampleRate;
        var samples = new float[70 * rate];
        var random = new Random(1);
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)(random.NextDouble() - 0.5);
        // Quiet gaps at 24 s and, in the second piece, at 24 + 22 = 46 s.
        foreach (var gap in new[] { 24, 46 })
            Array.Clear(samples, gap * rate, rate / 5);

        var chunks = CohereTranscribeStt.Chunks(samples).ToList();
        foreach (var c in chunks) output.WriteLine($"{c.Start / (double)rate:0.00}s +{c.Length / (double)rate:0.00}s");

        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 30 * rate));
        Assert.Equal(samples.Length, chunks.Sum(c => c.Length));
        Assert.InRange(chunks[1].Start / (double)rate, 24.0, 24.2);
        Assert.InRange(chunks[2].Start / (double)rate, 46.0, 46.2);
    }

    [Fact]
    public void A_short_clip_is_one_chunk()
        => Assert.Equal([(0, 16000)], CohereTranscribeStt.Chunks(new float[16000]));

    [Fact]
    public void Features_are_128_bins_every_10_ms_and_silence_reads_as_no_signal()
    {
        var silence = new float[NemoFbank.SampleRate];
        var feats = NemoFbank.Compute(silence, out var frames);
        Assert.Equal(100, frames); // (16000 + 80) / 160
        Assert.Equal(128 * 100, feats.Length);
        Assert.False(NemoFbank.HasSignal(feats));

        var tone = new float[NemoFbank.SampleRate];
        for (int i = 0; i < tone.Length; i++)
            tone[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / NemoFbank.SampleRate) * (i < tone.Length / 2 ? 1 : 0));
        Assert.True(NemoFbank.HasSignal(NemoFbank.Compute(tone, out _)));
    }

    // Reference transcripts from CohereLabs/cohere-transcribe-2.0-nano tests/samples.json (verbatim mode).
    public static TheoryData<string, string, string> ReferenceClips() => new()
    {
        { "ko_kr-1679__row_000071", "ko", "에어로 스미스는 투어 콘서트에 남아 있는 공연들을 취소했다." },
        { "ko_kr-1670__row_000138", "ko", "미국 지질조사국 천문지질학팀 및 아리조나주 플래그스태프의 노던 아리조나 대학 소속인 글렌 쿠싱은 이러한 열적 거동은 일정한 온도를 유지하는 지구의 큰 동굴만큼 안정적이지는 않지만 지표면의 깊은 구멍에 일치한다고 말했습니다." },
        { "en_us-1671__row_000110", "en", "Congress began funding the Obscenity Initiative in fiscal 2005 and specified that the FBI must devote 10 agents to adult pornography." },
    };

    private static string? ModelDirectory()
    {
        var env = Environment.GetEnvironmentVariable("AGENTZERO_COHERE_MODEL_DIR");
        if (!string.IsNullOrWhiteSpace(env) && CohereTranscribeModel.FindFiles(env) is not null) return env;
        return CohereTranscribeModel.IsInstalled ? CohereTranscribeModel.ModelDirectory : null;
    }

    [Theory]
    [MemberData(nameof(ReferenceClips))]
    public async Task Reference_clip_matches_the_model_cards_transcript(string clip, string language, string expected)
    {
        var dir = ModelDirectory();
        var wav = dir is null ? null : Path.Combine(dir, "test_wavs", clip + ".wav");
        if (wav is null || !File.Exists(wav))
        {
            output.WriteLine("skipped — Cohere Transcribe 2 Nano is not installed");
            return;
        }

        var stt = new CohereTranscribeStt(dir);
        Assert.True(await stt.EnsureReadyAsync(new Progress<string>(output.WriteLine)));
        var pcm = WavPcm.To16kMono(await File.ReadAllBytesAsync(wav));
        var text = await stt.TranscribeAsync(pcm, language);
        output.WriteLine($"expected: {expected}");
        output.WriteLine($"got:      {text}");
        output.WriteLine(stt.LastTiming);

        // k2-fsa's own check reports equality but does not gate on it: greedy argmax can flip one borderline token
        // (a comma) on kernel noise, more so in int8. A broken feature pipeline is far beyond 5 %.
        var cer = CharacterErrorRate(expected, text);
        output.WriteLine($"CER {cer:P2}");
        Assert.True(cer <= 0.05, $"CER {cer:P2}");
    }

    [Fact]
    public async Task Auto_language_finds_korean_on_a_long_clip()
    {
        var dir = ModelDirectory();
        var wav = dir is null ? null : Path.Combine(dir, "test_wavs", "ko_kr-1670__row_000138.wav");
        if (wav is null || !File.Exists(wav)) { output.WriteLine("skipped — not installed"); return; }
        var stt = new CohereTranscribeStt(dir);
        var text = await stt.TranscribeAsync(WavPcm.To16kMono(await File.ReadAllBytesAsync(wav)), "auto");
        output.WriteLine(text);
        Assert.Contains("지질조사국", text);
    }

    [Fact]
    public async Task Silence_is_answered_with_nothing()
    {
        var dir = ModelDirectory();
        if (dir is null) { output.WriteLine("skipped — not installed"); return; }
        var stt = new CohereTranscribeStt(dir);
        Assert.Equal("", await stt.TranscribeAsync(new byte[16000 * 2 * 2], "ko"));
    }

    /// <summary>
    /// The installer end to end (k2-fsa release → tar → move into place) — ~516 MB, so only when
    /// AGENTZERO_COHERE_DOWNLOAD=1. It installs into the real model folder, which is what the app's Download does.
    /// </summary>
    [Fact]
    public async Task Downloader_installs_a_model_the_recognizer_finds()
    {
        if (Environment.GetEnvironmentVariable("AGENTZERO_COHERE_DOWNLOAD") != "1")
        {
            output.WriteLine("skipped — set AGENTZERO_COHERE_DOWNLOAD=1 to download ~516 MB");
            return;
        }
        string last = "";
        var ok = await CohereTranscribeDownloader.DownloadAsync(new Progress<ModelDownloadStatus>(p =>
        {
            if (p.Caption != last) output.WriteLine($"{p.Caption} — {p.Detail}");
            last = p.Caption;
        }), CancellationToken.None);
        Assert.True(ok);
        Assert.True(CohereTranscribeModel.IsInstalled);
        Assert.NotNull(PortableVoiceRuntime.CreateStt(new VoiceSettings { SttProvider = SttProviderNames.CohereTranscribe }, out var why));
        output.WriteLine($"installed at {CohereTranscribeModel.ModelDirectory} {why}");
    }

    private static double CharacterErrorRate(string expected, string actual)
    {
        static string Norm(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
        var a = Norm(expected);
        var b = Norm(actual);
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return a.Length == 0 ? (b.Length == 0 ? 0 : 1) : d[a.Length, b.Length] / (double)a.Length;
    }
}
