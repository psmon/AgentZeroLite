using System.Text.RegularExpressions;

namespace AgentOne.Tools;

/// <summary>
/// Whether a JavaScript module just written still fits the ones around it: every name imported from a relative path
/// is exported there, in both directions.
///
/// Measured (2026-12-26, PDSA cycle 9 again): <c>webmcp.js</c> was rewritten to export <c>setupWebMCP</c> while
/// <c>game.js</c> still imported <c>WebMCP</c> from it. One missing export stops every module of the page, so a game
/// that had just been played stopped loading. Each file parsed, the test only said "Failed to detect WebMCP", and the
/// turn ended reporting a timing problem.
///
/// Half-done changes are normal, so this is a note, never a failure. What cannot be read for certain — CommonJS,
/// <c>export *</c>, destructured exports, a file not written yet — is not mentioned.
/// </summary>
public static partial class ModuleLinks
{
    private const int MaxFiles = 300;
    private const int MaxBytes = 500_000;
    private static readonly string[] SkippedFolders = ["node_modules", ".git", "dist", "build", "bin", "obj"];

    /// <summary>A note to append to the write's result when a name does not connect, or null.</summary>
    public static string? Note(string root, string relativePath)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!IsModule(full) || Read(full) is not { } text) return null;

            List<string> broken = [];
            foreach (var (names, target) in Imports(full, text))
                if (target != full && Read(target) is { } targetText)
                    AddMissing(broken, root, full, target, names, targetText);

            // The files that import this one: a page's modules sit beside it or one folder up.
            foreach (var other in Around(root, full))
                if (other != full && Read(other) is { } otherText)
                    foreach (var (names, target) in Imports(other, otherText))
                        if (target == full) AddMissing(broken, root, other, full, names, text);

            return broken.Count == 0 ? null
                : "[note] The file was written, but these imports have no matching export:\n" +
                  string.Join("\n", broken.Distinct().Take(6).Select(b => "- " + b)) +
                  "\nOne missing export stops the WHOLE page or script from loading, so nothing else in it will run. " +
                  "Change the import or the export so the names match before you run or test it.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static void AddMissing(List<string> broken, string root, string importer, string target, List<string> names, string targetText)
    {
        if (Exports(targetText) is not { } exports) return;
        var missing = names.Where(n => !exports.Contains(n)).ToList();
        if (missing.Count == 0) return;
        var has = exports.Count == 0 ? "nothing" : string.Join(", ", exports.Order(StringComparer.Ordinal).Take(12));
        broken.Add($"{Show(root, importer)} imports {string.Join(", ", missing)} from {Show(root, target)}, which exports {has}");
    }

    private static string Show(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/');

    private static bool IsModule(string path) => Path.GetExtension(path).ToLowerInvariant() is ".js" or ".mjs";

    private static string? Read(string full) =>
        File.Exists(full) && new FileInfo(full).Length <= MaxBytes ? File.ReadAllText(full) : null;

    private static IEnumerable<string> Around(string root, string full)
    {
        var folder = Path.GetDirectoryName(full)!;
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!string.Equals(Path.TrimEndingDirectorySeparator(folder), top, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(folder) is { } parent) folder = parent;

        Stack<string> pending = new([folder]);
        var seen = 0;
        while (pending.TryPop(out var next))
        {
            foreach (var file in Directory.EnumerateFiles(next))
            {
                if (!IsModule(file)) continue;
                if (++seen > MaxFiles) yield break;
                yield return file;
            }
            foreach (var sub in Directory.EnumerateDirectories(next))
                if (!SkippedFolders.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)
                    && !File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint)) pending.Push(sub);
        }
    }

    /// <summary>The names each static import of a relative .js/.mjs file asks for; a namespace import asks for none.</summary>
    internal static IEnumerable<(List<string> Names, string Target)> Imports(string file, string text)
    {
        foreach (Match m in ImportLine().Matches(text))
        {
            var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, m.Groups["from"].Value.Split('?', '#')[0]));
            if (!IsModule(target)) continue;

            var clause = m.Groups["clause"].Value;
            List<string> names = [];
            var open = clause.IndexOf('{');
            if (open >= 0)
                foreach (var item in clause[(open + 1)..].TrimEnd().TrimEnd('}').Split(','))
                    if (Identifier().Match(item) is { Success: true } name) names.Add(name.Value);
            var head = (open >= 0 ? clause[..open] : clause).Split(',')[0].Trim();
            if (head.Length > 0 && !head.StartsWith('*')) names.Add("default");
            if (names.Count > 0) yield return (names, target);
        }
    }

    /// <summary>The names a module exports; null when they cannot be read for certain.</summary>
    internal static HashSet<string>? Exports(string text)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (Match m in ExportWord().Matches(text))
        {
            var rest = text[(m.Index + m.Length)..];
            var line = rest.Split('\n', 2)[0].TrimEnd();
            if (rest.StartsWith("default", StringComparison.Ordinal)) names.Add("default");
            else if (rest.StartsWith('*'))
            {
                if (StarAs().Match(rest) is not { Success: true } star) return null;
                names.Add(star.Groups[1].Value);
            }
            else if (rest.StartsWith('{'))
            {
                var close = rest.IndexOf('}');
                if (close < 0) return null;
                foreach (var item in rest[1..close].Split(','))
                    if (Identifier().Matches(item) is { Count: > 0 } words) names.Add(words[^1].Value);
            }
            else if (Declared().Match(rest) is { Success: true } declared) names.Add(declared.Groups[1].Value);
            else if (Variable().Match(rest) is { Success: true } variable)
            {
                // Several on one line are all taken — one too many hides a problem, one too few invents one.
                if (line.EndsWith(',') || line[variable.Length..].TrimStart() is "" or ['{' or '[', ..]) return null;
                foreach (Match word in Identifier().Matches(line[variable.Length..])) names.Add(word.Value);
            }
        }
        return names.Count == 0 && CommonJs().IsMatch(text) ? null : names;
    }

    [GeneratedRegex("""^[ \t]*import\s+(?<clause>[^'"`;()]+?)\s*from\s*(['"])(?<from>\.{1,2}/[^'"\r\n]+)\1""", RegexOptions.Multiline)]
    private static partial Regex ImportLine();

    [GeneratedRegex(@"(?<![\w$.])export\s*(?=[\s{*])\s*")]
    private static partial Regex ExportWord();

    [GeneratedRegex(@"^\*\s*as\s+([\w$]+)")]
    private static partial Regex StarAs();

    [GeneratedRegex(@"^(?:async\s+)?(?:function\s*\*?|class)\s*([\w$]+)")]
    private static partial Regex Declared();

    [GeneratedRegex(@"^(?:const|let|var)\b")]
    private static partial Regex Variable();

    [GeneratedRegex(@"[\p{L}_$][\p{L}\p{N}_$]*")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\bmodule\.exports\b|\bexports\.")]
    private static partial Regex CommonJs();
}
