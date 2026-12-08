using System.Text.Json;
using Agent.Common.Platform;

namespace Agent.Common.Monitoring;

/// <summary>
/// One long job as it reported itself in <c>.local/progress/{id}.json</c> (<c>monitor.jobs</c>).
/// </summary>
/// <param name="Workspace">The workspace whose folder (or one of its worktrees) holds the file.</param>
/// <param name="Folder">The folder the job ran in — the workspace's own or a worktree's.</param>
/// <param name="State"><c>running</c> · <c>done</c> · <c>failed</c>.</param>
/// <param name="Done">With <paramref name="Total"/>: a bar and a percentage. Without a total the job is "waiting to finish".</param>
/// <param name="AgeMs">Since the file last changed — a running job silent for long is probably stuck.</param>
/// <param name="ElapsedMs">Since <c>startedAt</c>: until now while running, until the last write once ended; 0 without a start.</param>
public sealed record ProgressJob(
    string Id, string Workspace, string Folder, string Title, string State,
    string? Phase, double? Done, double? Total, string? Unit, string? Detail,
    string? StartedAt, long AgeMs, long ElapsedMs, string? Tree = null);

/// <summary>A folder to look in, the workspace it belongs to, and its worktree name when it is not the workspace's own folder.</summary>
public sealed record ProgressRoot(string Workspace, string Folder, string? Tree = null);

/// <summary>
/// The progress-file convention of music-harness' progress-pane mod
/// (<c>harness/knowledge/tools/long-job-progress.md</c> there): a long job — a backup, a render, a
/// wait on an external generator — writes <c>&lt;its folder&gt;/.local/progress/{id}.json</c>
/// (<c>title</c>, <c>state</c>, <c>phase</c>, <c>done</c>/<c>total</c>/<c>unit</c>, <c>detail</c>,
/// <c>startedAt</c>), atomically through a <c>.tmp</c> rename, and whoever shows it reads the folder.
/// Here the folders are every workspace's, its Claude worktrees' (<c>.claude/worktrees/*</c>) and
/// any worktree a tab's agent was seen in. Read on request only; nothing is watched.
/// </summary>
public static class ProgressJobs
{
    public const string Dir = ".local/progress";

    /// <summary>An ended job is listed this long after its last write (the mod's rule).</summary>
    public static readonly TimeSpan KeepEnded = TimeSpan.FromMinutes(30);

    /// <summary>Where to look: each workspace, its <c>.claude/worktrees/*</c>, and the extra folders (tab worktrees) given.</summary>
    public static IReadOnlyList<ProgressRoot> RootsOf(IEnumerable<(string Workspace, string Path)> workspaces, IEnumerable<(string Workspace, string Path)> extra)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<ProgressRoot>();
        void Add(string ws, string? path, bool tree)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (seen.Add(full)) roots.Add(new ProgressRoot(ws, full, tree ? Path.GetFileName(full) : null));
        }
        foreach (var (ws, path) in workspaces)
        {
            // A workspace on a disconnected network drive must not hold the request for the SMB timeout.
            if (!PathAvailability.DirectoryExistsFast(path)) continue;
            Add(ws, path, tree: false);
            var trees = Path.Combine(path, ".claude", "worktrees");
            try
            {
                if (Directory.Exists(trees))
                    foreach (var t in Directory.EnumerateDirectories(trees)) Add(ws, t, tree: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        foreach (var (ws, path) in extra)
            if (PathAvailability.DirectoryExistsFast(path)) Add(ws, path, tree: true);
        return roots;
    }

    /// <summary>The jobs under those folders: running first, then the most recently written.</summary>
    public static IReadOnlyList<ProgressJob> Read(IEnumerable<ProgressRoot> roots, DateTimeOffset now)
    {
        var jobs = new List<ProgressJob>();
        foreach (var root in roots)
        {
            var dir = Path.Combine(root.Folder, ".local", "progress");
            IEnumerable<string> files;
            try
            {
                if (!Directory.Exists(dir)) continue;
                files = Directory.EnumerateFiles(dir, "*.json").ToList();
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var file in files)
            {
                var job = ReadOne(root, file, now);
                if (job is not null) jobs.Add(job);
            }
        }
        return jobs
            .OrderBy(j => j.State == "running" ? 0 : 1)
            .ThenBy(j => j.AgeMs)
            .ToList();
    }

    /// <summary>One file → a job; null for a half-written or broken file (read again next time) and an ended job past <see cref="KeepEnded"/>.</summary>
    internal static ProgressJob? ReadOne(ProgressRoot root, string file, DateTimeOffset now)
    {
        DateTimeOffset written;
        JsonElement raw;
        try
        {
            written = File.GetLastWriteTimeUtc(file);
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            raw = doc.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
        if (raw.ValueKind != JsonValueKind.Object) return null;

        var stateText = Str(raw, "state");
        var state = stateText is "done" or "failed" ? stateText : "running";
        long age = Math.Max(0, (long)(now - written).TotalMilliseconds);
        if (state != "running" && age > KeepEnded.TotalMilliseconds) return null;

        var startedAt = Str(raw, "startedAt");
        long elapsed = 0;
        if (startedAt is not null && DateTimeOffset.TryParse(startedAt, out var started))
            elapsed = Math.Max(0, (long)((state == "running" ? now : written) - started).TotalMilliseconds);

        var total = Num(raw, "total");
        return new ProgressJob(
            Path.GetFileNameWithoutExtension(file), root.Workspace, root.Folder,
            Str(raw, "title") ?? Path.GetFileName(file), state,
            Str(raw, "phase"), Num(raw, "done"), total is > 0 ? total : null, Str(raw, "unit"), Str(raw, "detail"),
            startedAt, age, elapsed, root.Tree);
    }

    private static string? Str(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
