using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Common;
using AgentZeroAvalonia.ViewModels;
using AgentZeroAvalonia.Views;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AgentZeroAvalonia.Cli;

/// <summary>
/// <c>-cli plugin …</c> — drive the Plugins page from a shell, so a plugin can be exercised
/// end to end without clicking: <c>call</c> runs <c>window.zero.invoke</c> <b>inside the
/// page</b>, so the answer has travelled page → shim → bridge → dispatcher and back, exactly
/// as a plugin's own call does. Server side runs on the UI thread (web views live there).
/// </summary>
internal static class PluginVerbs
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    // ── GUI side ──

    public static Task<string> HandleAsync(JsonElement root, MainWindowViewModel vm)
        => Dispatcher.UIThread.InvokeAsync(() => HandleOnUiAsync(root, vm));

    private static async Task<string> HandleOnUiAsync(JsonElement root, MainWindowViewModel vm)
    {
        var verb = Str(root, "verb");
        var id = Str(root, "id");
        switch (verb)
        {
            case "list":
            {
                var open = PluginsView.Current?.OpenIds.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
                var detached = PluginsView.Current?.DetachedIds.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
                var arr = new JsonArray(vm.Plugins.Samples.Select(s => (JsonNode)new JsonObject
                {
                    ["id"] = s.Id,
                    ["name"] = s.DisplayName,
                    ["builtIn"] = s.IsBuiltIn,
                    ["url"] = s.Url,
                    ["open"] = open.Contains(s.Id),
                    ["detached"] = detached.Contains(s.Id),
                }).ToArray());
                return new JsonObject { ["ok"] = true, ["plugins"] = arr }.ToJsonString(Opts);
            }
            case "detach":
            case "dock":
            {
                if (id.Length == 0) return Fail("plugin id is required");
                vm.Page = AppPage.Plugins;
                var page = PluginsView.Current;
                if (page is null) return Fail("the Plugins page is not created");
                var resolved = ResolveId(vm, id);
                var done = verb == "detach" ? page.Detach(resolved) : page.Dock(resolved);
                var nowDetached = page.DetachedIds.Contains(resolved, StringComparer.OrdinalIgnoreCase);
                if (!done && nowDetached != (verb == "detach"))
                    return Fail(verb == "detach" ? $"could not detach '{id}' (see plugin list)" : $"'{id}' is not detached");
                return new JsonObject { ["ok"] = true, ["id"] = resolved, ["detached"] = nowDetached }.ToJsonString(Opts);
            }
            case "reload":
            {
                // An open page only: reloading is for the plugin's author, who has it on screen —
                // it must not move the person to the Plugins page or pull a detached window back.
                if (id.Length == 0) return Fail("plugin id is required");
                var resolved = ResolveId(vm, id);
                return PluginsView.Current?.Reload(resolved) == true
                    ? new JsonObject { ["ok"] = true, ["id"] = resolved, ["reloaded"] = true }.ToJsonString(Opts)
                    : Fail($"'{id}' is not open (plugin open {id})");
            }
            case "sync":
            {
                // The author's loop without restarting the app: installed copy := the folder, then
                // the open page is reloaded. Terminals — and the sessions a stage needs — stay up.
                var folder = Str(root, "folder");
                if (folder.Length == 0) return Fail("folder is required");
                var r = await Task.Run(() => Agent.Common.Browser.WebDevPluginInstaller.SyncFromFolder(folder));
                if (!r.Ok) return Fail(r.Error ?? "sync failed");
                if (r.VersionBefore is null) vm.Plugins.ReloadListCommand.Execute(null);   // a first sync adds the plugin to the list
                var reloaded = (r.Written > 0 || r.Removed > 0 || Bool(root, "force")) && PluginsView.Current?.Reload(r.PluginId!) == true;
                return new JsonObject
                {
                    ["ok"] = true, ["id"] = r.PluginId, ["name"] = r.Name,
                    ["versionBefore"] = r.VersionBefore, ["version"] = r.VersionAfter,
                    ["written"] = r.Written, ["removed"] = r.Removed, ["unchanged"] = r.Unchanged,
                    ["reloaded"] = reloaded,
                }.ToJsonString(Opts);
            }
            case "open":
            {
                var (view, error) = await OpenAsync(vm, id, Int(root, "timeout_ms", 20000));
                return view is not null && error is null
                    ? new JsonObject { ["ok"] = true, ["id"] = id }.ToJsonString(Opts)
                    : Fail(error ?? "could not open");
            }
            case "call":
            {
                var (view, error) = await OpenAsync(vm, id, 20000);
                if (view is null || error is not null) return Fail(error ?? "could not open");
                var op = Str(root, "op");
                var args = Str(root, "args");
                if (op.Length == 0) return Fail("op is required");
                if (args.Length == 0) args = "{}";
                try { JsonDocument.Parse(args).Dispose(); }
                catch (JsonException ex) { return Fail("args is not JSON: " + ex.Message); }
                return await CallInPageAsync(view, op, args, Int(root, "timeout_ms", 60000));
            }
            case "close":
            {
                // What the detached window's close box does: the page is unloaded and everything it
                // was doing stops (a docked plugin is also closed by opening another one).
                if (id.Length == 0) return Fail("plugin id is required");
                var resolved = ResolveId(vm, id);
                return PluginsView.Current?.Close(resolved) == true
                    ? new JsonObject { ["ok"] = true, ["id"] = resolved, ["closed"] = true }.ToJsonString(Opts)
                    : Fail($"'{id}' is not open");
            }
            case "eval":
            {
                // A script in the plugin's page, for a test that has to turn a page or read the DOM;
                // the value is returned as the script's JSON (a Promise is not awaited — use call for ops).
                if (id.Length == 0) return Fail("plugin id is required");
                var resolved = ResolveId(vm, id);
                if (PluginsView.Current?.ViewOf(resolved) is not { } view) return Fail($"'{id}' is not open (plugin open {id})");
                var script = Str(root, "script");
                if (script.Length == 0) return Fail("script is required");
                var raw = await view.InvokeScript("JSON.stringify((function(){return (" + script + ");})())");
                var text = Unquote(raw);
                JsonNode? value = null;
                try { value = text.Length == 0 ? null : JsonNode.Parse(text); } catch (JsonException) { value = text; }
                return new JsonObject { ["ok"] = true, ["id"] = resolved, ["value"] = value }.ToJsonString(Opts);
            }
            case "capture":
            {
                var (view, error) = await OpenAsync(vm, id, 20000);
                if (view is null || error is not null) return Fail(error ?? "could not open");
                var png = await PluginsView.Current!.CaptureAsync(ResolveId(vm, id));
                if (png is null) return Fail("capture-unavailable on this host");
                var path = Str(root, "out");
                if (path.Length == 0)
                    path = Path.Combine(Path.GetTempPath(), $"agentzero-plugin-{id}-{DateTime.Now:HHmmss}.png");
                await File.WriteAllBytesAsync(path, png);
                return new JsonObject { ["ok"] = true, ["path"] = path, ["bytes"] = png.Length }.ToJsonString(Opts);
            }
            default:
                return Fail($"unknown plugin verb '{verb}'");
        }
    }

    private static string ResolveId(MainWindowViewModel vm, string id)
        => vm.Plugins.Samples.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))?.Id ?? id;

    private static async Task<(NativeWebView? View, string? Error)> OpenAsync(MainWindowViewModel vm, string id, int timeoutMs)
    {
        if (id.Length == 0) return (null, "plugin id is required");
        vm.Page = AppPage.Plugins;  // mounts on first show, as a click would
        var page = PluginsView.Current;
        if (page is null) return (null, "the Plugins page is not created");
        return await page.OpenAsync(id, TimeSpan.FromMilliseconds(Math.Max(1000, timeoutMs)));
    }

    /// <summary>
    /// Start <c>window.zero.invoke(op, args)</c> in the page, then poll for its settled value —
    /// InvokeScript returns synchronously and cannot await a Promise itself.
    /// </summary>
    private static async Task<string> CallInPageAsync(NativeWebView view, string op, string argsJson, int timeoutMs)
    {
        var key = "c" + Guid.NewGuid().ToString("N")[..12];
        var start =
            "(function(){var b=window.__azCli||(window.__azCli={});" +
            "if(!window.zero){b['" + key + "']={ok:false,error:'window.zero is missing — the page does not load zero-bridge.js'};return 'no-zero';}" +
            "window.zero.invoke(" + JsonSerializer.Serialize(op) + "," + argsJson + ")" +
            ".then(function(r){b['" + key + "']={ok:true,result:r};}," +
            "function(e){b['" + key + "']={ok:false,error:String(e&&e.message||e)};});return 'started';})()";
        await view.InvokeScript(start);

        var poll = "(function(){var v=(window.__azCli||{})['" + key + "'];if(!v)return '';delete window.__azCli['" + key + "'];return JSON.stringify(v);})()";
        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(1000, timeoutMs));
        while (DateTime.UtcNow < deadline)
        {
            var raw = await view.InvokeScript(poll);
            var text = Unquote(raw);
            if (!string.IsNullOrEmpty(text)) return text;
            await Task.Delay(100);
        }
        return Fail($"timed out after {timeoutMs} ms waiting for {op}");
    }

    // Engines return a script's string result JSON-encoded ("\"…\""); some return it bare.
    private static string Unquote(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw == "null") return "";
        if (raw.StartsWith('"'))
        {
            try { return JsonSerializer.Deserialize<string>(raw) ?? ""; }
            catch (JsonException) { return raw; }
        }
        return raw;
    }

    private static string Fail(string error) => new JsonObject { ["ok"] = false, ["error"] = error }.ToJsonString(Opts);

    private static string Str(JsonElement r, string name)
        => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement r, string name)
        => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int Int(JsonElement r, string name, int fallback)
        => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

    // ── shell side ──

    public static int Run(CliClient client, string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            Usage();
            return args.Length == 0 ? 1 : 0;
        }
        var verb = args[0].ToLowerInvariant();
        var payload = new JsonObject { ["command"] = "plugin", ["verb"] = verb };
        switch (verb)
        {
            case "list":
                break;
            case "open":
            case "detach":
            case "dock":
            case "reload":
            case "close":
                if (args.Length < 2) { Console.Error.WriteLine($"Usage: plugin {verb} <id>"); return 1; }
                payload["id"] = args[1];
                break;
            case "sync":
                if (args.Length < 2) { Console.Error.WriteLine("Usage: plugin sync <folder> [--force]"); return 1; }
                // The GUI reads the folder, and its working directory is not this shell's.
                payload["folder"] = Path.GetFullPath(args[1]);
                if (args.Skip(2).Any(a => a == "--force")) payload["force"] = true;
                break;
            case "call":
                if (args.Length < 3) { Console.Error.WriteLine("Usage: plugin call <id> <op> [json-args]"); return 1; }
                payload["id"] = args[1];
                payload["op"] = args[2];
                payload["args"] = args.Length > 3 ? string.Join(" ", args.Skip(3)) : "{}";
                break;
            case "eval":
                if (args.Length < 3) { Console.Error.WriteLine("Usage: plugin eval <id> <js-expression>"); return 1; }
                payload["id"] = args[1];
                payload["script"] = string.Join(" ", args.Skip(2));
                break;
            case "capture":
                if (args.Length < 2) { Console.Error.WriteLine("Usage: plugin capture <id> [out.png]"); return 1; }
                payload["id"] = args[1];
                if (args.Length > 2) payload["out"] = Path.GetFullPath(args[2]);
                break;
            default:
                Usage();
                return 1;
        }
        if (client.TimeoutMs < 90000) client.TimeoutMs = 90000;
        var reply = client.Send(payload.ToJsonString());
        if (reply is null) return client.NoWait ? 0 : 1;
        Console.WriteLine(reply);
        return CliClient.Ok(CliClient.Parse(reply)) ? 0 : 1;
    }

    private static void Usage()
    {
        Console.WriteLine("Usage: AgentZeroLite -cli plugin <verb> [options]");
        Console.WriteLine();
        Console.WriteLine("The Plugins page (WebDev plugins) from a shell. The GUI must be running.");
        Console.WriteLine();
        Console.WriteLine("Verbs:");
        Console.WriteLine("  list                          Built-in samples and installed plugins, and which are open");
        Console.WriteLine("  open <id>                     Show the page, open the plugin, wait for it to load");
        Console.WriteLine("  call <id> <op> [json-args]    window.zero.invoke(op, args) inside the plugin's page — e.g.");
        Console.WriteLine("                                plugin call voice-test version   |   plugin call agent-band vision.status");
        Console.WriteLine("  capture <id> [out.png]        The plugin's rendered frame, as vision.* sees it");
        Console.WriteLine("  reload <id>                   Reload the plugin's open page where it is (docked or detached)");
        Console.WriteLine("  sync <folder> [--force]       Plugin development: make the installed copy match a source folder");
        Console.WriteLine("                                (its manifest.json names the plugin) and reload the open page when");
        Console.WriteLine("                                files changed — no app restart, terminals stay up. Reports the");
        Console.WriteLine("                                version before and after; --force reloads even when nothing changed");
        Console.WriteLine("  detach <id>                   Move the plugin into its own window (it keeps running)");
        Console.WriteLine("  dock <id>                     Put a detached plugin back on the Plugins page");
        Console.WriteLine("  close <id>                    Close the plugin: its page is unloaded and stops (a detached window's");
        Console.WriteLine("                                close box; opening another plugin closes the docked one)");
        Console.WriteLine("  eval <id> <js-expression>     Evaluate a script in the open plugin's page, value back as JSON —");
        Console.WriteLine("                                tests: plugin eval agent-stage \"AgentStagePages.show('monitor')\"");
        Console.WriteLine();
        Console.WriteLine("Output is one JSON object; exit code 0 when ok is true. Default --timeout is 90000 ms.");
    }
}
