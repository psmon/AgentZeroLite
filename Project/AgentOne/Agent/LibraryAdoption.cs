using System.Text.RegularExpressions;

namespace AgentOne.Agent;

/// <summary>
/// Adopting a well-known library instead of hand-writing what it does, and reading its documentation before using it.
///
/// Measured (2026-12-18, PDSA cycles 5-7, "make a 3D Tetris in the browser"): in eight turns the model never called
/// web_search or web_read. Each turn drew 3D by hand — CSS 3D transforms once (the blocks looked solid), a 63-line
/// canvas projection written from memory the next time (flat diamonds, the vertical axis upside down so ↓ moved a
/// piece up). Which way it went was the luck of the run, not the changes the cycles made. No library is named here or
/// in the prompts: which one is chosen comes from what the search finds.
/// </summary>
public static partial class LibraryAdoption
{
    /// <summary>
    /// The capability a request needs that well-known libraries already do (3D rendering, physics, charts, maps), or
    /// null. Read from the person's words, so it is the request's need and not the model's plan.
    /// </summary>
    public static string? Area(string? request)
    {
        if (string.IsNullOrWhiteSpace(request)) return null;
        if (ThreeD().IsMatch(request)) return "3D rendering";
        if (Physics().IsMatch(request)) return "physics";
        if (Charts().IsMatch(request)) return "charts";
        if (Maps().IsMatch(request)) return "maps";
        return null;
    }

