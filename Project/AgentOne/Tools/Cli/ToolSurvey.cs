using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AgentOne.Tools.Cli;

/// <summary>One thing the survey found: what it is called, what it is said to do, where it is.</summary>
/// <param name="Kind">"verb", "cli", "node-package", "browser", "skill", "mcp-server", "runtime".</param>
public sealed record SurveyItem(string Kind, string Name, string About, string Where);

/// <summary>What <see cref="ToolSurvey.Gather"/> saw, before it is put into words.</summary>
public sealed record SurveyData(
    string Os,
    string Shell,
    IReadOnlyList<SurveyItem> Runtimes,
    IReadOnlyList<SurveyItem> Verbs,
    IReadOnlyList<(string Folder, IReadOnlyList<string> Commands)> Path,
    IReadOnlyList<SurveyItem> NodePackages,
    IReadOnlyList<SurveyItem> Browsers,
    string? Debugging,
    IReadOnlyList<SurveyItem> Skills,
    IReadOnlyList<SurveyItem> McpServers);

/// <summary>Where the survey looks and what it may run; a test replaces the parts that depend on this machine.</summary>
public sealed record SurveyProbes(
    ToolSearch Search,
    string? Root,
    IReadOnlyList<string> ClaudeHomes,
    Func<string, string?> VersionOf,
    Func<string?> DebuggingPort,
    IReadOnlyList<string> BrowserPaths,
    string Os,
    string Shell);

/// <summary>
/// <c>survey_tools</c>: what this machine already has for a job — asked before anything is chosen, installed or
/// written. It reports facts and stops there: which tools exist, where, in what version, and who else has used
/// what. How to use one of them the model finds out itself (its <c>--help</c>, the skill file that documents it,
/// the web), and proves with a small example.
///
/// Measured (2026-12-17/18, PDSA cycle 4, "make a Tetris and e2e-test it", four turns): no turn got its browser
/// test to start. The machine had a browser CLI on PATH, the test library installed globally, agent-one's own
/// browser verbs and a Claude skill documenting browser e2e — and each turn wrote an import by name, got "cannot
/// find package", and reworded the import and the config file up to 17 runs in a row. Nothing had looked at what
/// was there. The operator's rule for what came next: do not hand the agent the tool's usage; make it able to
/// survey the environment, see what other agents on the machine already use, and choose what fits — installing
/// a second copy of something that is already here is waste.
/// </summary>
public static class ToolSurvey
{
    public const int MaxChars = 11_000;
    private const int PerFolder = 14, MaxPackages = 60, MaxSkills = 40, MaxMatches = 30;

    /// <summary>The survey for this machine and workspace, as the model reads it.</summary>
    public static string Report(string keywords, string? root, string? debuggingUrl = null) =>
        Render(Gather(DefaultProbes(root, debuggingUrl)), keywords);

