namespace Agent.Common.Voice.Streaming;

/// <summary>
/// Installs a <see cref="StreamingSttModel"/>: fetch its <c>.tar.bz2</c> from k2-fsa's <c>asr-models</c>
/// release and unpack it into <see cref="StreamingSttModelCatalog.ModelDirectory"/> (through
/// <see cref="SherpaModelArchive"/>). Same <see cref="ModelDownloadStatus"/> contract as the diarization
/// downloader, so both hosts' download dialogs drive it unchanged.
/// </summary>
public static class StreamingSttModelDownloader
{
    public static async Task<bool> DownloadAsync(
        StreamingSttModel model, IProgress<ModelDownloadStatus> progress, CancellationToken ct)
    {
        if (StreamingSttModelCatalog.IsInstalled(model))
        {
            progress.Report(new ModelDownloadStatus(
                $"{model.Label} already installed", StreamingSttModelCatalog.ModelDirectory(model),
                PercentComplete: 100, IsTerminal: true, IsSuccess: true));
            return true;
        }

        return await SherpaModelArchive.InstallAsync(
            model.Archive, StreamingSttModelCatalog.RootDirectory, StreamingSttModelCatalog.ModelDirectory(model),
            model.Label, model.ApproxMegabytes,
            dir => StreamingSttModelCatalog.FindFiles(dir) is not null,
            progress, ct).ConfigureAwait(false);
    }

    /// <summary>Remove one installed model (ModelDownloadDialog's "Start fresh").</summary>
    public static void Remove(StreamingSttModel model)
    {
        var dir = StreamingSttModelCatalog.ModelDirectory(model);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}
