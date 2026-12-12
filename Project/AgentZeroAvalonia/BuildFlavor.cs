using Agent.Common;
using Agent.Common.Platform;
using Microsoft.Data.Sqlite;

namespace AgentZeroAvalonia;

/// <summary>
/// What a Debug build does differently so it can run beside an installed release — a worktree
/// under development next to the copy the user is working in. Nothing the two could fight over
/// is shared: data lives in its own profile (<c>%LOCALAPPDATA%\AgentZeroLite-Debug</c>, seeded
/// once from the release's), the single-instance mutex and the CLI pipe get their own names, and
/// every window title says <c>-DEBUG</c> so the two can be told apart on the taskbar. Downloaded
/// models stay shared (<see cref="AppPaths.SharedRoot"/>).
/// </summary>
internal static class BuildFlavor
{
#if DEBUG
    public const bool IsDebug = true;
#else
    public const bool IsDebug = false;
#endif

    /// <summary>The data profile a Debug build runs in (<see cref="AppPaths.UseProfile"/>).</summary>
    public const string DebugProfile = "Debug";

    /// <summary>
    /// Debug only: <c>--instance &lt;name&gt;</c> (or <c>AGENTZERO_DEBUG_INSTANCE</c>) — a second Debug GUI on the same
    /// machine, for tests that need two AgentZeros at once (AgentZero Cluster: a server and a client). It gets its own
    /// profile (<c>AgentZeroLite-Debug-&lt;name&gt;</c>), mutex, CLI pipe and window title; <c>-cli --instance &lt;name&gt; …</c>
    /// drives it. The parsing is compiled into Debug builds only, so a release stays one instance whatever it is
    /// given. Null for the usual Debug GUI.
    /// </summary>
    public static string? Instance { get; private set; }

    /// <summary>The environment variable that names the Debug instance (as <c>--instance</c> does).</summary>
    public const string InstanceVariable = "AGENTZERO_DEBUG_INSTANCE";

    /// <summary>The product name as window titles show it.</summary>
    public static string AppTitle => IsDebug
        ? "AgentZero Lite -DEBUG" + (Instance is { } i ? $" [{i}]" : "")
        : "AgentZero Lite";

    /// <summary>The CLI pipe: a Debug exe's <c>-cli</c> talks to the Debug GUI (its instance's), a release's to the release.</summary>
    public static string PipeName => IsDebug
        ? CliIpcBridge.DefaultPipeName + ".debug" + (Instance is { } i ? "." + i : "")
        : CliIpcBridge.DefaultPipeName;

    /// <summary>The single-instance id: one Debug GUI per instance name beside one release GUI.</summary>
    public static string InstanceId => IsDebug
        ? SingleInstanceGuard.DefaultId + "-" + ProfileName
        : SingleInstanceGuard.DefaultId;

    private static string ProfileName => Instance is { } i ? $"{DebugProfile}-{i}" : DebugProfile;

    /// <summary>
    /// Switch a Debug build to its own profile and returns the arguments without <c>--instance &lt;name&gt;</c>. Runs
    /// first in <c>Main</c>, before any store has read a path. The first time the profile is created it is seeded
    /// from the release's data so a debug session starts with the same settings and workspaces; after that the two
    /// never touch each other (delete the folder to seed again). A release returns the arguments untouched.
    /// </summary>
    public static string[] ApplyProfile(string[] args)
    {
#if DEBUG
        (Instance, args) = TakeInstance(args, Environment.GetEnvironmentVariable(InstanceVariable));
        var shared = AppPaths.SharedRoot;
        var target = Path.Combine(Path.GetDirectoryName(shared)!, $"{AppPaths.AppFolderName}-{ProfileName}");
        var fresh = !Directory.Exists(target);
        AppPaths.UseProfile(ProfileName);
        if (fresh) Seed(shared, AppPaths.DataRoot);
#endif
        return args;
    }

    /// <summary>
    /// <c>--instance &lt;name&gt;</c> (anywhere, also <c>--instance=&lt;name&gt;</c>) or the environment's name, cleaned to
    /// letters, digits, <c>-</c> and <c>_</c> (16 at most); the arguments come back without it.
    /// </summary>
    internal static (string? Instance, string[] Args) TakeInstance(string[] args, string? fromEnvironment)
    {
        string? name = fromEnvironment;
        var rest = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--instance", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                name = args[++i];
                continue;
            }
            if (a.StartsWith("--instance=", StringComparison.OrdinalIgnoreCase))
            {
                name = a["--instance=".Length..];
                continue;
            }
            rest.Add(a);
        }
        var clean = new string((name ?? "").Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(16).ToArray())
            .ToLowerInvariant();
        return (clean.Length == 0 ? null : clean, rest.ToArray());
    }

    private static void Seed(string from, string to)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(from, "*.json"))
            {
                var name = Path.GetFileName(file);
                // The plugin port is per process — two servers cannot hold one port.
                if (name.Equals("plugin-host.json", StringComparison.OrdinalIgnoreCase)) continue;
                // A cluster node's identity (its node id, the clients a server knows) is never copied: two copies of
                // one id are one node to a server.
                if (name.StartsWith("cluster-", StringComparison.OrdinalIgnoreCase)) continue;
                // A second Debug instance does not take over the Discord bot as well — two GUIs on one bot both answer.
                if (Instance is not null && name.Equals("chat-gateway-settings.json", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false);
            }
            // The AES-GCM key (macOS) that sealed the copied API keys; DPAPI needs no file.
            var key = Path.Combine(from, "secret.key");
            if (File.Exists(key)) File.Copy(key, Path.Combine(to, "secret.key"), overwrite: false);

            // A consistent snapshot of the release's database even while the release has it
            // open: VACUUM INTO runs inside one read transaction (a file copy could tear a WAL).
            var db = Path.Combine(from, "agentZeroLite.db");
            if (File.Exists(db))
            {
                using var conn = new SqliteConnection($"Data Source={db};Mode=ReadOnly");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"VACUUM INTO '{Path.Combine(to, "agentZeroLite.db").Replace("'", "''")}'";
                cmd.ExecuteNonQuery();
            }
            AppLogger.Log($"[Debug] profile seeded from {from} -> {to}");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[Debug] profile seed failed — starting with defaults", ex);
        }
    }
}
