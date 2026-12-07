using System.Collections;

namespace Agent.Common.Services;

/// <summary>
/// The environment a terminal tab's child process starts with.
///
/// <para><b>Why this is not just "inherit".</b> AgentZeroLite is a GUI process that
/// someone launched from somewhere — a shell, an IDE's terminal, another agent —
/// and it inherits that launcher's environment wholesale. Handing that straight to
/// a terminal child makes every tab pretend to be a continuation of whatever
/// happened to start the app. The symptom that found this: every terminal rendered
/// in one colour, because the app had been launched from a session with
/// <c>NO_COLOR=1</c> set and every CLI in every tab dutifully obeyed it.</para>
///
/// <para>This is the same thing terminal emulators all end up doing. VS Code has
/// <c>terminal.integrated.inheritEnv</c> and its own sanitizer; node-pty takes an
/// explicit <c>env</c> rather than defaulting to the parent's; projects embedding a
/// PTY strip host-specific variables like <c>NODE_CHANNEL_FD</c> for exactly this
/// reason — a stale IPC handle makes a child believe in a channel that is not
/// there.</para>
///
/// <para>So: inherit, then remove what described the <i>host</i> rather than the
/// child, then state what this terminal actually is.</para>
/// </summary>
public static class TerminalEnvironment
{
    /// <summary>What this terminal reports itself as, for CLIs that look.</summary>
    public const string TermProgram = "AgentZeroLite";

    /// <summary>
    /// Variables that describe the process that launched us and are actively
    /// misleading inside a fresh terminal.
    /// </summary>
    private static readonly string[] Drop =
    {
        // The monochrome bug. Honoured by chalk, Ink, and essentially every modern
        // CLI: set to anything non-empty and colour is off. Inheriting it from
        // whoever launched the GUI silenced colour in every tab.
        "NO_COLOR",

        // A stale IPC descriptor makes Node tools act as though a channel exists.
        "NODE_CHANNEL_FD",
        "NODE_OPTIONS",
        "BUN_WATCH_PID",

        // Another emulator's identity. A tab is this terminal, not the one the app
        // was started from.
        "TERM_SESSION_ID",
        "TERM_PROGRAM",
        "TERM_PROGRAM_VERSION",
        "TERMINAL_EMULATOR",
        "FIG_TERM",

        // "Running under an agent" (Claude Code sets AI_AGENT=claude-code_<ver>_agent for its commands). It names
        // whoever launched the GUI; a tab the person opens is not run by that agent (measured on macOS 0.29.1).
        "AI_AGENT",

        // A Debug GUI's data profile (AppPaths.UseProfile). It reaches the children the app
        // starts on purpose; a tab is the user's shell, where a release exe must open the
        // release's data.
        Agent.Common.Platform.AppPaths.ProfileVariable,
    };

    /// <summary>
    /// Prefixes dropped wholesale. An agent CLI marks its own children so they know
    /// they are nested; a terminal the user opened is not a nested anything, and
    /// inheriting the marker makes it behave like one — the visible tell was tabs
    /// reporting that transcript saving was off because of an inherited session
    /// marker.
    /// </summary>
    private static readonly string[] DropPrefixes =
    {
        "CLAUDE_CODE_",
        "CLAUDECODE",
        "CLAUDE_PID",
    };

    /// <summary>
    /// Build the child environment from <paramref name="source"/> (the current
    /// process's environment when null).
    /// </summary>
    public static SortedDictionary<string, string> Build(IDictionary? source = null)
    {
        // Windows environment blocks are case-insensitive and must be sorted by
        // name for CreateProcess to accept them.
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (DictionaryEntry entry in source ?? Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || key.Length == 0) continue;
            if (ShouldDrop(key)) continue;
            env[key] = entry.Value as string ?? "";
        }

        // xterm.js renders 24-bit colour, so say so. This is the convention the
        // termstandard/colors project documents and what kitty, Konsole and the
        // libvte emulators advertise.
        env["COLORTERM"] = "truecolor";
        env["TERM_PROGRAM"] = TermProgram;

