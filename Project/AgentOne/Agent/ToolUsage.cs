using System.Text.RegularExpressions;

namespace AgentOne.Agent;

/// <summary>
/// Whether a tool is being run from memory or from something read. Measured (2026-12-18, PDSA cycle 5, turn B):
/// the survey listed a globally installed test runner, and agent-one ran it the way it remembered —
/// <c>npx playwright test</c> — five times into "Cannot find module", without once asking the tool for its help,
/// opening a document on the machine or searching the error. It had looked at WHAT is here and never at HOW it is
/// used here. Nothing in this class knows any tool's usage: it only tells reading from not reading.
/// </summary>
public static partial class ToolUsage
{
    /// <summary>Failures of one unlearned program before the note goes out (once a program).</summary>
    public const int FailuresBeforeNote = 2;

    /// <summary>
    /// The program a command runs, as a key ("npx playwright", "python -m pytest", "ffmpeg"); null for what has no
    /// usage of its own to learn — a shell builtin, the workspace's own script run by an interpreter, a package
    /// manager's script alias.
    /// </summary>
    public static string? Program(string command)
    {
        foreach (var statement in Statements().Split(command))
        {
            var tokens = statement.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var at = 0;
            // PowerShell's call operator and a leading env assignment are not the program.
            while (at < tokens.Length && (tokens[at] is "&" or "." || tokens[at].StartsWith("$env:", StringComparison.OrdinalIgnoreCase)
                                          || EnvAssignment().IsMatch(tokens[at]))) at++;
            if (at >= tokens.Length) continue;

            var name = Bare(tokens[at]);
            if (name.Length == 0 || Moves.Contains(name)) continue;
            if (Builtins.Contains(name) || name.Contains('-') && PowerShellVerb().IsMatch(name)) return null;

            var rest = tokens.Skip(at + 1).ToArray();
            if (Runners.Contains(name))
            {
                var package = rest.FirstOrDefault(t => !t.StartsWith('-'));
                return package is null ? null : $"npx {Bare(package)}";
            }
            if (name is "python" or "python3" or "py")
            {
                var m = Array.IndexOf(rest, "-m");
                return m >= 0 && m + 1 < rest.Length ? $"python -m {rest[m + 1].ToLowerInvariant()}" : null;
            }
            // An interpreter running a file: the failure is the file's, not the interpreter's.
            if (Interpreters.Contains(name) || PackageManagers.Contains(name)) return null;
            return name;
        }
        return null;
    }

    /// <summary>
    /// The words a call may have learned usage about: a help request names its program, a read names its path, a
    /// search names its query. Empty for a call that reads nothing about a tool.
    /// </summary>
    public static IEnumerable<string> Learned(ToolCall call)
    {
        var source = call.Tool switch
        {
            "run_command" when HelpRequest().IsMatch(call.Arg("command")) => call.Arg("command"),
            "read_file" or "grep" or "find_files" or "list_files" => call.Arg("path") + " " + call.Arg("text") + " " + call.Arg("pattern"),
            "web_search" => call.Arg("query"),
            "web_read" or "browser_open" => call.Arg("url"),
            "cli_guide" or "find_tool" => call.Arg("name"),
            _ => ""
        };
        return Words(source);
    }

    /// <summary>Whether any of <paramref name="learned"/> names <paramref name="program"/>.</summary>
    public static bool Knows(string program, IReadOnlySet<string> learned) =>
        Words(program).Where(w => w is not ("npx" or "python")).Any(learned.Contains);

    /// <summary>The note for a program that keeps failing with nothing read about it.</summary>
    public static string Note(string program, int failures) =>
        $"[check] `{program}` has now failed {failures} times, and nothing in this turn shows you reading how it is used ON THIS " +
        "MACHINE — you are running it from memory. Memory of a tool is a guess about another machine and another version. " +
        "How it is used here can be found, and finding it is the next step, before any other edit or rerun: ask the tool " +
        "itself (its --help, and the help of the sub-command you use); read what is on disk about it (the package's own " +
        "folder and README where survey_tools or find_tool located it, a skill file another agent wrote for this job); " +
        "web_search the exact error text. Then run the SMALLEST thing that can fail — one command or a three-line file — " +
        "and build on it only once that works. If it cannot work from here, choose another tool that is already here.";

