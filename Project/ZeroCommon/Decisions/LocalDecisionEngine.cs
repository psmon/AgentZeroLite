using System.Diagnostics;
using System.Text;
using Agent.Common.Llm;
using LLama;
using LLama.Common;
using LLama.Native;

namespace Agent.Common.Decisions;

/// <summary>
/// An open-weight judgement engine on this machine: one llama.cpp forward pass over the
/// <see cref="DecisionPrompt"/>, the next-token logits read at the option labels, softmaxed at the
/// model's temperature. Windows only — the bundled llama.cpp natives are (as for the local LLM).
///
/// <para><b>One model per process</b>, loaded on first use and kept (like the voice engines): a judgement is a
/// sub-second call, and reloading a 2.5 GB file per question would make it a 5-second one. Asking for a
/// different model frees the previous one. Calls are serialized — there is one context.</para>
/// </summary>
public sealed class LocalDecisionEngine : IDecisionEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Loaded? _loaded;

    private sealed record Loaded(
        string Path, LLamaWeights Weights, LLamaContext Context, string Device, long LoadMs) : IDisposable
    {
        private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);

        /// <summary>The label's token id, or -1 when it is not one token (it then counts as unseen).</summary>
        public int Token(string label)
        {
            if (_labels.TryGetValue(label, out var id)) return id;
            var t = Weights.Tokenize(label, false, false, Encoding.UTF8);
            return _labels[label] = t.Length == 1 ? (int)t[0] : -1;
        }

        public void Dispose()
        {
            Context.Dispose();
            Weights.Dispose();
        }
    }

    private readonly LocalDecisionModel _model;
    private readonly DecisionSettings _settings;

    public LocalDecisionEngine(DecisionSettings settings)
    {
        _settings = settings;
        _model = LocalDecisionModelCatalog.FindById(settings.LocalModelId);
    }

    public LocalDecisionModel Model => _model;

    public string Name => $"{DecisionEngineKinds.Local}:{_model.Id}";

    /// <summary>Where the loaded model runs and how long its load took, or null before the first call.</summary>
    public static string? LoadedSummary =>
        _loaded is { } l ? $"{System.IO.Path.GetFileName(l.Path)} on {l.Device}, loaded in {l.LoadMs} ms" : null;

    public async Task<Decision> ChooseAsync(string state, string question, IReadOnlyList<DecisionOption> options, CancellationToken ct)
    {
        if (DecisionEngineExtensions.Trivial(options, Name) is { } trivial) return trivial;
        if (options.Count > DecisionPrompt.MaxOptions)
            return Decision.Failed($"{options.Count} options — a local judgement takes at most {DecisionPrompt.MaxOptions}", 0, Name);
        if (!OperatingSystem.IsWindows())
            return Decision.Failed("the on-device decision engine runs on Windows only in this build — use Jev", 0, Name);
        if (!LocalDecisionModelCatalog.IsAvailable(_model))
            return Decision.Failed($"{_model.DisplayName} is not downloaded — Settings → Decision AI → Download", 0, Name);

        await Gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() => Judge(state, question, options, ct), ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLogger.LogError("[Decision] local judgement failed", ex);
            return Decision.Failed($"local engine failed: {ex.Message}", 0, Name);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<DecisionCheck> CheckAsync(CancellationToken ct)
    {
        var d = await this.YesNoAsync(
            "AgentZero is checking that its on-device decision engine works. The sky is blue on a clear day.",
            "Is the sky blue on a clear day?", ct);
        if (!d.Ok) return new DecisionCheck(false, d.Message);
        return new DecisionCheck(d.Choice == "true",
            $"{(d.Choice == "true" ? "✓" : "✗ answered wrongly:")} {_model.Id} · {d.ElapsedMs} ms · P(true) " +
            $"{d.Probabilities.GetValueOrDefault("true"):0.00} · {LoadedSummary}");
    }

    private Decision Judge(string state, string question, IReadOnlyList<DecisionOption> options, CancellationToken ct)
    {
        var loaded = EnsureLoaded();
        var sw = Stopwatch.StartNew();

        var (prompt, labels) = DecisionPrompt.Render(_model.Family, state, question, options);
        var tokens = loaded.Weights.Tokenize(prompt, true, true, Encoding.UTF8);
        var ctxSize = (int)loaded.Context.ContextSize;
        if (tokens.Length >= ctxSize)
            return Decision.Failed($"the question is {tokens.Length} tokens; the decision context holds {ctxSize}", sw.ElapsedMilliseconds, Name);

        loaded.Context.NativeHandle.MemoryClear(true);
        var batchSize = (int)loaded.Context.BatchSize;
        var batch = new LLamaBatch();
        float[]? logits = null;
        for (var start = 0; start < tokens.Length; start += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            batch.Clear();
            var end = Math.Min(tokens.Length, start + batchSize);
            for (var i = start; i < end; i++)
                batch.Add(tokens[i], i, LLamaSeqId.Zero, i == tokens.Length - 1);
            var r = loaded.Context.Decode(batch);
            if (r != DecodeResult.Ok) return Decision.Failed($"llama_decode: {r}", sw.ElapsedMilliseconds, Name);
            if (end == tokens.Length) logits = loaded.Context.NativeHandle.GetLogitsIth(batch.TokenCount - 1).ToArray();
        }

        var z = new double[options.Count];
        for (var i = 0; i < options.Count; i++)
        {
            var id = loaded.Token(labels[i]);
            z[i] = id >= 0 && id < logits!.Length ? logits[id] : double.NaN;
        }
        var p = DecisionPrompt.Softmax(z, _model.Temperature);
        sw.Stop();

        var probs = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var i = 0; i < options.Count; i++) probs[options[i].Name] = Math.Round(p[i], 4);
        var best = Array.IndexOf(p, p.Max());
        return new Decision(true, options[best].Name, Math.Round(p[best], 4), probs,
            $"{_model.Id} · {sw.ElapsedMilliseconds} ms · {tokens.Length} tokens · {loaded.Device}",
            sw.ElapsedMilliseconds, Name);
    }

    private Loaded EnsureLoaded()
    {
        var path = LocalDecisionModelCatalog.PathFor(_model);
        if (_loaded is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase)) return current;
        _loaded?.Dispose();
        _loaded = null;

        var sw = Stopwatch.StartNew();
        var device = (_settings.LocalDevice ?? "auto").Trim().ToLowerInvariant();
        var hasVulkan = HasVulkanDevice();
        // Whoever loads llama.cpp first sets the environment ggml-vulkan reads once (the LLM's GPU choice).
        if (hasVulkan) LlmService.PrepareVulkanEnvironment(LlmSettingsStore.Load());
        var backend = LlamaSharpLocalLlm.EnsureNative(hasVulkan ? LocalLlmBackend.Vulkan : LocalLlmBackend.Cpu);
        var onGpu = device != "cpu" && hasVulkan && backend == LocalLlmBackend.Vulkan;

        var p = new ModelParams(path)
        {
            ContextSize = Math.Clamp(_settings.LocalContextSize, 1024u, 32768u),
            BatchSize = 512,
            UBatchSize = 512,
            GpuLayerCount = onGpu ? 999 : 0,
        };
        LLamaWeights weights;
        LLamaContext ctx;
        var where = onGpu ? "GPU (Vulkan)" : "CPU";
        try
        {
            weights = LLamaWeights.LoadFromFile(p);
            ctx = weights.CreateContext(p);
        }
        catch (Exception ex) when (onGpu)
        {
            AppLogger.Log($"[Decision] GPU load failed, using the CPU: {ex.Message}");
            p.GpuLayerCount = 0;
            p.NoKqvOffload = false;
            where = $"CPU — the GPU load failed ({ex.Message})";
            weights = LLamaWeights.LoadFromFile(p);
            ctx = weights.CreateContext(p);
        }

        sw.Stop();
        _loaded = new Loaded(path, weights, ctx, where, sw.ElapsedMilliseconds);
        AppLogger.Log($"[Decision] loaded {LoadedSummary}");
        return _loaded;
    }

    /// <summary>Frees the loaded model (Settings → a different model, or the app closing).</summary>
    public static void Release()
    {
        Gate.Wait();
        try { _loaded?.Dispose(); _loaded = null; }
        finally { Gate.Release(); }
    }

    private static bool HasVulkanDevice()
    {
        try { return VulkanDeviceEnumerator.Enumerate().Count > 0; }
        catch { return false; }
    }
}

public static class DecisionEngines
{
    /// <summary>The engine the settings name, or null when judgement is off.</summary>
    public static IDecisionEngine? Create(DecisionSettings settings, string? overrideKind = null) =>
        DecisionEngineKinds.Normalize(overrideKind ?? settings.Engine) switch
        {
            DecisionEngineKinds.Jev => new JevDecisionEngine(settings),
            DecisionEngineKinds.Local => new LocalDecisionEngine(settings),
            _ => null,
        };
}