        return env;
    }

    /// <summary>
    /// The POSIX reading of <see cref="Build"/> (M0033): names are case-sensitive
    /// (<c>Path</c> and <c>PATH</c> are two variables), and a GUI app launched from the
    /// Dock starts with almost nothing, so the terminal identity and a UTF-8 locale are
    /// filled in when absent.
    /// </summary>
    public static Dictionary<string, string> BuildPosix(IDictionary? source = null, Func<string, bool>? canList = null)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in source ?? Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || key.Length == 0) continue;
            if (ShouldDrop(key)) continue;
            env[key] = entry.Value as string ?? "";
        }
        env["COLORTERM"] = "truecolor";
        env["TERM_PROGRAM"] = TermProgram;
        env.TryAdd("TERM", "xterm-256color");
        if (!env.ContainsKey("LANG") && !env.ContainsKey("LC_ALL"))
            env["LANG"] = "en_US.UTF-8";
        // macOS's /bin/bash opens every interactive session with "The default interactive shell is
        // now zsh…". A bash tab is one the person chose; the notice is noise there. Their own value wins.
        env.TryAdd("BASH_SILENCE_DEPRECATION_WARNING", "1");
        if (env.TryGetValue("HOME", out var home) && RealHomeFromSandbox(home) is { } real)
        {
            // Only when the sandbox lets the tab read it. The Mac App Store build no longer holds a
            // home-wide file exception (App Review refused it, 2.4.5(i)), and a HOME the shell cannot
            // read is worse than the container: zsh and every CLI would fail on their own dotfiles.
            if ((canList ?? CanList)(real)) env["HOME"] = real;
            // The Homebrew prefix keeps its exception; a Dock-launched app has no PATH to it and the
            // container HOME has no ~/.zprofile to add it.
            // uv / pipx tools (hermes) — the build reads ~/.local/ through a read-only exception.
            PrependPath(env, real + "/.local/bin", ':');
            PrependPath(env, "/opt/homebrew/sbin", ':');
            PrependPath(env, "/opt/homebrew/bin", ':');
            // Claude Code keeps its per-uid temp dir at /tmp/claude-<uid> unless told otherwise, and
            // the sandbox denies /private/tmp — measured on 0.27.1: "EPERM: operation not permitted,
            // open '/tmp/claude-501'" and no session. The container's own tmp (the TMPDIR the system
            // gives a sandboxed app, 0700) is writable; with it Claude starts. Set after the
            // CLAUDE_CODE_* filter above on purpose: this one is the host's, not an inherited marker.
            var tmp = env.TryGetValue("TMPDIR", out var t) && t.Length > 0
                ? t
                : home.TrimEnd('/') + "/tmp/";
            env["CLAUDE_CODE_TMPDIR"] = tmp;
            // An update Claude Code installs from inside the sandbox is quarantined by macOS and cannot be
            // started from a tab again ("operation not permitted" — measured with agent-one installed from
            // the app). Updates happen in Terminal; the person's own value wins.
            env.TryAdd("DISABLE_AUTOUPDATER", "1");
        }
        return env;
    }

    /// <summary>
    /// The POSIX launch that hands the child exactly <paramref name="env"/>: <c>/usr/bin/env -i K=V … app args</c>.
    /// Porta.Pty lays the environment it is given over the GUI's own, so every variable <see cref="Build"/>
    /// dropped came back — measured on macOS, a tab of an app opened from a Claude Code terminal had
    /// <c>CLAUDE_CODE_CHILD_SESSION=1</c> beside the <c>CLAUDE_CODE_TMPDIR</c> set here, and Claude in it said
    /// transcript saving was off. <c>env</c> execs the program in place, so the pid the host reports is still
    /// the program's.
    /// </summary>
    public static (string App, string[] Args) ExactEnvironmentLaunch(
        string app, IEnumerable<string> args, IEnumerable<KeyValuePair<string, string>> env, string envTool = "/usr/bin/env")
    {
        var list = new List<string> { "-i" };
        foreach (var (key, value) in env.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            // A name with '=' cannot be expressed (env would split it differently); such a name is not a
            // valid variable anyway.
            if (string.IsNullOrEmpty(key) || key.Contains('=')) continue;
            list.Add(key + "=" + value);
        }
        list.Add(app);
        list.AddRange(args);
        return (envTool, list.ToArray());
    }

    private static bool CanList(string dir)
    {
        try { using var e = Directory.EnumerateFileSystemEntries(dir).GetEnumerator(); e.MoveNext(); return true; }
        catch { return false; }
    }

    /// <summary>
    /// The person's home when <paramref name="home"/> is a macOS App Sandbox container
    /// (<c>/Users/x/Library/Containers/&lt;bundle id&gt;/Data</c>), else null. The Mac App Store
    /// build runs sandboxed and the system points HOME at the container; a tab's shell would
    /// then skip ~/.zshrc and Claude Code would look for ~/.claude there — measured, a fresh
    /// prompt with no PATH from the person's profile. The build's home-relative file exception
    /// lets the tab use the real home, so the tab gets it back.
    /// </summary>
    public static string? RealHomeFromSandbox(string home)
    {
        const string marker = "/Library/Containers/";
        var at = home.IndexOf(marker, StringComparison.Ordinal);
        if (at <= 0) return null;
        var rest = home[(at + marker.Length)..].TrimEnd('/');
        var slash = rest.IndexOf('/');
        return slash > 0 && rest[(slash + 1)..] == "Data" ? home[..at] : null;
    }

    /// <summary>
    /// Put <paramref name="dir"/> first on the PATH — what the WPF host achieves with a
    /// <c>cmd /c "set PATH=…"</c> wrapper. Keeps whatever spelling of the name the
    /// environment already uses (<c>Path</c> on Windows).
    /// </summary>
    public static void PrependPath(IDictionary<string, string> env, string dir, char? separator = null)
    {
        var sep = separator ?? Path.PathSeparator;
        // Exact "PATH" first: a case-sensitive (POSIX) environment can carry both "Path"
        // and "PATH", and dictionary order is not stable across processes.
        var key = env.ContainsKey("PATH")
            ? "PATH"
            : env.Keys.FirstOrDefault(k => string.Equals(k, "PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
        env.TryGetValue(key, out var current);
        env[key] = string.IsNullOrEmpty(current) ? dir : dir + sep + current;
    }

    public static bool ShouldDrop(string name)
    {
        foreach (var d in Drop)
            if (string.Equals(name, d, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var p in DropPrefixes)
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// The block CreateProcess wants: <c>NAME=VALUE\0</c> repeated, then a final
    /// <c>\0</c>. Entries with an empty name, or the <c>=C:</c> drive-current-
    /// directory pseudo-variables, are skipped — an empty name terminates the block
    /// early and truncates everything after it.
    /// </summary>
    public static string ToBlock(IEnumerable<KeyValuePair<string, string>> env)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var (key, value) in env)
        {
            if (string.IsNullOrEmpty(key) || key[0] == '=') continue;
            sb.Append(key).Append('=').Append(value).Append('\0');
        }
        sb.Append('\0');
        return sb.ToString();
    }
}
