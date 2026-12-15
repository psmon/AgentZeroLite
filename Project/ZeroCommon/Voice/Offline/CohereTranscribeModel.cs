using Agent.Common.Platform;

namespace Agent.Common.Voice.Offline;

/// <summary>
/// Cohere Transcribe 2 Nano (CohereLabs, 2026-12-07, Apache-2.0) — the on-device ear for a finished utterance.
/// 450 M parameters, 14 languages with Korean (FLEURS CER 2.28 % for the 2B, Nano's own table in the model card),
/// punctuated and cased, rarely transcribes silence (HushBench 0.61 %). It is an encoder–decoder that reads a clip
/// of up to 35 s at once: batch, not streaming — it answers after the VAD closes an utterance, like Whisper, and
/// the streaming ear (Nemotron) stays the one for text while you speak.
///
/// <para>The files are k2-fsa's export (<c>sherpa-onnx-cohere-transcribe-2.0-nano-int8</c> on the
/// <c>asr-models</c> release: <c>cohere-encoder.int8.onnx</c>, <c>cohere-decoder.int8.onnx</c>,
/// <c>tokens.txt</c>, ~492 MB). sherpa-onnx learned to run them on 2026-12-12 (PR #4481) — after its last
/// release (2.0.4) and far past the 1.13.8 this app pins — so <see cref="CohereTranscribeStt"/> runs the two graphs
/// itself on the ONNX Runtime the app already ships, the way k2-fsa's own <c>test_onnx.py</c> does.</para>
///
/// <para>Installed under <c>%LOCALAPPDATA%\AgentZeroLite\models\offline-stt\&lt;archive&gt;</c>, shared by every
/// profile like the other on-device models.</para>
/// </summary>
public static class CohereTranscribeModel
{
    public const string Archive = "sherpa-onnx-cohere-transcribe-2.0-nano-int8";
    public const string Label = "Cohere Transcribe 2 Nano (int8)";
    public const int ApproxMegabytes = 492;

    /// <summary>Languages the model was trained on; anything else (and "auto") lets it detect the language.</summary>
    public static readonly IReadOnlyList<string> Languages =
        ["ar", "de", "el", "en", "es", "fr", "it", "ja", "ko", "nl", "pl", "pt", "vi", "zh"];

    public static string RootDirectory => Path.Combine(AppPaths.SharedRoot, "models", "offline-stt");

    public static string ModelDirectory => Path.Combine(RootDirectory, Archive);

    /// <summary>The three files, or null when <paramref name="dir"/> does not hold a complete model.</summary>
    public static CohereTranscribeFiles? FindFiles(string? dir = null)
    {
        dir ??= ModelDirectory;
        if (!Directory.Exists(dir)) return null;
        string? Pick(string role)
        {
            var int8 = Path.Combine(dir, $"cohere-{role}.int8.onnx");
            var full = Path.Combine(dir, $"cohere-{role}.onnx");
            return File.Exists(int8) ? int8 : File.Exists(full) ? full : null;
        }
        var encoder = Pick("encoder");
        var decoder = Pick("decoder");
        var tokens = Path.Combine(dir, "tokens.txt");
        if (encoder is null || decoder is null || !File.Exists(tokens)) return null;
        return new CohereTranscribeFiles(encoder, decoder, tokens);
    }

    public static bool IsInstalled => FindFiles() is not null;

    /// <summary>The prompt's language slot: a supported code as is, otherwise the model's "detect it" token.</summary>
    public static string PromptLanguage(string? language)
    {
        var code = (language ?? "").Trim().ToLowerInvariant();
        var dash = code.IndexOfAny(['-', '_']);
        if (dash > 0) code = code[..dash];
        return Languages.Contains(code) ? code : "unklang";
    }
}

public sealed record CohereTranscribeFiles(string Encoder, string Decoder, string Tokens);

/// <summary>Installs <see cref="CohereTranscribeModel"/> from k2-fsa's release (see <see cref="SherpaModelArchive"/>).</summary>
public static class CohereTranscribeDownloader
{
    public static async Task<bool> DownloadAsync(IProgress<ModelDownloadStatus> progress, CancellationToken ct)
    {
        if (CohereTranscribeModel.IsInstalled)
        {
            progress.Report(new ModelDownloadStatus(
                $"{CohereTranscribeModel.Label} already installed", CohereTranscribeModel.ModelDirectory,
                PercentComplete: 100, IsTerminal: true, IsSuccess: true));
            return true;
        }
        return await SherpaModelArchive.InstallAsync(
            CohereTranscribeModel.Archive, CohereTranscribeModel.RootDirectory, CohereTranscribeModel.ModelDirectory,
            CohereTranscribeModel.Label, CohereTranscribeModel.ApproxMegabytes,
            dir => CohereTranscribeModel.FindFiles(dir) is not null,
            progress, ct).ConfigureAwait(false);
    }

    public static void Remove()
    {
        if (Directory.Exists(CohereTranscribeModel.ModelDirectory))
            Directory.Delete(CohereTranscribeModel.ModelDirectory, recursive: true);
    }
}
