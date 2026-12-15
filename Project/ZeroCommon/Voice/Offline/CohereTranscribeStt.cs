using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Agent.Common.Llm;
using Microsoft.ML.OnnxRuntime;

namespace Agent.Common.Voice.Offline;

/// <summary>
/// On-device STT with Cohere Transcribe 2 Nano (<see cref="CohereTranscribeModel"/>) on the ONNX Runtime the app
/// already ships — a port of k2-fsa's <c>scripts/cohere_transcribe/v2/test_onnx.py</c>, which is what sherpa-onnx
/// itself runs (its C++ support landed after its last release): <see cref="NemoFbank"/> features → the encoder
/// (cross-attention K/V for every decoder layer) → a greedy loop over the decoder with its self-attention cache,
/// from the prompt <c>▁ &lt;|startofcontext|&gt; &lt;|startoftranscript|&gt; &lt;|pnc|&gt; &lt;|verbatim|&gt;
/// &lt;|lang|&gt;</c> to <c>&lt;|endoftext|&gt;</c>; the ids are read back through <c>tokens.txt</c> with
/// SentencePiece's byte fallback.
///
/// <para>The model reads up to 35 s at once. A longer buffer (a voice note) is cut at the quietest 100 ms between
/// 20 s and 30 s, chunk after chunk. A clip whose features show no signal is answered "" without running the
/// decoder (sherpa-onnx's guard; its v1 model wrote whole sentences for silence).</para>
///
/// <para>The two sessions are held once per process (<c>ModelResidency</c>'s rule: load on first use, keep); this
/// object is cheap. Calls are serialized — one transcription already uses half the cores.</para>
/// </summary>
public sealed class CohereTranscribeStt : ISpeechToText
{
    private const int EndOfText = 3;
    private const int MaxChunkSamples = 30 * NemoFbank.SampleRate;
    private const int MinChunkSamples = 20 * NemoFbank.SampleRate;

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Loaded? _loaded;
    private static string? _loadedDirectory;

    private readonly string _directory;

    /// <param name="modelDirectory">Where the model is; the installed one by default (tests point elsewhere).</param>
    public CohereTranscribeStt(string? modelDirectory = null)
        => _directory = modelDirectory ?? CohereTranscribeModel.ModelDirectory;

    public string ProviderName => SttProviderNames.CohereTranscribe;

    /// <summary>Where the last call's time went (encoder vs. decoder), for the log and the bench.</summary>
    public string LastTiming { get; private set; } = "";