    /// <summary>A file that is part of a page (markup, script, style), not a test.</summary>
    public static bool IsPageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".html" or ".htm" or ".js" or ".mjs" or ".ts" or ".jsx" or ".tsx" or ".css" or ".vue" or ".svelte"))
            return false;
        return !TestPath().IsMatch(path.Replace('\\', '/'));
    }

    /// <summary>
    /// The note that goes with the first page file a turn writes when the request needs <paramref name="area"/> and
    /// nothing was searched or read on the web before it. Said once a turn.
    /// </summary>
    public static string HandmadeNote(string area, int searches, int reads) =>
        $"[note] This request needs {area}, which well-known libraries already do well, and this is the turn's first page " +
        $"file with no research before it (web_search {searches}, web_read {reads}). Do not write the {area} part " +
        $"yourself: web_search for the well-known libraries that do {area}, web_read the official getting-started of the " +
        "one you pick, and build on it the way its documentation shows — its version and how a page loads it. Your own " +
        "code is the rules of the program, not what the library is for. Then say in the answer what you adopted and why.";

    /// <summary>
    /// The libraries the written page files load from outside this turn's own writing: a URL (a CDN, an import map), a
    /// package under node_modules or a bare import, or a file in a lib/vendor folder the turn did not write.
    /// </summary>
    public static IReadOnlyList<string> Loaded(string root, IEnumerable<string> wrote)
    {
        var found = new List<string>();
        var written = new HashSet<string>(wrote.Select(w => w.Replace('\\', '/').TrimStart('.', '/')), StringComparer.OrdinalIgnoreCase);
        foreach (var rel in written)
        {
            var ext = Path.GetExtension(rel).ToLowerInvariant();
            if (ext is not (".html" or ".htm" or ".js" or ".mjs" or ".ts" or ".jsx" or ".tsx")) continue;
            if (TestPath().IsMatch(rel)) continue;
            string text;
            try
            {
                var file = Path.GetFullPath(Path.Combine(root, rel));
                if (!File.Exists(file)) continue;
                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { continue; }

            var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
            foreach (Match m in Reference().Matches(text))
            {
                var spec = m.Groups["spec"].Value.Trim();
                var fromImport = !m.Value.StartsWith("<", StringComparison.Ordinal);
                if (Name(spec, dir, written, fromImport) is { Length: > 0 } name && !found.Contains(name, StringComparer.OrdinalIgnoreCase))
                    found.Add(name);
            }
        }
        return found;
    }

    /// <summary>
    /// A library's name from how a page refers to it, or null when the reference is the page's own code: a URL's
    /// package (unpkg / jsdelivr <c>pkg@ver</c>, cdnjs <c>ajax/libs/name</c>, else the file's stem), a bare import's
    /// package, a node_modules path's package, a lib/vendor file the turn did not write.
    /// </summary>
    internal static string? Name(string spec, string fromDir, IReadOnlySet<string> written, bool fromImport = true)
    {
        if (spec.Length == 0 || spec.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        var url = spec.StartsWith("//", StringComparison.Ordinal) ? "https:" + spec : spec;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            if (uri.IsLoopback) return null;
            var path = uri.AbsolutePath;
            if (CdnPackage().Match(path) is { Success: true } pkg) return pkg.Groups["name"].Value;
            if (CdnJs().Match(path) is { Success: true } js) return js.Groups["name"].Value;
            var stem = Stem(Path.GetFileName(path));
            return stem.Length > 0 ? stem : uri.Host;
        }
        var slashed = spec.Replace('\\', '/');
        if (slashed.Contains("node_modules/", StringComparison.OrdinalIgnoreCase))
        {
            var after = slashed[(slashed.LastIndexOf("node_modules/", StringComparison.OrdinalIgnoreCase) + 13)..];
            return Package(after);
        }
        // A bare import specifier ("three", "three/addons/…", "@scope/pkg") is a package resolved by an import map or a
        // bundler — a module cannot import its own files without ./ or /. A script src of "js/game.js" is a relative file.
        if (fromImport && !slashed.StartsWith('.') && !slashed.StartsWith('/') && !slashed.Contains(':') && !Path.HasExtension(slashed.Split('/')[0]))
            return NodeBuiltIn.Contains(slashed.Split('/')[0]) ? null : Package(slashed);
        // A local file in a lib / vendor folder that this turn did not write is someone else's code.
        if (VendorFolder().IsMatch(slashed))
        {
            var joined = Normalize(fromDir.Length == 0 ? slashed : fromDir + "/" + slashed);
            if (!written.Contains(joined)) return Stem(Path.GetFileName(slashed));
        }
        return null;
    }

    // Part of Node itself, not a library to adopt. Measured (2026-12-26): `import fs from 'fs'` in a test tool held the
    // answer in both reruns of PDSA cycle 9, asking for the "official getting-started" of fs.
    private static readonly HashSet<string> NodeBuiltIn = new(StringComparer.Ordinal)
    {
        "assert", "async_hooks", "buffer", "child_process", "cluster", "console", "crypto", "dgram", "dns", "events", "fs",
        "http", "http2", "https", "inspector", "module", "net", "os", "path", "perf_hooks", "process", "querystring",
        "readline", "stream", "string_decoder", "timers", "tls", "tty", "url", "util", "v8", "vm", "worker_threads", "zlib",
    };

    /// <summary>The loaded libraries no page or search result of this turn mentions by name.</summary>
    public static IReadOnlyList<string> Unread(IEnumerable<string> loaded, IEnumerable<string> readSources)
    {
        var sources = readSources.Select(Squash).ToList();
        return loaded.Where(lib => Squash(lib) is { Length: > 0 } key && !sources.Any(s => s.Contains(key, StringComparison.Ordinal))).ToList();
    }

    /// <summary>The [check] text for an answer whose pages load libraries this turn never read about.</summary>
    public static string UnreadNote(IReadOnlyList<string> libs) =>
        $"[check] The page loads {string.Join(", ", libs)}, and this turn read none of its documentation. A library's API " +
        "and the way a page loads it change between versions; code written from memory is how a page ends up blank or a " +
        "module import fails. web_search for its official getting-started, web_read it, hold every load line and call you " +
        "wrote against it, fix what differs, then answer — naming what you adopted, its version, how it is loaded, and why.";

    private static string Package(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        var name = parts[0].StartsWith('@') && parts.Length > 1 ? parts[0] + "/" + parts[1] : parts[0];
        var at = name.IndexOf('@', 1);
        return at > 0 ? name[..at] : name;
    }

    private static string Stem(string file)
    {
        var stem = file;
        foreach (var suffix in new[] { ".js", ".mjs", ".cjs", ".css", ".min", ".module", ".umd", ".esm", ".prod", ".development", ".production" })
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) stem = stem[..^suffix.Length];
        foreach (var suffix in new[] { ".min", ".module", ".umd", ".esm" })
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) stem = stem[..^suffix.Length];
        return stem;
    }

    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }

    /// <summary>Lower case letters and digits only, with a trailing "js" dropped: three.js, threejs and three match.</summary>
    private static string Squash(string text)
    {
        var s = new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return s.Length > 4 && s.EndsWith("js", StringComparison.Ordinal) ? s[..^2] : s;
    }

    [GeneratedRegex(@"\b3\s?D\b|입체|원근|WebGL|three[- ]dimensional", RegexOptions.IgnoreCase)]
    private static partial Regex ThreeD();

    [GeneratedRegex(@"물리\s*(?:엔진|시뮬)|physics", RegexOptions.IgnoreCase)]
    private static partial Regex Physics();

    [GeneratedRegex(@"차트|\bcharts?\b|\bplots?\b|그래프를?\s*(?:그려|그리|보여)", RegexOptions.IgnoreCase)]
    private static partial Regex Charts();

    [GeneratedRegex(@"지도에|지도를|지도\s*(?:위|앱|페이지)|interactive maps?|\bmap view\b", RegexOptions.IgnoreCase)]
    private static partial Regex Maps();

    // <script src="…">, <link href="….css"> is not a library load the docs check needs; import … from "…", import("…"),
    // and an import map's values ("name": "https://…").
    [GeneratedRegex("""<script\b[^>]*\bsrc\s*=\s*["'](?<spec>[^"']+)["']|\bimport\s+(?:[\w*{}\s,$]+\s+from\s+)?["'](?<spec>[^"']+)["']|\bimport\s*\(\s*["'](?<spec>[^"']+)["']\s*\)|["'][\w@./-]+["']\s*:\s*["'](?<spec>(?:https?:)?//[^"']+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex Reference();

    [GeneratedRegex(@"/npm/(?<name>@?[\w.-]+(?:/[\w.-]+)?)@|^/(?<name>@[\w.-]+/[\w.-]+|[\w.-]+)@[\w.^~-]+", RegexOptions.IgnoreCase)]
    private static partial Regex CdnPackage();

    [GeneratedRegex(@"/ajax/libs/(?<name>[\w.-]+)/", RegexOptions.IgnoreCase)]
    private static partial Regex CdnJs();

    [GeneratedRegex(@"(?:^|/)(?:lib|libs|vendor|vendors|third[_-]?party)/", RegexOptions.IgnoreCase)]
    private static partial Regex VendorFolder();

    [GeneratedRegex(@"\.(?:spec|test)\.|(?:^|/)(?:tests?|e2e|specs?|__tests__)/|(?:^|/)test_|_test\.", RegexOptions.IgnoreCase)]
    private static partial Regex TestPath();
}
