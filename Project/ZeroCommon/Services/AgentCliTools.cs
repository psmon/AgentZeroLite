using System.Diagnostics;
using Agent.Common.Data.Entities;
using Agent.Common.Module;

namespace Agent.Common.Services;

/// <summary>
/// One agent CLI the app ships a built-in definition for, and what is needed to put it
/// on the machine. The built-in rows launch these through a shell, so a definition can
/// exist for a tool that was never installed — the tab then opens and prints
/// "claude : The term 'claude' is not recognized", which looks like a broken app rather
/// than a missing program. Naming the tool here is what lets the settings page say which
/// it is and offer to fetch it.
///
/// <para>Two install routes, decided by the tool's publisher rather than by us: an npm
/// package (Claude, Codex, agent-one — the winget packages lagged releases and exist for
/// Windows only, so npm is the route on every OS for these), or the vendor's own install
/// script when the tool is not on npm (netclaw, hermes). Exactly one of
/// <paramref name="NpmPackage"/> and the two scripts is set.</para>
/// </summary>
/// <param name="Name">The built-in definition's name, and what the UI calls the tool.</param>
/// <param name="Command">The executable the shell resolves through PATH.</param>
/// <param name="NpmPackage">The npm package the install runs <c>npm install -g</c> on, or null for a script install.</param>
/// <param name="DocsUrl">Where a person goes when the install fails.</param>
/// <param name="LaunchArgs">
/// What the built-in row passes after the command. Empty for tools whose bare command is
/// the interactive agent; <c>chat</c> for agent-one and netclaw, whose bare command prints
/// help (or manages a daemon) — their interactive agent is the <c>chat</c> verb.
/// </param>
/// <param name="WindowsInstallScript">The vendor's PowerShell one-liner, run as typed.</param>
/// <param name="PosixInstallScript">The vendor's shell one-liner for macOS / Linux, run by bash.</param>
public sealed record AgentCliTool(
    string Name,
    string Command,
    string? NpmPackage,
    string DocsUrl,
    string LaunchArgs = "",
    string? WindowsInstallScript = null,
    string? PosixInstallScript = null)
{
    /// <summary>The command line a terminal tab runs: the command, then its launch arguments.</summary>
    public string Launch => LaunchArgs.Length == 0 ? Command : Command + " " + LaunchArgs;

    /// <summary>How it is installed, for the settings screen: the npm package or "install script".</summary>
    public string InstallRoute => NpmPackage ?? "install script";
}

/// <summary>Where a tool was found, and whether the tabs this process launches can see it.</summary>
/// <param name="Installed">A matching executable exists on one of the searched paths.</param>
/// <param name="ResolvedPath">The executable found, for the status line.</param>
/// <param name="OnProcessPath">
/// Whether it is on <em>this process's</em> PATH. A terminal tab is a child of this
/// process and inherits a built environment (<c>TerminalEnvironment</c>), so this — not
/// the presence of a file somewhere — is what decides whether a new tab will find the
/// command. It is false right after an install, because a running process never sees an
/// installer's PATH edit.
/// </param>
public sealed record AgentCliToolState(bool Installed, string? ResolvedPath, bool OnProcessPath)
{
    public static readonly AgentCliToolState Missing = new(false, null, false);
}

/// <summary>
/// What to run to install a tool, as data. The plan is built without running anything so
/// the UI can show the exact command before a person agrees to it, and so the rules are
/// unit-testable on a machine without npm.
/// </summary>
/// <param name="Exe">The process to launch.</param>
/// <param name="Arguments">Its arguments.</param>
/// <param name="Problem">
/// Non-null when the plan cannot run here — the installer itself is missing. Naming it
/// ("npm is not available") is the difference between a fixable message and a silent
/// "install failed".
/// </param>
/// <param name="Shown">
/// The command as a person would type it, when that differs from <paramref name="Exe"/>
/// plus <paramref name="Arguments"/>. On Windows npm is a <c>.cmd</c> shim, which a
/// process launch without a shell cannot start, so the plan runs it through
/// <c>cmd.exe</c> — and shows <c>npm install -g …</c> rather than the wrapper.
/// </param>
/// <param name="InstallerName">What messages call the installer when the command's first word would not say it ("netclaw installer", not "iwr").</param>
public sealed record AgentCliInstallPlan(string Exe, string Arguments, string? Problem = null, string? Shown = null, string? InstallerName = null)
{
    public string CommandLine => Shown ?? (Exe + " " + Arguments).Trim();
    public bool CanRun => Problem is null;