    /// <summary>Loads the model if it is installed. Never downloads — Settings → Voice → Download does that.</summary>
    public async Task<bool> EnsureReadyAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (_loaded is not null && _loadedDirectory == _directory) return true;
        var files = CohereTranscribeModel.FindFiles(_directory);
        if (files is null)
        {
            progress?.Report($"{CohereTranscribeModel.Label} is not installed — Settings → Voice → Download.");
            return false;
        }
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loaded is null || _loadedDirectory != _directory)
            {
                _loaded?.Dispose();
                _loaded = null;
                progress?.Report($"Loading {CohereTranscribeModel.Label}…");
                var sw = Stopwatch.StartNew();
                _loaded = await Task.Run(() => Loaded.Open(files), ct).ConfigureAwait(false);
                _loadedDirectory = _directory;
                AppLogger.Log($"[Voice] Cohere Transcribe loaded in {sw.ElapsedMilliseconds} ms | {Path.GetFileName(files.Encoder)} cache={string.Join('x', _loaded.CacheShape)}");
            }
            progress?.Report($"{CohereTranscribeModel.Label} ready (CPU).");
            return true;
        }
        finally { Gate.Release(); }
    }

    public async Task<string> TranscribeAsync(byte[] pcm16kMono, string language = "auto", CancellationToken ct = default)
    {
        if (pcm16kMono.Length < 2) return "";
        if (!await EnsureReadyAsync(null, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"{CohereTranscribeModel.Label} is not installed — Settings → Voice → Download.");

        var samples = new float[pcm16kMono.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(pcm16kMono[i * 2] | (pcm16kMono[i * 2 + 1] << 8)) / 32768f;
        return await TranscribeAsync(samples, language, ct).ConfigureAwait(false);
    }

    /// <summary>Same as the PCM overload, for float samples in [-1, 1] at 16 kHz.</summary>
    public async Task<string> TranscribeAsync(float[] samples, string language = "auto", CancellationToken ct = default)
    {
        if (!await EnsureReadyAsync(null, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"{CohereTranscribeModel.Label} is not installed — Settings → Voice → Download.");
        var lang = CohereTranscribeModel.PromptLanguage(language);

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var model = _loaded!;
                var parts = new List<string>();
                long encMs = 0, decMs = 0;
                int tokens = 0;
                foreach (var (start, length) in Chunks(samples))
                {
                    ct.ThrowIfCancellationRequested();
                    var text = model.Transcribe(samples.AsSpan(start, length), lang, ct, ref encMs, ref decMs, ref tokens);
                    if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());
                }
                LastTiming = $"audio {samples.Length / (double)NemoFbank.SampleRate:0.0}s · encoder {encMs} ms · decoder {decMs} ms / {tokens} tokens";
                // Chinese and Japanese write no spaces between sentences; the other twelve do.
                return string.Join(lang is "zh" or "ja" ? "" : " ", parts);
            }, ct).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Cuts a long clip at quiet points so no piece exceeds 30 s (the model's window is 35 s).</summary>
    internal static IEnumerable<(int Start, int Length)> Chunks(float[] samples)
    {
        int start = 0;
        while (samples.Length - start > MaxChunkSamples)
        {
            const int window = NemoFbank.SampleRate / 10;
            int best = start + MaxChunkSamples;
            double quietest = double.MaxValue;
            for (int at = start + MinChunkSamples; at + window <= start + MaxChunkSamples; at += window / 2)
            {
                double energy = 0;
                for (int i = at; i < at + window; i++) energy += samples[i] * samples[i];
                if (energy < quietest) { quietest = energy; best = at + window / 2; }
            }
            yield return (start, best - start);
            start = best;
        }
        if (samples.Length > start) yield return (start, samples.Length - start);
    }

    /// <summary>Text of decoded ids: control tokens dropped, byte-fallback pieces joined as UTF-8, ▁ as a space.</summary>
    internal static string DecodeIds(IEnumerable<int> ids, IReadOnlyList<string> idToToken)
    {
        var bytes = new List<byte>();
        foreach (var id in ids)
        {
            if (id < 0 || id >= idToToken.Count) continue;
            var token = idToToken[id];
            if (token.StartsWith("<|", StringComparison.Ordinal) && token.EndsWith("|>", StringComparison.Ordinal)) continue;
            var m = ByteToken.Match(token);
            if (m.Success) bytes.Add(Convert.ToByte(m.Groups[1].Value, 16));
            else bytes.AddRange(Encoding.UTF8.GetBytes(token));
        }
        var text = Encoding.UTF8.GetString(bytes.ToArray()).Replace('▁', ' ');
        return text.StartsWith(' ') ? text[1..] : text;
    }

    private static readonly Regex ByteToken = new(@"^<0x([0-9A-Fa-f]{2})>$", RegexOptions.Compiled);

    /// <summary>The two sessions, the vocabulary and the cache shape — one per process.</summary>
    private sealed class Loaded : IDisposable
    {
        private readonly InferenceSession _encoder;
        private readonly InferenceSession _decoder;
        private readonly string _encoderInput;
        private readonly string[] _encoderOutputs;
        private readonly string[] _decoderOutputs;
        private readonly bool _scalarOffset;
        private readonly Dictionary<string, int> _ids;
        private readonly string[] _idToToken;

        public long[] CacheShape { get; }

        private Loaded(InferenceSession encoder, InferenceSession decoder, Dictionary<string, int> ids, string[] idToToken)
        {
            _encoder = encoder;
            _decoder = decoder;
            _ids = ids;
            _idToToken = idToToken;
            _encoderInput = encoder.InputMetadata.Keys.First();
            _encoderOutputs = [.. encoder.OutputMetadata.Keys];
            _decoderOutputs = [.. decoder.OutputMetadata.Keys];
            CacheShape = [.. decoder.InputMetadata["in_n_layer_self_k_cache"].Dimensions.Select(d => d > 0 ? (long)d : 1L)];
            _scalarOffset = decoder.InputMetadata["offset"].Dimensions.Length == 0;
        }

        public static Loaded Open(CohereTranscribeFiles files)
        {
            var options = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            };
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var line in File.ReadLines(files.Tokens, Encoding.UTF8))
            {
                var cut = line.LastIndexOf(' ');
                if (cut <= 0 || !int.TryParse(line.AsSpan(cut + 1), out var id)) continue;
                ids[line[..cut]] = id;
            }
            var idToToken = new string[ids.Count == 0 ? 0 : ids.Values.Max() + 1];
            foreach (var (token, id) in ids) idToToken[id] = token;

            var encoder = new InferenceSession(files.Encoder, options);
            try { return new Loaded(encoder, new InferenceSession(files.Decoder, options), ids, idToToken); }
            catch { encoder.Dispose(); throw; }
        }

        public void Dispose()
        {
            _encoder.Dispose();
            _decoder.Dispose();
        }

        private long[] Prompt(string language)
        {
            string[] pieces = ["▁", "<|startofcontext|>", "<|startoftranscript|>", "<|pnc|>", "<|verbatim|>", $"<|{language}|>"];
            return [.. pieces.Select(p => _ids.TryGetValue(p, out var id)
                ? (long)id
                : throw new InvalidOperationException($"tokens.txt has no {p}"))];
        }

        public string Transcribe(ReadOnlySpan<float> samples, string language, CancellationToken ct,
            ref long encoderMs, ref long decoderMs, ref int tokenCount)
        {
            var features = NemoFbank.Compute(samples, out var frames);
            if (frames == 0 || !NemoFbank.HasSignal(features)) return "";

            using var run = new RunOptions();
            var sw = Stopwatch.StartNew();
            using var mel = OrtValue.CreateTensorValueFromMemory(features, [1, NemoFbank.NumBins, frames]);
            using var cross = _encoder.Run(run, [_encoderInput], [mel], _encoderOutputs);
            encoderMs += sw.ElapsedMilliseconds;
            sw.Restart();

            var prompt = Prompt(language);
            long maxSeq = CacheShape[3];
            // sherpa-onnx's v2 budget: 12 tokens a second (dense speech outruns the v1 rule of 6), at least 32.
            var budget = (int)Math.Min(Math.Max(32, frames / 100.0 * 12), maxSeq - prompt.Length);

            var cacheLength = CacheShape.Aggregate(1L, (a, b) => a * b);
            var selfK = OrtValue.CreateTensorValueFromMemory(new float[cacheLength], CacheShape);
            var selfV = OrtValue.CreateTensorValueFromMemory(new float[cacheLength], CacheShape);
            var output = new List<int>();
            IDisposableReadOnlyCollection<OrtValue>? last = null;
            try
            {
                long[] input = prompt;
                long offset = 0;
                for (int step = 0; step <= budget; step++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var tokens = OrtValue.CreateTensorValueFromMemory(input, [1, input.Length]);
                    using var offsetValue = OrtValue.CreateTensorValueFromMemory(new[] { offset }, _scalarOffset ? [] : [1]);
                    var results = _decoder.Run(run,
                        ["tokens", "in_n_layer_self_k_cache", "in_n_layer_self_v_cache", "n_layer_cross_k", "n_layer_cross_v", "offset"],
                        [tokens, selfK, selfV, cross[0], cross[1], offsetValue],
                        _decoderOutputs);

                    // The caches this step returned are the next step's inputs; the previous ones are done.
                    last?.Dispose();
                    if (step == 0) { selfK.Dispose(); selfV.Dispose(); }
                    last = results;
                    selfK = results[1];
                    selfV = results[2];

                    var next = ArgMaxLast(results[0]);
                    if (next == EndOfText || step == budget) break;
                    output.Add(next);
                    offset += input.Length;
                    input = [next];
                }
            }
            finally
            {
                if (last is null) { selfK.Dispose(); selfV.Dispose(); }
                last?.Dispose();
            }
            decoderMs += sw.ElapsedMilliseconds;
            tokenCount += output.Count;
            return DecodeIds(output, _idToToken);
        }

        private static int ArgMaxLast(OrtValue logits)
        {
            var shape = logits.GetTensorTypeAndShape().Shape;
            var vocab = (int)shape[^1];
            var all = logits.GetTensorDataAsSpan<float>();
            var row = all[^vocab..];
            int best = 0;
            float max = row[0];
            for (int i = 1; i < row.Length; i++)
                if (row[i] > max) { max = row[i]; best = i; }
            return best;
        }
    }
}