    /// <summary>A long test written before anything has run: a note for the write's result, or null.</summary>
    public static string? UnprovenNote(string path, string content)
    {
        if (!TestFile().IsMatch(path.Replace('\\', '/'))) return null;
        var lines = content.Count(c => c == '\n') + 1;
        if (lines < 30) return null;
        return $"[note] {lines} lines of test are now written, and no test has run in this turn yet. Whether the tool this file " +
               "needs can even start from this folder is still unknown — if it cannot, all of it waits on that. Before " +
               "growing it: run the smallest thing that can fail (one file, one check) and see it pass or fail for the right reason.";
    }

    private static IEnumerable<string> Words(string text) =>
        WordSplit().Split(text.ToLowerInvariant()).Where(w => w.Length >= 3 && !Stop.Contains(w));

    private static string Bare(string token)
    {
        var name = token.Trim('"', '\'', '(', ')').Replace('\\', '/');
        // A path that names a file under the workspace is a script, kept whole so an interpreter check can see it.
        name = name[(name.LastIndexOf('/') + 1)..].ToLowerInvariant();
        foreach (var ext in (string[])[".exe", ".cmd", ".bat", ".ps1"])
            if (name.EndsWith(ext, StringComparison.Ordinal)) name = name[..^ext.Length];
        // "@playwright/test@1.2" was cut at the slash above; a version suffix goes too.
        var version = name.IndexOf('@', 1);
        return version > 0 ? name[..version] : name;
    }

    private static readonly HashSet<string> Moves = new(StringComparer.Ordinal)
        { "cd", "pushd", "popd", "set-location", "push-location", "pop-location", "sl", "chdir" };

    private static readonly HashSet<string> Runners = new(StringComparer.Ordinal) { "npx", "bunx", "pnpx", "uvx", "pipx" };

    private static readonly HashSet<string> Interpreters = new(StringComparer.Ordinal)
        { "node", "bun", "deno", "pwsh", "powershell", "bash", "sh", "zsh", "cmd", "ruby", "perl", "php", "java", "dotnet", "go", "cargo" };

    private static readonly HashSet<string> PackageManagers = new(StringComparer.Ordinal)
        { "npm", "pnpm", "yarn", "pip", "pip3", "uv", "winget", "choco", "scoop", "brew", "apt", "apt-get" };

    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "ls", "dir", "cat", "type", "echo", "mkdir", "md", "rm", "del", "rmdir", "cp", "copy", "mv", "move", "ren", "touch",
        "pwd", "where", "which", "sleep", "timeout", "start", "kill", "taskkill", "tasklist", "ps", "find", "grep", "head",
        "tail", "sort", "wc", "tee", "true", "false", "exit", "if", "for", "foreach", "while", "try", "git", "curl", "wget",
        "tar", "unzip", "test", "set", "export", "setx", "write-host", "write-output"
    };

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
        { "help", "the", "and", "for", "how", "use", "usage", "with", "from", "error", "http", "https", "www", "com", "node_modules", "readme" };

    // Statement breaks of both shells; a pipe continues the first program's statement, so it is not one.
    [GeneratedRegex(@";|&&|\|\||\r?\n")]
    private static partial Regex Statements();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*=")]
    private static partial Regex EnvAssignment();

    [GeneratedRegex(@"^(?:get|set|new|remove|test|start|stop|copy|move|rename|select|where|foreach|out|invoke|add|clear|import|export|convertto|convertfrom|join|split|resolve|wait|measure|sort|format|write|read|push|pop)-", RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellVerb();

    [GeneratedRegex(@"(?:^|\s)(?:--help|-h|-\?|/\?|help|--usage|man)(?:\s|$)|\bGet-Help\b", RegexOptions.IgnoreCase)]
    private static partial Regex HelpRequest();

    [GeneratedRegex(@"(?:^|/)[\w.-]*(?:\.spec\.|\.test\.|\be2e\b|(?:^|/)test_|_test\.)[\w.-]*$|(?:^|/)(?:tests?|e2e|specs?)/[\w.-]+\.(?:c?js|mjs|ts|py|ps1|sh)$", RegexOptions.IgnoreCase)]
    private static partial Regex TestFile();

    [GeneratedRegex(@"[^a-z0-9_]+")]
    private static partial Regex WordSplit();
}
