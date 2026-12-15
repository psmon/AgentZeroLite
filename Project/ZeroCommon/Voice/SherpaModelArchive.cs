using System.Diagnostics;
using Agent.Common.Voice.Diarization;

namespace Agent.Common.Voice;

/// <summary>
/// Installs one model published as a <c>.tar.bz2</c> on k2-fsa's <c>asr-models</c> release: download, unpack into a
/// staging folder, and move it into place only when the archive held a complete model — so an interrupted extract
/// never leaves a folder that looks installed. The streaming models (<see cref="Streaming.StreamingSttModelDownloader"/>)
/// and the offline recognizer (<see cref="Offline.CohereTranscribeDownloader"/>) both install through it.
/// </summary>
public static class SherpaModelArchive
{
    public const string AsrModelsBaseUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";

    /// <param name="archive">Release asset name without <c>.tar.bz2</c>; the archive's top folder has the same name.</param>
    /// <param name="root">Folder the model is installed under (<paramref name="destination"/> is a child of it).</param>
    /// <param name="isComplete">Says whether an unpacked folder holds every file the model needs.</param>
    public static async Task<bool> InstallAsync(
        string archive, string root, string destination, string label, int approxMegabytes,
        Func<string, bool> isComplete, IProgress<ModelDownloadStatus> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        var tar = Path.Combine(root, archive + ".tar.bz2");
        var staging = Path.Combine(root, ".extract-" + archive);
        var url = AsrModelsBaseUrl + archive + ".tar.bz2";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentZeroLite-SherpaModel/1.0");

        if (!await SherpaDiarizationModelDownloader.StreamToFileAsync(http, url, tar,
                $"Downloading {label} (~{approxMegabytes} MB)", progress, ct).ConfigureAwait(false))
        {
            progress.Report(new ModelDownloadStatus(
                "Download failed", $"URL: {url}", PercentComplete: null, IsTerminal: true, IsSuccess: false));
            return false;
        }

        try
        {
            progress.Report(new ModelDownloadStatus(
                "Extracting", tar, PercentComplete: null, IsTerminal: false, IsSuccess: false));
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);
            await ExtractAsync(tar, staging, ct).ConfigureAwait(false);

            // The archive holds one top-level folder named like the asset; accept a flat archive too.
            var unpacked = Path.Combine(staging, archive);
            if (!Directory.Exists(unpacked)) unpacked = staging;
            if (!isComplete(unpacked))
                throw new InvalidOperationException("The archive did not contain the model's files.");

            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
            await MoveWhenReleasedAsync(unpacked, destination, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            progress.Report(new ModelDownloadStatus(
                "Extract failed", ex.Message, PercentComplete: null, IsTerminal: true, IsSuccess: false));
            return false;
        }
        finally
        {
            TryDelete(tar);
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
        }

        progress.Report(new ModelDownloadStatus(
            $"✓ {label} ready", destination, PercentComplete: 100, IsTerminal: true, IsSuccess: true));
        return true;
    }

    /// <summary>
    /// bsdtar ships with Windows 10 1803+ and macOS, GNU tar with bzip2 on Linux; .NET has tar but no bzip2.
    /// stderr is drained while tar runs — reading it only after exit can deadlock a chatty tar.
    /// </summary>
    private static async Task ExtractAsync(string tarBz2, string intoDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "tar",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-xjf");
        psi.ArgumentList.Add(tarBz2);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(intoDir);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start tar.");
        var err = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch { } throw; }
        if (p.ExitCode != 0) throw new InvalidOperationException($"tar exited {p.ExitCode}: {await err.ConfigureAwait(false)}");
    }

    /// <summary>
    /// Measured: moving the freshly unpacked Nemotron folder (a 627 MB encoder) failed at once with
    /// "Access to the path … is denied" while the 121 MB Zipformer moved fine — something (Defender scanning
    /// the new file, by the look of it) still held it. Retry for a while, then move file by file, which only
    /// needs each file released in turn.
    /// </summary>
    private static async Task MoveWhenReleasedAsync(string from, string to, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
        }
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target, overwrite: true);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
