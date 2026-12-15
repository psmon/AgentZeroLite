using System.Diagnostics;
using System.Text;

namespace Agent.Common.Workspace.Turns;

/// <summary>
/// Runs git against a <b>shadow</b> repository: <c>--git-dir</c> is a folder under AgentZero's data
/// root and <c>--work-tree</c> is the person's folder, so nothing in the person's repository — its
/// branches, HEAD, index, stash, hooks — is read or written. The GIT LOG / DIFF tabs' conventions
/// (<see cref="GitDiffRunner"/>): no shell, prompts off, stdin closed unless input is given, a
/// time limit.
///
/// Every call also switches off what would make a snapshot run someone else's code or change
/// bytes: the LFS filter driver (configured globally by git-lfs, named by the folder's own
/// .gitattributes), fsmonitor hooks, and CRLF conversion. The shadow's <c>info/attributes</c>
/// (written by <see cref="TurnSnapshotStore"/>) unsets text/filter for every path, so a restore
/// writes back exactly the bytes that were snapshotted.
/// </summary>
internal static class ShadowGit
{
    public sealed record Result(bool Ok, string Output, string Error, int ExitCode);

    private static readonly string[] SafetyConfig =
    [
        "-c", "core.quotepath=off",
        "-c", "core.autocrlf=false",
        "-c", "core.safecrlf=false",
        "-c", "core.fsmonitor=false",
        "-c", "core.longpaths=true",
        "-c", "filter.lfs.clean=",
        "-c", "filter.lfs.smudge=",
        "-c", "filter.lfs.process=",
        "-c", "filter.lfs.required=false",
        "-c", "advice.addEmbeddedRepo=false",
        "-c", "gc.auto=0",
    ];

    /// <summary>Whether a git binary answers at all (cached per process).</summary>
    public static async Task<bool> AvailableAsync()
    {
        if (s_available is { } known) return known;
        var r = await RunAsync(null, null, ["--version"], TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        s_available = r.Ok;
        return r.Ok;
    }
    private static bool? s_available;

    /// <param name="gitDir">The shadow repository, or null for a command that needs none.</param>
    /// <param name="workTree">The person's folder, or null for an object-only command (diff-tree, cat-file).</param>
    public static async Task<Result> RunAsync(string? gitDir, string? workTree, IReadOnlyList<string> args,
        TimeSpan timeout, string? stdin = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workTree ?? gitDir ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (stdin is not null) psi.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var a in SafetyConfig) psi.ArgumentList.Add(a);
        if (gitDir is not null) psi.ArgumentList.Add($"--git-dir={gitDir}");
        if (workTree is not null) psi.ArgumentList.Add($"--work-tree={workTree}");
        foreach (var a in args) psi.ArgumentList.Add(a);

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
        psi.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        // Never pick up the person's repository from the environment of whoever started the GUI.
        psi.Environment.Remove("GIT_DIR");
        psi.Environment.Remove("GIT_WORK_TREE");
        psi.Environment.Remove("GIT_INDEX_FILE");
        psi.Environment.Remove("GIT_OBJECT_DIRECTORY");
        psi.Environment.Remove("GIT_ALTERNATE_OBJECT_DIRECTORIES");
        // commit-tree needs an identity; the person's own is not ours to use.
        psi.Environment["GIT_AUTHOR_NAME"] = "AgentZero";
        psi.Environment["GIT_AUTHOR_EMAIL"] = "turns@agentzero.local";
        psi.Environment["GIT_COMMITTER_NAME"] = "AgentZero";
        psi.Environment["GIT_COMMITTER_EMAIL"] = "turns@agentzero.local";

        Process? proc;
        try { proc = Process.Start(psi); }
        catch (Exception ex) { return new Result(false, "", $"git is not available ({ex.Message})", -1); }
        if (proc is null) return new Result(false, "", "git is not available", -1);
        using (proc)
        {
            if (stdin is not null)
            {
                try { await proc.StandardInput.WriteAsync(stdin).ConfigureAwait(false); } catch (IOException) { }
            }
            try { proc.StandardInput.Close(); } catch (IOException) { }
            var stdout = proc.StandardOutput.ReadToEndAsync(ct);
            var stderr = proc.StandardError.ReadToEndAsync(ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try { await proc.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new Result(false, "", ct.IsCancellationRequested ? "cancelled" : "git did not answer in time", -1);
            }
            var output = await stdout.ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            var first = error.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).FirstOrDefault(l => !l.StartsWith("warning:", StringComparison.OrdinalIgnoreCase)) ?? "";
            return proc.ExitCode == 0
                ? new Result(true, output, "", 0)
                : new Result(false, output, first.Length > 0 ? first : $"git exited {proc.ExitCode}", proc.ExitCode);
        }
    }
}