    public static SurveyProbes DefaultProbes(string? root, string? debuggingUrl = null)
    {
        var search = root is null
            ? new ToolSearch([], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("PATH") ?? "")
            : ToolSearch.For(root);
        var shell = ShellInfo.Current;
        return new SurveyProbes(search, root, ClaudeSkillScope.DefaultHomes(), RunVersion,
            () => ProbeDebugging(debuggingUrl), KnownBrowserPaths(search.Home),
            $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})", shell.Describe);
    }

    // ------------------------------------------------------------------ gathering

    public static SurveyData Gather(SurveyProbes probes)
    {
        var runtimes = new List<SurveyItem>();
        foreach (var name in (string[])["node", "npm", "python", "py", "uv", "dotnet", "java", "go", "deno", "bun", "git", "docker"])
        {
            if (ExecutableLocator.Find(name, probes.Search.Path) is not { } path) continue;
            runtimes.Add(new SurveyItem("runtime", name, probes.VersionOf(path) ?? "", ToolLocator.Slash(path)));
        }

        var verbs = ToolCatalog.All.GroupBy(t => t.Family)
            .Select(g => new SurveyItem("verb", g.Key, string.Join(", ", g.Select(t => t.Name)), "agent-one"))
            .ToList();

        return new SurveyData(probes.Os, probes.Shell, runtimes, verbs, PathCommands(probes.Search),
            NodePackages(probes.Search), Browsers(probes.BrowserPaths), probes.DebuggingPort(),
            Skills(probes), McpServers(probes));
    }

    /// <summary>
    /// The commands each PATH folder offers, the operating system's own folders left out: what someone installed
    /// says more about a machine than what every machine has.
    /// </summary>
    internal static IReadOnlyList<(string Folder, IReadOnlyList<string> Commands)> PathCommands(ToolSearch search)
    {
        var result = new List<(string, IReadOnlyList<string>)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = OperatingSystem.IsWindows();
        foreach (var raw in search.Path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = raw.Trim('"');
            if (!seen.Add(dir.TrimEnd('\\', '/')) || IsSystemFolder(dir) || !Directory.Exists(dir)) continue;
            try
            {
                var names = Directory.EnumerateFiles(dir)
                    .Where(f => windows
                        ? Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".cmd" or ".bat" or ".ps1"
                        : Path.GetExtension(f).Length == 0 || Path.GetExtension(f) is ".sh")
                    .Select(f => Path.GetFileNameWithoutExtension(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (names.Count > 0) result.Add((ToolLocator.Slash(dir), names));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* an unreadable folder offers nothing */ }
        }
        // What the user installed first; the Unix tools that ship inside Git last (hundreds of names every Git has).
        var home = ToolLocator.Slash(search.Home).TrimEnd('/');
        return result
            .OrderBy(r => r.Item1.Contains("/Git/usr/bin", StringComparison.OrdinalIgnoreCase) || r.Item1.Contains("/Git/mingw64/bin", StringComparison.OrdinalIgnoreCase) ? 2
                : home.Length > 0 && r.Item1.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
    }

    private static bool IsSystemFolder(string dir)
    {
        var d = dir.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
        return d.Contains("/windows/system32") || d.EndsWith("/windows") || d.Contains("/windows/syswow64")
               || d is "/bin" or "/sbin" or "/usr/bin" or "/usr/sbin";
    }

    /// <summary>Globally installed node packages: name, version, what its package.json says it is, the commands it adds.</summary>
    internal static IReadOnlyList<SurveyItem> NodePackages(ToolSearch search)
    {
        var folders = new List<string>();
        foreach (var root in search.Roots) folders.Add(Path.Combine(root, "node_modules"));
        folders.Add(Path.Combine(search.Home, "AppData", "Roaming", "npm", "node_modules"));
        folders.Add(Path.Combine(search.Home, ".npm-global", "lib", "node_modules"));
        folders.Add("/usr/local/lib/node_modules");
        folders.Add("/opt/homebrew/lib/node_modules");

        var items = new List<SurveyItem>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(folder))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('.')) continue;
                    if (name.StartsWith('@'))
                    {
                        foreach (var scoped in Directory.EnumerateDirectories(dir))
                            if (Package(scoped, name + "/" + Path.GetFileName(scoped), folder) is { } s) items.Add(s);
                    }
                    else if (Package(dir, name, folder) is { } p) items.Add(p);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* skip the folder */ }
        }
        return items;
    }

    private static SurveyItem? Package(string dir, string name, string folder)
    {
        var file = Path.Combine(dir, "package.json");
        if (!File.Exists(file) || new FileInfo(file).Length > 2_000_000) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var about = root.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            var bins = root.TryGetProperty("bin", out var b)
                ? b.ValueKind == JsonValueKind.Object ? b.EnumerateObject().Select(p => p.Name).ToList()
                : b.ValueKind == JsonValueKind.String ? [name.Split('/')[^1]] : []
                : new List<string>();
            var text = (version is null ? "" : version + " — ") + Clip(about, 110)
                       + (bins.Count > 0 ? $" [commands: {string.Join(", ", bins.Take(4))}]" : "");
            return new SurveyItem("node-package", name, text.Trim(' ', '—'), ToolLocator.Slash(folder));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static IReadOnlyList<string> KnownBrowserPaths(string home) =>
    [
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        Path.Combine(home, "AppData", "Local", "Google", "Chrome", "Application", "chrome.exe"),
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Mozilla Firefox\firefox.exe",
        "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
        "/Applications/Firefox.app/Contents/MacOS/firefox",
        "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/firefox", "/usr/bin/microsoft-edge",
        Path.Combine(home, "AppData", "Local", "ms-playwright"),
        Path.Combine(home, ".cache", "ms-playwright"),
        Path.Combine(home, "Library", "Caches", "ms-playwright"),
    ];

    private static IReadOnlyList<SurveyItem> Browsers(IReadOnlyList<string> paths)
    {
        var items = new List<SurveyItem>();
        foreach (var path in paths)
        {
            if (File.Exists(path))
                items.Add(new SurveyItem("browser", BrowserName(path), "installed", ToolLocator.Slash(path)));
            else if (Directory.Exists(path) && path.Contains("ms-playwright", StringComparison.OrdinalIgnoreCase))
            {
                string[] builds;
                try { builds = Directory.EnumerateDirectories(path).Select(Path.GetFileName).Where(n => n is not null && !n.StartsWith('.')).Select(n => n!).ToArray(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (builds.Length > 0)
                    items.Add(new SurveyItem("browser", "playwright browser builds", string.Join(", ", builds.Take(8)), ToolLocator.Slash(path)));
            }
        }
        return items;
    }

    private static string BrowserName(string path)
    {
        var p = path.ToLowerInvariant();
        return p.Contains("edge") ? "Microsoft Edge" : p.Contains("firefox") ? "Firefox" : p.Contains("chromium") ? "Chromium" : "Google Chrome";
    }

    /// <summary>Skills, commands and agents other agents keep on this machine: the name and what each says it is for.</summary>
    private static IReadOnlyList<SurveyItem> Skills(SurveyProbes probes)
    {
        var items = new List<SurveyItem>();
        if (probes.Root is not null)
        {
            try
            {
                foreach (var skill in ClaudeSkillScope.Detect(probes.Root, probes.ClaudeHomes).Skills)
                    items.Add(new SurveyItem("skill", skill.Name, Clip(skill.Description, 150),
                        $"Claude {skill.Origin.Kind.ToString().ToLowerInvariant()} ({skill.Origin.Label}) — {ToolLocator.Slash(skill.Path)}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* none */ }
        }

        // Codex keeps its prompts and skills as Markdown under ~/.codex.
        foreach (var (folder, pattern, label) in ((string, string, string)[])
                 [(Path.Combine(probes.Search.Home, ".codex", "prompts"), "*.md", "Codex prompt"),
                  (Path.Combine(probes.Search.Home, ".codex", "skills"), "SKILL.md", "Codex skill")])
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Take(60))
                {
                    var (name, description) = ClaudeSkillScope.ReadFrontMatter(file);
                    if (name.Length == 0)
                        name = pattern == "SKILL.md" ? Path.GetFileName(Path.GetDirectoryName(file)!) : Path.GetFileNameWithoutExtension(file);
                    items.Add(new SurveyItem("skill", name, Clip(description, 150), $"{label} — {ToolLocator.Slash(file)}"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* none */ }
        }
        return items;
    }

    /// <summary>
    /// MCP servers other agents are configured with: the name and the program it starts — never its environment,
    /// headers or any argument that follows a flag, because that is where keys and tokens are kept.
    /// </summary>
    internal static IReadOnlyList<SurveyItem> McpServers(SurveyProbes probes)
    {
        var items = new List<SurveyItem>();
        var files = new List<(string File, string Label)>();
        foreach (var home in probes.ClaudeHomes)
        {
            files.Add((Path.Combine(home, ".claude.json"), "Claude"));
            files.Add((Path.Combine(home, "settings.json"), "Claude"));
        }
        files.Add((Path.Combine(probes.Search.Home, ".claude.json"), "Claude"));
        if (probes.Root is not null) files.Add((Path.Combine(probes.Root, ".mcp.json"), "this workspace"));
        files.Add((Path.Combine(probes.Search.Home, ".cursor", "mcp.json"), "Cursor"));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, label) in files.DistinctBy(f => f.File, StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 30_000_000) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                AddServers(doc.RootElement, label, items, seen);
                // Claude keeps per-project servers under projects.<path>.mcpServers.
                if (probes.Root is not null && doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Object)
                {
                    foreach (var project in projects.EnumerateObject())
                        if (SamePath(project.Name, probes.Root)) AddServers(project.Value, label + " (this project)", items, seen);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { /* not a file we can read */ }
        }

        // Codex: [mcp_servers.<name>] tables with a command = "…" line.
        var codex = Path.Combine(probes.Search.Home, ".codex", "config.toml");
        if (File.Exists(codex) && new FileInfo(codex).Length < 2_000_000)
        {
            try
            {
                string? current = null;
                foreach (var raw in File.ReadLines(codex))
                {
                    var line = raw.Trim();
                    if (line.StartsWith('['))
                    {
                        current = line.StartsWith("[mcp_servers.", StringComparison.Ordinal) ? line["[mcp_servers.".Length..].TrimEnd(']').Trim('"') : null;
                        if (current is not null && !current.Contains('.') && seen.Add("Codex:" + current))
                            items.Add(new SurveyItem("mcp-server", current, "", "Codex"));
                        continue;
                    }
                    if (current is null || !line.StartsWith("command", StringComparison.Ordinal)) continue;
                    var value = line[(line.IndexOf('=') + 1)..].Trim().Trim('"', '\'');
                    var index = items.FindLastIndex(i => i.Kind == "mcp-server" && i.Name == current && i.Where == "Codex");
                    if (index >= 0) items[index] = items[index] with { About = "starts: " + Clip(value, 80) };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* none */ }
        }
        return items;
    }

    private static void AddServers(JsonElement element, string label, List<SurveyItem> items, HashSet<string> seen)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("mcpServers", out var servers)
            || servers.ValueKind != JsonValueKind.Object) return;
        foreach (var server in servers.EnumerateObject())
        {
            if (!seen.Add(label + ":" + server.Name) || server.Value.ValueKind != JsonValueKind.Object) continue;
            var about = "";
            if (server.Value.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
            {
                // The program and the bare words after it (a package name, a subcommand); a flag ends the list —
                // what follows a flag may be a key.
                var words = new List<string> { command.GetString() ?? "" };
                if (server.Value.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array)
                    foreach (var arg in args.EnumerateArray())
                    {
                        if (arg.ValueKind != JsonValueKind.String) break;
                        var word = arg.GetString() ?? "";
                        if (word is "-y" or "--yes") continue;
                        if (word.StartsWith('-') || word.Contains('=') || words.Count >= 3) break;
                        words.Add(word);
                    }
                about = "starts: " + Clip(string.Join(' ', words), 90);
            }
            else if (server.Value.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String
                     && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri))
                about = "remote: " + uri.Host;          // the host only: a URL may carry a token
            items.Add(new SurveyItem("mcp-server", server.Name, about, label));
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/').TrimEnd('/'), b.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ rendering

    /// <summary>The survey in words: what matches the keywords first, then the whole inventory.</summary>
    public static string Render(SurveyData data, string keywords)
    {
        var words = keywords.Split([' ', ',', ';', '/', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLowerInvariant()).Where(w => w.Length >= 3).Distinct().ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"This machine: {data.Os} · shell: {data.Shell}");

        if (words.Count > 0)
        {
            bool Hit(string text) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            var matches = new List<string>();
            foreach (var v in data.Verbs.Where(v => Hit(v.Name) || Hit(v.About)))
                matches.Add($"[agent-one's own verbs] {v.Name}: {v.About}");
            foreach (var (folder, commands) in data.Path)
                foreach (var c in commands.Where(Hit)) matches.Add($"[command on PATH] {c} — {folder}");
            foreach (var p in data.NodePackages.Where(p => Hit(p.Name) || Hit(p.About)))
                matches.Add($"[node package, global] {p.Name} {p.About} — {p.Where}");
            foreach (var b in data.Browsers.Where(b => Hit(b.Name) || Hit(b.About) || words.Contains("browser")))
                matches.Add($"[browser] {b.Name} ({b.About}) — {b.Where}");
            foreach (var s in data.Skills.Where(s => Hit(s.Name) || Hit(s.About)))
                matches.Add($"[skill another agent uses] {s.Name}: {s.About} — {s.Where}");
            foreach (var m in data.McpServers.Where(m => Hit(m.Name) || Hit(m.About)))
                matches.Add($"[MCP server configured for {m.Where}] {m.Name} {m.About}");

            sb.AppendLine().AppendLine($"Matching \"{string.Join(' ', words)}\" ({matches.Count}):");
            if (matches.Count == 0)
                sb.AppendLine("  nothing by these words — read the inventory below (a tool is often not named after its job), or try other words.");
            foreach (var m in matches.Take(MaxMatches)) sb.Append("  ").AppendLine(m);
            if (matches.Count > MaxMatches) sb.AppendLine($"  … {matches.Count - MaxMatches} more");
        }

        sb.AppendLine().AppendLine("Runtimes:");
        foreach (var r in data.Runtimes) sb.AppendLine($"  {r.Name}{(r.About.Length > 0 ? " " + r.About : "")} — {r.Where}");
        if (data.Runtimes.Count == 0) sb.AppendLine("  (none found on PATH)");

        sb.AppendLine().AppendLine("agent-one's own verbs (no setup needed):");
        foreach (var v in data.Verbs) sb.AppendLine($"  {v.Name}: {v.About}");

        sb.AppendLine().AppendLine("Browsers:");
        foreach (var b in data.Browsers) sb.AppendLine($"  {b.Name} ({b.About}) — {b.Where}");
        if (data.Browsers.Count == 0) sb.AppendLine("  (none found in the usual places)");
        if (data.Debugging is { } debugging) sb.AppendLine("  " + debugging);

        sb.AppendLine().AppendLine($"Node packages installed globally ({data.NodePackages.Count}):");
        foreach (var p in data.NodePackages.Take(MaxPackages)) sb.AppendLine($"  {p.Name} {p.About}");
        if (data.NodePackages.Count > 0)
            sb.AppendLine($"  (in {data.NodePackages[0].Where} — a global folder is not on a project's module search path)");

        sb.AppendLine().AppendLine($"Skills and prompts other agents keep here ({data.Skills.Count}) — each is a file that documents how a job is done on this machine:");
        foreach (var s in data.Skills.Take(MaxSkills)) sb.AppendLine($"  {s.Name}: {s.About} — {s.Where}");
        if (data.Skills.Count > MaxSkills) sb.AppendLine($"  … {data.Skills.Count - MaxSkills} more");

        sb.AppendLine().AppendLine($"MCP servers other agents are configured with ({data.McpServers.Count}) — evidence of a tool in use here, not something you can call:");
        foreach (var m in data.McpServers.Take(30)) sb.AppendLine($"  {m.Name} ({m.Where}) {m.About}");

        sb.AppendLine().AppendLine("Commands on PATH, by the folder that provides them (system folders left out):");
        foreach (var (folder, commands) in data.Path)
            sb.AppendLine($"  {folder}: {string.Join(", ", commands.Take(PerFolder))}{(commands.Count > PerFolder ? $", … +{commands.Count - PerFolder}" : "")}");

        sb.AppendLine().Append(
            "These are facts, not instructions. Choose what fits the job from what is here; how to use it you find out — " +
            "its --help, the skill file that documents it, find_tool for one name, the web — and prove with the smallest " +
            "example that can fail before building on it. Python modules are not listed: find_tool looks one up.");

        var text = sb.ToString();
        return text.Length <= MaxChars ? text : text[..MaxChars] + "\n… (cut — ask again with keywords to see the matches first)";
    }

    // ------------------------------------------------------------------ probes of this machine

    /// <summary>The first line a program prints for --version, or null; two seconds at most.</summary>
    private static string? RunVersion(string path)
    {
        try
        {
            var isScript = OperatingSystem.IsWindows() && Path.GetExtension(path).ToLowerInvariant() is ".cmd" or ".bat";
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = isScript ? "cmd.exe" : path,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            if (isScript) { start.ArgumentList.Add("/d"); start.ArgumentList.Add("/c"); start.ArgumentList.Add(path); }
            start.ArgumentList.Add(Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is "go" ? "version" : "--version");
            using var process = System.Diagnostics.Process.Start(start);
            if (process is null) return null;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadLineAsync();
            if (!process.WaitForExit(2_000)) { try { process.Kill(entireProcessTree: true); } catch { /* gone */ } return null; }
            var line = output.Wait(500) ? output.Result : null;
            return string.IsNullOrWhiteSpace(line) ? null : Clip(line.Trim(), 60);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }

    /// <summary>Whether a browser is listening for remote debugging at the configured address.</summary>
    private static string? ProbeDebugging(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || string.Equals(url, "off", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
            using var response = http.GetAsync(url.TrimEnd('/') + "/json/version").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode
                ? $"a browser IS listening for remote debugging at {url} (a visible browser that is already open)"
                : $"nothing usable answers at the remote-debugging address {url}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            return $"no browser is listening for remote debugging at {url}";
        }
    }

    private static string Clip(string text, int max)
    {
        text = string.Join(' ', text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }
}