    /// <summary>The installer's name for messages ("npm finished"), not the wrapper that runs it.</summary>
    public string Installer => InstallerName ?? CommandLine.Split(' ', 2)[0];
}

/// <summary>
/// The catalog, the "is it there?" probe and the install plan for the agent CLIs the app
/// seeds definitions for (<see cref="Data.AppDbContext.EnsureDefaultCliDefinitions"/>).
/// Deliberately free of any UI and of any process launch except
/// <see cref="RunInstallAsync"/>, so the rules can be pinned headlessly.
/// </summary>
public static class AgentCliTools
{
    public static readonly AgentCliTool Claude = new(
        Name: "Claude",
        Command: "claude",
        NpmPackage: "@anthropic-ai/claude-code",
        DocsUrl: "https://docs.claude.com/en/docs/claude-code/setup");

    public static readonly AgentCliTool Codex = new(
        Name: "Codex",
        Command: "codex",
        NpmPackage: "@openai/codex",
        DocsUrl: "https://github.com/openai/codex");

    /// <summary>
    /// agent-one (<c>Project/AgentOne</c>) — this repository's own CLI agent, a native
    /// binary shipped through npm. <c>chat</c> is what makes it an agent in the tab: the
    /// bare command prints help and exits.
    /// </summary>
    public static readonly AgentCliTool AgentOne = new(
        Name: "AgentOne",
        Command: "agent-one",
        NpmPackage: "@webnori/agent-one",
        DocsUrl: "https://github.com/psmon/AgentZeroLite/tree/main/Project/AgentOne",
        LaunchArgs: "chat");

    /// <summary>
    /// netclaw (netclaw.dev) — a self-hosted .NET agent. Not on npm: the vendor's installer
    /// puts <c>netclaw.exe</c> in <c>%LOCALAPPDATA%\Programs\netclaw</c> (<c>~/.netclaw/bin</c>
    /// elsewhere) and prepends it to the user PATH, no admin. <c>chat</c> is its interactive
    /// mode; the bare command is the CLI for init / daemon / config.
    /// </summary>
    public static readonly AgentCliTool Netclaw = new(
        Name: "Netclaw",
        Command: "netclaw",
        NpmPackage: null,
        DocsUrl: "https://netclaw.dev/",
        LaunchArgs: "chat",
        WindowsInstallScript: "iwr -useb https://releases.netclaw.dev/install.ps1 | iex",
        PosixInstallScript: "curl -sSL https://releases.netclaw.dev/install.sh | bash");

    /// <summary>
    /// Hermes Agent (Nous Research) — a Python agent shipped with its own runtime. Not on npm:
    /// the vendor's installer puts everything under <c>%LOCALAPPDATA%\hermes</c> (<c>hermes.exe</c>
    /// in its <c>bin</c>) on Windows and <c>~/.hermes</c> elsewhere. The bare command is the
    /// interactive agent.
    /// </summary>
    public static readonly AgentCliTool Hermes = new(
        Name: "Hermes",
        Command: "hermes",
        NpmPackage: null,
        DocsUrl: "https://github.com/NousResearch/hermes-agent",
        WindowsInstallScript: "iex (irm https://hermes-agent.nousresearch.com/install.ps1)",
        PosixInstallScript: "curl -fsSL https://hermes-agent.nousresearch.com/install.sh | bash");

    public static IReadOnlyList<AgentCliTool> All { get; } = new[] { Claude, Codex, AgentOne, Netclaw, Hermes };

