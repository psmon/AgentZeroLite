using System.Text.RegularExpressions;

namespace AgentOne.Agent;

/// <summary>
/// A command-line program this turn wrote and nothing ran.
///
/// Measured (2026-12-26, PDSA cycle 9, third run): asked to build a tool that plays the game and to play a few games
/// with it, the model wrote a 393-byte "runner" that only printed a line — and crashed on its second line, mixing
/// <c>import</c> with <c>require</c>. It was never run, the decision AI was never called, and the answer reported the
/// tool as created with the playing left as "next steps". Every other check passed: the files existed, the page had
/// been looked at, and no test had failed because none had run.
/// </summary>
public static partial class UnrunScript
{
    public const int MaxHolds = 2;

    /// <summary>The programs in <paramref name="wrote"/> that no command of this turn named and no other written file uses.</summary>
    public static IReadOnlyList<string> Find(string root, IEnumerable<string> wrote, IReadOnlyCollection<string> commands)
    {
        Dictionary<string, string> texts = new(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in wrote)
            try
            {
                var full = Path.GetFullPath(Path.Combine(root, rel));
                if (!texts.ContainsKey(rel) && File.Exists(full) && new FileInfo(full).Length < 1_000_000) texts[rel] = File.ReadAllText(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }

        return texts.Where(f => IsProgram(f.Key, f.Value)
                                && !Ran(root, f.Key, commands)
                                && !texts.Any(o => o.Key != f.Key && !IsProse(o.Key)
                                                   && o.Value.Contains(Path.GetFileNameWithoutExtension(f.Key), StringComparison.OrdinalIgnoreCase)))
            .Select(f => f.Key).ToList();
    }

    /// <summary>Named by a command (with or without its extension: <c>python -m pkg.tool</c>), or by the package script one ran.</summary>
    private static bool Ran(string root, string script, IReadOnlyCollection<string> commands)
    {
        var stem = Path.GetFileNameWithoutExtension(script);
        if (commands.Any(c => c.Contains(stem, StringComparison.OrdinalIgnoreCase))) return true;
        if (!commands.Any(c => PackageScript().IsMatch(c))) return false;
        for (var dir = Path.GetDirectoryName(script); dir is not null; dir = dir.Length == 0 ? null : Path.GetDirectoryName(dir))
        {
            var package = Path.Combine(root, dir, "package.json");
            if (File.Exists(package)) return File.ReadAllText(package).Contains(stem, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>Whether a file is a program started from a command line; a page's module, a test spec and a config are not.</summary>
    internal static bool IsProgram(string path, string text)
    {
        if (RunnerOwned().IsMatch(Path.GetFileName(path))) return false;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".js" or ".mjs" or ".cjs" => NodeOnly().IsMatch(text) && !ExportsSomething().IsMatch(text),
            ".py" => text.Contains("__main__", StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>An answer that says itself that the program was not run is honest, and goes out.</summary>
    public static bool Admits(string answer) => SaysNotRun().IsMatch(answer);

    public static string Note(IReadOnlyList<string> scripts, int holds) => holds == 0
        ? $"[check] This turn wrote {string.Join(", ", scripts)} and never ran it, so nobody knows whether it starts, let alone " +
          "does what was asked. A template or a plan for later is not the tool: read it once, finish what is missing, run it " +
          "with run_command, fix what fails, and answer with what its output showed. If it must not or cannot be run here, " +
          "say plainly in the answer that it was not run, and why."
        : $"[check] {string.Join(", ", scripts)} has still not been run. Run it now with run_command, or write in the answer that " +
          "it was not run and why. Do not report it as working or complete.";

    public static string Fact(IReadOnlyList<string> scripts) => $"written this turn but never run: {string.Join(", ", scripts)}";

    [GeneratedRegex(@"\b(?:npm|pnpm|yarn|bun)\b|node\s+--run\b", RegexOptions.IgnoreCase)]
    private static partial Regex PackageScript();

    private static bool IsProse(string path) => Path.GetExtension(path).ToLowerInvariant() is ".md" or ".txt" or ".jsonl" or ".log";

    [GeneratedRegex(@"\.(?:spec|test|config)\.|^(?:conftest|setup)\.py$|^test_.*\.py$", RegexOptions.IgnoreCase)]
    private static partial Regex RunnerOwned();

    // What only a Node program has: a built-in module, require, process, or a browser driver.
    [GeneratedRegex("""\brequire\s*\(|\bprocess\.(?:argv|exit|env|stdout)\b|\bfrom\s*['"](?:node:[\w/]+|fs|path|os|http|https|child_process|url|playwright|puppeteer)(?:/[\w/]+)?['"]""")]
    private static partial Regex NodeOnly();

    [GeneratedRegex(@"\bmodule\.exports\b|\bexports\.\w|^\s*export\s", RegexOptions.Multiline)]
    private static partial Regex ExportsSomething();

    [GeneratedRegex(@"실행(?:은|을|를|하지|해\s*보지|되지|해보지)?\s*(?:하지\s*)?(?:않았|못했|못\s*했)|실행\s*(?:안|못)\s*(?:했|함)|미실행|(?:not|never|n't)\s+(?:been\s+|yet\s+|actually\s+)*(?:run|ran|executed)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SaysNotRun();
}
