using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Agent.Common.Module;
using Agent.Common.Platform;

namespace Agent.Common.Workspace.Turns;

/// <summary>A snapshot of a folder, or why there is none.</summary>
/// <param name="Skipped">Files left out for size (<see cref="TurnSnapshotStore.MaxFileBytes"/>).</param>
public sealed record SnapshotResult(bool Ok, string? Commit, string? Error, int Files = 0, int Skipped = 0)
{
    public static SnapshotResult Fail(string error) => new(false, null, error);
}

/// <summary>What a restore did. <see cref="Conflict"/>: the file changed after the turn, nothing was written.</summary>
public sealed record RestoreResult(bool Ok, string? Error, bool Conflict = false, bool Deleted = false);

/// <summary>
/// Turn checkpoints (ADE-4): a snapshot of a folder's files at a moment, kept in a <b>shadow</b>
/// git repository under AgentZero's data root (<c>checkpoints/&lt;folder-hash&gt;.git</c>) and used as
/// <c>--git-dir=&lt;shadow&gt; --work-tree=&lt;folder&gt;</c>. The person's repository is never touched —
/// no commit, branch, stash or index change — and a folder that is not a repository works the same,
/// as long as a git binary exists.
///
/// What a snapshot holds: the folder's files as git would see them — its own .gitignore rules,
/// plus a short default list (<see cref="DefaultExcludes"/>, more of it for a folder that is not a
/// repository), minus files over <see cref="MaxFileBytes"/>. A folder with more than
/// <see cref="MaxFiles"/> candidates (a home folder) is refused with that reason rather than
/// copied. Nested repositories and linked worktrees inside the folder are git links, so their
/// contents belong to their own snapshots.
///
/// Calls on one folder run one at a time (the shadow's index is the stat cache that keeps a
/// snapshot of an unchanged tree cheap); different folders run in parallel.
/// </summary>
public sealed class TurnSnapshotStore
{
    public const long MaxFileBytes = 10L * 1024 * 1024;
    public const int MaxFiles = 20_000;

    /// <summary>Always excluded: dependency and tool caches nobody wants a turn diff of.</summary>
    public static readonly string[] DefaultExcludes =
    [
        "node_modules/", ".vs/", ".idea/", "__pycache__/", ".pytest_cache/", ".mypy_cache/", ".gradle/",
        "*.pyc", "Thumbs.db", ".DS_Store",
    ];

    /// <summary>Also excluded when the folder is not a git repository (it has no .gitignore of its own to say so).</summary>
    public static readonly string[] PlainFolderExcludes =
    [
        "bin/", "obj/", "dist/", "build/", "out/", "target/", ".venv/", "venv/", ".next/", ".nuxt/", ".cache/",
        "*.log", "*.tmp",
    ];

    private static readonly TimeSpan Short = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(90);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    public TurnSnapshotStore(string? root = null)
    {
        Root = root ?? AppPaths.Dir("checkpoints");
        Directory.CreateDirectory(Root);
    }

    /// <summary>Where the shadow repositories live.</summary>
    public string Root { get; }

    /// <summary>The shadow repository of <paramref name="folder"/>.</summary>
    public string ShadowFor(string folder) => Path.Combine(Root, Key(folder) + ".git");