    /// <summary>
    /// The tool a definition drives, or null for a plain shell. Matched on the same
    /// token rule the reduced-motion flag uses (<see cref="CliToolMention"/>), so a row
    /// offered an install button is exactly a row that would get the flag.
    /// </summary>
    public static AgentCliTool? Match(string? exePath, string? arguments) =>
        All.FirstOrDefault(t => CliToolMention.Mentions(exePath, arguments, t.Command));

    public static AgentCliTool? Match(CliDefinition? definition) =>
        definition is null ? null : Match(definition.ExePath, definition.Arguments);

    // ── probe ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Find <paramref name="command"/> on the given directories. Pure — the tests hand
    /// it a fake PATH. An explicit scan is used instead of launching
    /// <c>where</c>/<c>which</c> because the answer is needed while a settings page is
    /// being drawn, and because a child process started to answer it would inherit the
    /// same PATH we are trying to inspect anyway.
    /// </summary>
    public static string? Locate(string command, IEnumerable<string> pathEntries, IEnumerable<string>? extensions = null)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var exts = (extensions ?? DefaultExtensions()).ToList();

        foreach (var dir in pathEntries)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            foreach (var ext in exts)
            {
                string candidate;
                try { candidate = Path.Combine(dir.Trim().Trim('"'), command + ext); }
                catch { continue; }   // a PATH entry with invalid characters is not an error here
                try { if (File.Exists(candidate)) return candidate; }
                catch { }
            }
        }
        return null;
    }

    /// <summary>
    /// Probe a tool the way a new terminal tab would, plus the places an installer that
    /// just finished is likely to have written to.
    /// </summary>
    public static AgentCliToolState Probe(AgentCliTool tool, bool? isWindows = null)
    {
        var windows = isWindows ?? OperatingSystem.IsWindows();
        var processPath = SplitPath(Environment.GetEnvironmentVariable("PATH")).ToList();

        var onProcessPath = Locate(tool.Command, processPath, DefaultExtensions(windows));
        if (onProcessPath is not null) return new AgentCliToolState(true, onProcessPath, true);

        // Not on our PATH — but "we just installed it" and "it isn't there" are very
        // different answers and used to look identical, because a running process keeps
        // the PATH it started with. So the wider set is searched too, and the caller is
        // told the tabs cannot see it yet.
        var elsewhere = Locate(tool.Command, FreshPathEntries(windows), DefaultExtensions(windows));
        return elsewhere is null ? AgentCliToolState.Missing : new AgentCliToolState(true, elsewhere, false);
    }

    /// <summary>
    /// PATH as the machine now has it, plus the bin folders npm globals land in (and
    /// winget's links folder, for a tool someone installed that way by hand). Read outside the process environment so an install done a moment ago is
    /// visible without restarting the app.
    /// </summary>
    public static IEnumerable<string> FreshPathEntries(bool? isWindows = null)
    {
        var windows = isWindows ?? OperatingSystem.IsWindows();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        foreach (var entry in Candidates())
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            if (seen.Add(entry)) yield return entry;
        }

        IEnumerable<string> Candidates()
        {
            foreach (var p in SplitPath(Environment.GetEnvironmentVariable("PATH"))) yield return p;

            if (windows)
            {
                // The User/Machine targets are the registry PATH — what a shell started
                // now would get. Windows-only in the BCL, hence the guard and the catch.
                foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                {
                    string? value = null;
                    try { value = Environment.GetEnvironmentVariable("PATH", target); } catch { }
                    foreach (var p in SplitPath(value)) yield return p;
                }

                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links");
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "netclaw");
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hermes", "bin");
                yield return Path.Combine(home, ".local", "bin");
            }
            else
            {
                yield return "/opt/homebrew/bin";
                yield return "/usr/local/bin";
                yield return Path.Combine(home, ".local", "bin");
                yield return Path.Combine(home, ".npm-global", "bin");
                yield return Path.Combine(home, ".netclaw", "bin");
                // Where Node usually lives on Linux when it is not apt's: a GUI started from the
                // desktop session does not read ~/.bashrc, so nvm / Volta / linuxbrew are not on
                // its PATH even though every terminal the user opens has them.
                yield return Path.Combine(home, ".volta", "bin");
                yield return "/home/linuxbrew/.linuxbrew/bin";
                yield return "/snap/bin";
                foreach (var nvm in NvmBins(home)) yield return nvm;
            }
        }
    }

    /// <summary>nvm's installed Node versions, newest first (<c>~/.nvm/versions/node/v*/bin</c>).</summary>
    private static IEnumerable<string> NvmBins(string home)
    {
        var root = Path.Combine(home, ".nvm", "versions", "node");
        string[] dirs;
        try { dirs = Directory.Exists(root) ? Directory.GetDirectories(root) : []; }
        catch { yield break; }
        foreach (var d in dirs.OrderByDescending(d => Version.TryParse(Path.GetFileName(d).TrimStart('v'), out var v) ? v : new Version(0, 0)))
            yield return Path.Combine(d, "bin");
    }

    /// <summary>
    /// The extensions to try. On Windows a command is <c>claude.cmd</c> as often as
    /// <c>claude.exe</c> — npm writes a <c>.cmd</c> shim and winget a <c>.exe</c> — so
    /// PATHEXT is honoured rather than assuming one of them. <c>.ps1</c> is added on top
    /// of PATHEXT, which does not list it: the built-in definitions run the agent
    /// <em>inside PowerShell</em>, and PowerShell resolves a script shim that cmd would
    /// not, so a tool installed with only a <c>.ps1</c> would work in the tab while
    /// reading as missing here.
    /// </summary>
    public static IEnumerable<string> DefaultExtensions(bool? isWindows = null)
    {
        if (!(isWindows ?? OperatingSystem.IsWindows())) return new[] { "" };

        var pathext = Environment.GetEnvironmentVariable("PATHEXT");
        var exts = string.IsNullOrWhiteSpace(pathext)
            ? new List<string> { ".com", ".exe", ".bat", ".cmd" }
            : pathext.Split(';', StringSplitOptions.RemoveEmptyEntries)
                     .Select(e => e.Trim().StartsWith('.') ? e.Trim() : "." + e.Trim())
                     .ToList();
        if (!exts.Any(e => string.Equals(e, ".ps1", StringComparison.OrdinalIgnoreCase))) exts.Add(".ps1");
        exts.Add("");   // an extensionless file on PATH still runs from a shell
        return exts;
    }

    private static IEnumerable<string> SplitPath(string? path) =>
        string.IsNullOrWhiteSpace(path)
            ? Array.Empty<string>()
            : path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    // ── install ─────────────────────────────────────────────────────────────

    /// <summary>
    /// What the Install button says instead of installing, in a macOS App Sandbox (the Mac App Store
    /// edition). Every file a sandboxed process writes gets macOS's quarantine flag, and a quarantined
    /// program cannot be run from the sandbox — measured: agent-one installed with this button answered
    /// "zsh: operation not permitted: agent-one" in every tab, while the same package installed from
    /// Terminal ran. So the tool is installed outside the app, and an earlier install from here is
    /// replaced by running the same command there.
    /// </summary>
    public static string OutsideAppInstructions(AgentCliTool tool, AgentCliInstallPlan plan)
    {
        var command = string.IsNullOrWhiteSpace(plan.CommandLine) ? tool.DocsUrl : plan.CommandLine;
        return $"Install {tool.Name} outside AgentZero, in the Terminal app:\n\n    {command}\n\n"
             + "then press Check again. This edition runs in the App Sandbox: macOS quarantines every program "
             + "installed or updated from inside it, and a quarantined program cannot run in a tab "
             + "(\"operation not permitted\"). If it was installed from here before, run the same command in "
             + "Terminal to replace it. Update agent tools from Terminal too, not from a tab.";
    }

    /// <summary>
    /// How to install this tool here: <c>npm install -g</c> on every OS for an npm tool —
    /// npm is probed first so a machine without Node.js is told that, not handed an exit
    /// code — or the vendor's own script for one that is not on npm.
    /// </summary>
    public static AgentCliInstallPlan PlanInstall(AgentCliTool tool, bool? isWindows = null)
    {
        var windows = isWindows ?? OperatingSystem.IsWindows();
        if (tool.NpmPackage is null) return PlanScriptInstall(tool, windows);
        var shown = $"npm install -g {tool.NpmPackage}";

        var problem = Locate("npm", FreshPathEntries(windows), DefaultExtensions(windows)) is null
            ? "npm is not available. Install Node.js (nodejs.org) first, or install "
              + tool.Name + " yourself: " + tool.DocsUrl
            : null;

        // Windows' npm is npm.cmd, and a launch without a shell (how the output gets
        // captured) cannot start a batch file by bare name — so cmd runs it. /d skips
        // AutoRun scripts that would print into the log; /s keeps the quoting literal.
        return windows
            ? new AgentCliInstallPlan("cmd.exe", $"/d /s /c \"{shown}\"", problem, Shown: shown)
            : new AgentCliInstallPlan("npm", $"install -g {tool.NpmPackage}", problem);
    }

    /// <summary>
    /// The vendor's one-liner, run the way its docs say to type it: Windows PowerShell 5
    /// (every Windows has it) with -ExecutionPolicy Bypass for this one process only, or
    /// bash elsewhere. The screen shows the one-liner itself, so a person agreeing to the
    /// install sees exactly the command the vendor publishes.
    /// </summary>
    private static AgentCliInstallPlan PlanScriptInstall(AgentCliTool tool, bool windows)
    {
        var installer = tool.Name + " installer";
        var script = windows ? tool.WindowsInstallScript : tool.PosixInstallScript;
        if (string.IsNullOrWhiteSpace(script))
            return new AgentCliInstallPlan("", "", $"No installer is published for this OS. Install {tool.Name} yourself: {tool.DocsUrl}",
                InstallerName: installer);

        if (windows)
            return new AgentCliInstallPlan("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"",
                Shown: script, InstallerName: installer);

        var curlMissing = script.Contains("curl ") && Locate("curl", FreshPathEntries(false), DefaultExtensions(false)) is null
            ? $"curl is not available. Install curl first, or install {tool.Name} yourself: {tool.DocsUrl}"
            : null;
        return new AgentCliInstallPlan("/bin/bash", $"-c \"{script}\"", curlMissing, Shown: script, InstallerName: installer);
    }

    /// <summary>
    /// Run an install plan, reporting each output line as it arrives. Both streams are
    /// captured and merged because installers report progress on either and a person
    /// watching a long download needs to see something; stdin is redirected and closed so
    /// anything that still decides to ask a question fails fast rather than hanging.
    /// </summary>
    /// <returns>The installer's exit code, or -1 when it could not be started.</returns>
    public static async Task<int> RunInstallAsync(
        AgentCliInstallPlan plan,
        Action<string>? onOutput = null,
        CancellationToken cancellationToken = default)
    {
        if (!plan.CanRun)
        {
            onOutput?.Invoke(plan.Problem!);
            return -1;
        }

        // Store (MSIX) build: a process started the ordinary way would run inside the
        // package, and the global install would land in the package's private AppData store
        // instead of %APPDATA%\npm — invisible to every other terminal. DesktopAppBreakaway
        // starts it outside instead.
        if (DesktopAppBreakaway.IsPackagedProcess())
            return await DesktopAppBreakaway.RunCapturedAsync(
                $"\"{plan.Exe}\" {plan.Arguments}", onOutput, cancellationToken).ConfigureAwait(false);

        var psi = new ProcessStartInfo(plan.Exe, plan.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is { } line) onOutput?.Invoke(line); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) onOutput?.Invoke(line); };

        try
        {
            if (!process.Start())
            {
                onOutput?.Invoke($"Could not start {plan.Exe}.");
                return -1;
            }
        }
        catch (Exception ex)
        {
            onOutput?.Invoke($"Could not start {plan.Exe}: {ex.Message}");
            return -1;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { process.StandardInput.Close(); } catch { }

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            onOutput?.Invoke("Cancelled.");
            return -1;
        }

        return process.ExitCode;
    }
}