    /// <summary>A stable short key for a folder: the hash of its full path (case-folded on Windows).</summary>
    public static string Key(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (OperatingSystem.IsWindows()) full = full.ToLowerInvariant();
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(full)))[..16].ToLowerInvariant();
    }

    /// <summary>Bytes the shadow repositories take on disk (for the status line).</summary>
    public long SizeOnDisk()
    {
        try
        {
            return new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    /// <summary>Snapshot <paramref name="folder"/> now. The commit is not pinned: pass it to <see cref="PinAsync"/> to keep it.</summary>
    public async Task<SnapshotResult> SnapshotAsync(string folder, string label, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return SnapshotResult.Fail("the folder does not exist");
        if (!await ShadowGit.AvailableAsync().ConfigureAwait(false)) return SnapshotResult.Fail("git is not installed");
        var gate = Gate(folder);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var shadow = ShadowFor(folder);
            var ensure = await EnsureAsync(shadow, folder).ConfigureAwait(false);
            if (ensure is not null) return SnapshotResult.Fail(ensure);

            // Every path the snapshot may hold: what it held last time (to see edits and deletions)
            // and every file git would not ignore. A nested repository is listed as "dir/" — skipped.
            var list = await ShadowGit.RunAsync(shadow, folder,
                ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], Long, ct: ct).ConfigureAwait(false);
            if (!list.Ok) return SnapshotResult.Fail(list.Error);
            var candidates = list.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.EndsWith('/')).Distinct(StringComparer.Ordinal).ToList();
            if (candidates.Count > MaxFiles)
                return SnapshotResult.Fail($"too many files ({candidates.Count:N0} > {MaxFiles:N0}) — open a project folder, or add a .gitignore");

            var take = new List<string>(candidates.Count);
            int skipped = 0;
            foreach (var rel in candidates)
            {
                var full = Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    var info = new FileInfo(full);
                    if (info.Exists && info.Length > MaxFileBytes) { skipped++; continue; }
                }
                catch { skipped++; continue; }
                take.Add(rel);
            }

            if (take.Count > 0)
            {
                var add = await ShadowGit.RunAsync(shadow, folder,
                    ["add", "-A", "--ignore-errors", "--pathspec-from-file=-", "--pathspec-file-nul"],
                    Long, string.Join('\0', take), ct).ConfigureAwait(false);
                // --ignore-errors still exits 1 when a file could not be read (locked); what it could read is staged.
                if (!add.Ok && !add.Error.Contains("unable to", StringComparison.OrdinalIgnoreCase)
                            && !add.Error.StartsWith("error: open", StringComparison.OrdinalIgnoreCase))
                    return SnapshotResult.Fail(add.Error);
            }

            var tree = await ShadowGit.RunAsync(shadow, folder, ["write-tree"], Short, ct: ct).ConfigureAwait(false);
            if (!tree.Ok) return SnapshotResult.Fail(tree.Error);
            var commit = await ShadowGit.RunAsync(shadow, null,
                ["commit-tree", tree.Output.Trim(), "-m", string.IsNullOrWhiteSpace(label) ? "snapshot" : label], Short, ct: ct)
                .ConfigureAwait(false);
            if (!commit.Ok) return SnapshotResult.Fail(commit.Error);
            return new SnapshotResult(true, commit.Output.Trim(), null, take.Count, skipped);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return SnapshotResult.Fail(ex.Message); }
        finally { gate.Release(); }
    }

    /// <summary>Keep <paramref name="commit"/> under <paramref name="refName"/> (refs/agentzero/…).</summary>
    public async Task<bool> PinAsync(string folder, string refName, string commit)
    {
        var r = await ShadowGit.RunAsync(ShadowFor(folder), null, ["update-ref", refName, commit], Short).ConfigureAwait(false);
        return r.Ok;
    }

    /// <summary>Forget refs (pruned turns) and let git drop what nothing points to any more.</summary>
    public async Task UnpinAsync(string folder, IReadOnlyCollection<string> refNames)
    {
        if (refNames.Count == 0) return;
        var shadow = ShadowFor(folder);
        if (!Directory.Exists(shadow)) return;
        var script = string.Concat(refNames.Select(r => $"delete {r}\n"));
        await ShadowGit.RunAsync(shadow, null, ["update-ref", "--stdin"], Short, script).ConfigureAwait(false);
        await ShadowGit.RunAsync(shadow, null, ["-c", "gc.auto=2000", "gc", "--auto", "--quiet"], Long).ConfigureAwait(false);
    }

    /// <summary>The files that differ between two snapshots, parsed into the DIFF tab's model.</summary>
    public async Task<GitDiffResult> DiffAsync(string folder, string from, string to, CancellationToken ct = default)
    {
        var r = await ShadowGit.RunAsync(ShadowFor(folder), null,
            ["diff-tree", "-r", "-p", "--no-color", "-U3", "--no-ext-diff", "--no-renames", from, to], Long, ct: ct)
            .ConfigureAwait(false);
        return r.Ok ? new GitDiffResult(true, GitDiffReader.Parse(r.Output), null) : GitDiffResult.Fail(r.Error);
    }

    /// <summary>The paths that differ between two snapshots, with added / deleted line counts (−1 for binary).</summary>
    public async Task<IReadOnlyList<(string Path, int Adds, int Dels)>?> ChangedAsync(string folder, string from, string to)
    {
        var r = await ShadowGit.RunAsync(ShadowFor(folder), null,
            ["diff-tree", "-r", "--numstat", "-z", "--no-renames", from, to], Long).ConfigureAwait(false);
        if (!r.Ok) return null;
        var result = new List<(string, int, int)>();
        foreach (var entry in r.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('\t', 3);
            if (parts.Length < 3) continue;
            result.Add((parts[2], int.TryParse(parts[0], out var a) ? a : -1, int.TryParse(parts[1], out var d) ? d : -1));
        }
        return result;
    }

    /// <summary>
    /// Put <paramref name="path"/> back as it was in <paramref name="commit"/> — or delete it when it
    /// did not exist then. Unless <paramref name="force"/>, refuses (<see cref="RestoreResult.Conflict"/>)
    /// when the file is no longer what <paramref name="expected"/> holds: someone changed it after the turn.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string folder, string commit, string path, string? expected, bool force)
    {
        if (path.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(path))
            return new RestoreResult(false, "not a path inside the folder");
        var gate = Gate(folder);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var shadow = ShadowFor(folder);
            var full = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            if (!force && expected is not null)
            {
                var (changed, error) = await DiffersAsync(shadow, folder, expected, path).ConfigureAwait(false);
                if (error is not null) return new RestoreResult(false, error);
                if (changed) return new RestoreResult(false, "the file changed after the turn", Conflict: true);
            }

            var before = await BlobAsync(shadow, commit, path).ConfigureAwait(false);
            if (before is null)
            {
                if (File.Exists(full)) File.Delete(full);
                await ShadowGit.RunAsync(shadow, folder, ["rm", "--cached", "-q", "--ignore-unmatch", "--", path], Short).ConfigureAwait(false);
                return new RestoreResult(true, null, Deleted: true);
            }
            var co = await ShadowGit.RunAsync(shadow, folder, ["checkout", commit, "--", path], Short).ConfigureAwait(false);
            return co.Ok ? new RestoreResult(true, null) : new RestoreResult(false, co.Error);
        }
        catch (Exception ex) { return new RestoreResult(false, ex.Message); }
        finally { gate.Release(); }
    }

    /// <summary>Whether <paramref name="path"/> on disk is no longer what <paramref name="commit"/> holds (absent on both sides is the same).</summary>
    public async Task<bool> ChangedSinceAsync(string folder, string commit, string path)
    {
        var gate = Gate(folder);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var (changed, error) = await DiffersAsync(ShadowFor(folder), folder, commit, path).ConfigureAwait(false);
            return error is not null || changed;   // unknown counts as changed: the person is asked
        }
        finally { gate.Release(); }
    }

    private static async Task<(bool Changed, string? Error)> DiffersAsync(string shadow, string folder, string commit, string path)
    {
        var then = await BlobAsync(shadow, commit, path).ConfigureAwait(false);
        string? now = null;
        if (File.Exists(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar))))
        {
            var h = await ShadowGit.RunAsync(shadow, folder, ["hash-object", "--", path], Short).ConfigureAwait(false);
            if (!h.Ok) return (false, h.Error);
            now = h.Output.Trim();
        }
        return (!string.Equals(then, now, StringComparison.Ordinal), null);
    }

    /// <summary>The blob id of <paramref name="path"/> in <paramref name="commit"/>, or null when it is not there.</summary>
    private static async Task<string?> BlobAsync(string shadow, string commit, string path)
    {
        var r = await ShadowGit.RunAsync(shadow, null, ["rev-parse", "--verify", "-q", $"{commit}:{path}"], Short).ConfigureAwait(false);
        return r.Ok ? r.Output.Trim() : null;
    }

    private SemaphoreSlim Gate(string folder) => _locks.GetOrAdd(Key(folder), _ => new SemaphoreSlim(1, 1));

    /// <summary>Create the shadow repository on first use; returns an error, or null.</summary>
    private static async Task<string?> EnsureAsync(string shadow, string folder)
    {
        if (!File.Exists(Path.Combine(shadow, "HEAD")))
        {
            Directory.CreateDirectory(shadow);
            var init = await ShadowGit.RunAsync(null, null, ["init", "--bare", "-q", shadow], Short).ConfigureAwait(false);
            if (!init.Ok) return init.Error;
            File.WriteAllText(Path.Combine(shadow, "agentzero-folder.txt"), folder + Environment.NewLine);
            File.WriteAllText(Path.Combine(shadow, "description"),
                "AgentZero turn checkpoints (shadow repository) — not the folder's own repository." + Environment.NewLine);
        }
        var info = Path.Combine(shadow, "info");
        Directory.CreateDirectory(info);
        var isRepo = Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"));
        var excludes = isRepo ? DefaultExcludes : DefaultExcludes.Concat(PlainFolderExcludes);
        var excludeText = "# written by AgentZero (turn checkpoints)\n.git\n" + string.Join('\n', excludes) + "\n";
        WriteIfChanged(Path.Combine(info, "exclude"), excludeText);
        // Bytes in, the same bytes out: no end-of-line conversion and no filter for any path.
        WriteIfChanged(Path.Combine(info, "attributes"), "# written by AgentZero (turn checkpoints)\n* -text -filter -ident\n");
        return null;
    }

    private static void WriteIfChanged(string path, string text)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllText(path) == text) return;
            File.WriteAllText(path, text);
        }
        catch { }
    }
}
