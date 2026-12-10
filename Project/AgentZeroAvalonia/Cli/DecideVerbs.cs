using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Common.Decisions;
using Agent.Common.Llm;

namespace AgentZeroAvalonia.Cli;

/// <summary>
/// <c>-cli decide …</c> — the judgement engine (Settings → Decision AI) from a shell, with no GUI: the
/// stores are files and the engines are libraries, so a script can set it up, prove it and measure it.
/// A key is never printed — only where it came from and its last four characters.
/// </summary>
internal static class DecideVerbs
{
    public static int Run(string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        var rest = args.Skip(1).ToArray();
        try
        {
            return verb switch
            {
                "status" => Status(),
                "import-key" => ImportKey(rest),
                "set-key" => SetKey(),
                "set" => Set(rest),
                "test" => Test(rest),
                "ask" => Ask(rest),
                "bench" => Bench(rest),
                "download" => Download(rest),
                _ => Usage(verb is "help" or "--help" or "-h" ? 0 : 2),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int Usage(int code)
    {
        Console.WriteLine("Usage: AgentZeroLite -cli decide <verb>   (Settings → Decision AI; no GUI needed)");
        Console.WriteLine("  status                          Engine, endpoint, key source (masked), local models");
        Console.WriteLine("  import-key [--from <file>]      Copy agent-one's Jev key (~/.agent-one/credentials.json), sealed");
        Console.WriteLine("  set-key                         Read a Jev key from stdin and store it sealed (never from argv)");
        Console.WriteLine("  set <field> <value>             engine off|jev|local · jevModel · jevBaseUrl · floor 0..1 ·");
        Console.WriteLine("                                  localModel <id> · localDevice auto|gpu|cpu");
        Console.WriteLine("  test [--engine jev|local]       One real question — proves key/endpoint or model load");
        Console.WriteLine("  ask --question <q> --options \"name=description;name=…\" [--state <s>] [--engine …]");
        Console.WriteLine("  bench [--engines jev,local] [--models <id>,<id>] [--json]");
        Console.WriteLine("                                  The fixed Korean/English case set; local results compared with Jev");
        Console.WriteLine("  download [--model <id>]         Fetch a local decision model into the shared models folder");
        return code;
    }

    private static string? Opt(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int Status()
    {
        var s = DecisionSettingsStore.Load();
        var (key, source) = DecisionSettingsStore.ResolveJevKey(s);
        var models = new JsonArray();
        foreach (var m in LocalDecisionModelCatalog.All)
            models.Add(new JsonObject
            {
                ["id"] = m.Id,
                ["name"] = m.DisplayName,
                ["installed"] = LocalDecisionModelCatalog.IsAvailable(m),
                ["path"] = LocalDecisionModelCatalog.PathFor(m),
                ["temperature"] = m.Temperature,
                ["licence"] = m.Licence,
            });
        Console.WriteLine(new JsonObject
        {
            ["ok"] = true,
            ["file"] = DecisionSettingsStore.FilePath,
            ["engine"] = s.Engine,
            ["floor"] = s.ResolveFloor(),
            ["jev"] = new JsonObject
            {
                ["baseUrl"] = s.JevBaseUrl,
                ["model"] = s.JevModel,
                ["key"] = DecisionSettingsStore.Mask(key),
                ["keySource"] = source,
            },
            ["local"] = new JsonObject { ["model"] = s.LocalModelId, ["device"] = s.LocalDevice, ["context"] = s.LocalContextSize },
            ["localModels"] = models,
            ["agentOneKey"] = AgentOneCredentials.TryReadJevKey(null, out var why) is { } k
                ? $"found ({DecisionSettingsStore.Mask(k)}) in {why}" : why,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static int ImportKey(string[] args)
    {
        var key = AgentOneCredentials.TryReadJevKey(Opt(args, "--from"), out var why);
        if (key is null)
        {
            Console.Error.WriteLine($"Error: {why}");
            return 1;
        }
        var s = DecisionSettingsStore.Load();
        s.JevApiKey = key;
        if (s.Engine == DecisionEngineKinds.Off) s.Engine = DecisionEngineKinds.Jev;
        DecisionSettingsStore.Save(s);
        Console.WriteLine($"Imported the Jev key {DecisionSettingsStore.Mask(key)} from {why}, sealed into {DecisionSettingsStore.FilePath}.");
        Console.WriteLine($"Engine: {s.Engine}. Next: -cli decide test");
        return 0;
    }

    private static int SetKey()
    {
        var key = Console.In.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            Console.Error.WriteLine("Error: no key on stdin.");
            return 2;
        }
        var s = DecisionSettingsStore.Load();
        s.JevApiKey = key;
        DecisionSettingsStore.Save(s);
        Console.WriteLine($"Stored the Jev key {DecisionSettingsStore.Mask(key)}, sealed.");
        return 0;
    }

    private static int Set(string[] args)
    {
        if (args.Length < 2) return Usage(2);
        var s = DecisionSettingsStore.Load();
        var value = args[1];
        switch (args[0].ToLowerInvariant())
        {
            case "engine":
                if (!DecisionEngineKinds.All.Contains(value.ToLowerInvariant())) { Console.Error.WriteLine("engine: off | jev | local"); return 2; }
                s.Engine = value.ToLowerInvariant();
                break;
            case "jevmodel": s.JevModel = value; break;
            case "jevbaseurl":
                if (!Uri.TryCreate(value, UriKind.Absolute, out _)) { Console.Error.WriteLine("jevBaseUrl must be an absolute URL"); return 2; }
                s.JevBaseUrl = value.TrimEnd('/');
                break;
            case "floor":
                if (!double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var f) || f is < 0 or > 1)
                { Console.Error.WriteLine("floor must be 0..1"); return 2; }
                s.ConfidenceFloor = f;
                break;
            case "localmodel":
                if (LocalDecisionModelCatalog.All.All(m => !m.Id.Equals(value, StringComparison.OrdinalIgnoreCase)))
                { Console.Error.WriteLine("localModel: " + string.Join(" | ", LocalDecisionModelCatalog.All.Select(m => m.Id))); return 2; }
                s.LocalModelId = LocalDecisionModelCatalog.FindById(value).Id;
                break;
            case "localdevice":
                if (value.ToLowerInvariant() is not ("auto" or "gpu" or "cpu")) { Console.Error.WriteLine("localDevice: auto | gpu | cpu"); return 2; }
                s.LocalDevice = value.ToLowerInvariant();
                break;
            default:
                return Usage(2);
        }
        DecisionSettingsStore.Save(s);
        Console.WriteLine($"Saved {args[0]} = {value}.");
        return 0;
    }

    private static IDecisionEngine? EngineFor(string[] args, DecisionSettings s)
    {
        var kind = Opt(args, "--engine") ?? s.Engine;
        var engine = DecisionEngines.Create(s, kind);
        if (engine is null) Console.Error.WriteLine("Decision AI is off — `-cli decide set engine jev|local`, or pass --engine.");
        return engine;
    }

    private static int Test(string[] args)
    {
        var s = DecisionSettingsStore.Load();
        var engine = EngineFor(args, s);
        if (engine is null) return 1;
        var check = engine.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"{engine.Name}: {check.Message}");
        (engine as IDisposable)?.Dispose();
        return check.Ok ? 0 : 1;
    }

    private static int Ask(string[] args)
    {
        var question = Opt(args, "--question");
        var spec = Opt(args, "--options");
        if (question is null || spec is null) return Usage(2);
        var options = spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2) is var kv && kv.Length == 2
                ? new DecisionOption(kv[0].Trim(), kv[1].Trim()) : new DecisionOption(p, p))
            .ToArray();
        var s = DecisionSettingsStore.Load();
        var engine = EngineFor(args, s);
        if (engine is null) return 1;
        var d = engine.ChooseAsync(Opt(args, "--state") ?? "", question, options, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine(JsonSerializer.Serialize(d, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
        (engine as IDisposable)?.Dispose();
        return d.Ok ? 0 : 1;
    }

    private static int Bench(string[] args)
    {
        var s = DecisionSettingsStore.Load();
        var kinds = (Opt(args, "--engines") ?? "jev,local").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var models = Opt(args, "--models")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     ?? [s.LocalModelId];
        var json = args.Contains("--json");
        var reports = new List<DecisionBenchReport>();
        Dictionary<string, string>? reference = null;

        foreach (var kind in kinds)
        {
            var variants = kind == DecisionEngineKinds.Local ? models : [""];
            foreach (var model in variants)
            {
                var copy = s.Clone();
                if (model.Length > 0) copy.LocalModelId = model;
                var engine = DecisionEngines.Create(copy, kind);
                if (engine is null) continue;
                Console.Error.WriteLine($"── {engine.Name}");
                var progress = new SyncProgress<DecisionCaseResult>(r => Console.Error.WriteLine(
                    $"  {(r.Correct ? "✓" : r.Decision.Ok ? "✗" : "!")} {r.Case.Id,-20} {(r.Decision.Ok ? r.Decision.Choice : r.Decision.Message),-18} " +
                    $"{r.Decision.Confidence,5:0.00} {r.Decision.ElapsedMs,6} ms{(r.Agreed is false ? "  ≠jev" : "")}"));
                var report = DecisionBenchmark.RunAsync(engine, reference, progress, CancellationToken.None)
                    .GetAwaiter().GetResult();
                if (kind == DecisionEngineKinds.Jev && report.Failed == 0)
                    reference = report.Results.ToDictionary(r => r.Case.Id, r => r.Decision.Choice);
                reports.Add(report);
                (engine as IDisposable)?.Dispose();
            }
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(reports.Select(r => new
            {
                engine = r.Engine, cases = r.Cases, correct = r.Correct, failed = r.Failed, accuracy = Math.Round(r.Accuracy, 3), brier = Math.Round(r.Brier, 4), koCorrect = r.CorrectKo, koCases = r.CasesKo,
                meanConfidence = Math.Round(r.MeanConfidence, 3), meanConfidenceWhenWrong = Math.Round(r.MeanConfidenceWhenWrong, 3),
                medianMs = r.MedianMs, maxMs = r.MaxMs,
                agreeWithJev = r.Results.Count(x => x.Agreed == true), comparedWithJev = r.Results.Count(x => x.Agreed is not null),
                // "results", not "cases": "cases" is the count above, and two keys differing only in case break
                // case-insensitive readers (PowerShell's ConvertFrom-Json refused this report).
                results = r.Results.Select(x => new { x.Case.Id, x.Case.Expected, x.Decision.Choice, x.Decision.Confidence, x.Decision.ElapsedMs, x.Decision.Ok, x.Decision.Message }),
            }), new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        else
        {
            Console.WriteLine($"{"engine",-34} {"correct",8} {"ko",6} {"=jev",6} {"conf",6} {"conf✗",6} {"brier",6} {"p50 ms",7} {"max ms",7}");
            foreach (var r in reports)
            {
                var compared = r.Results.Count(x => x.Agreed is not null);
                Console.WriteLine($"{r.Engine,-34} {r.Correct,3}/{r.Cases,-4} {r.CorrectKo,2}/{r.CasesKo,-3} " +
                                  $"{(compared == 0 ? "-" : $"{r.Results.Count(x => x.Agreed == true)}/{compared}"),6} " +
                                  $"{r.MeanConfidence,6:0.00} {r.MeanConfidenceWhenWrong,6:0.00} {r.Brier,6:0.000} {r.MedianMs,7} {r.MaxMs,7}");
            }
        }
        return reports.Count > 0 && reports.All(r => r.Failed == 0) ? 0 : 1;
    }

    private static int Download(string[] args)
    {
        var model = LocalDecisionModelCatalog.FindById(Opt(args, "--model") ?? DecisionSettingsStore.Load().LocalModelId);
        if (LocalDecisionModelCatalog.IsAvailable(model))
        {
            Console.WriteLine($"{model.Id} is already at {LocalDecisionModelCatalog.PathFor(model)}");
            return 0;
        }
        var path = LocalDecisionModelCatalog.PathFor(model);
        var last = DateTime.MinValue;
        LlmModelDownloader.DownloadAsync(model.DownloadUrl, path, new SyncProgress<DownloadProgress>(p =>
        {
            if ((DateTime.UtcNow - last).TotalSeconds < 2) return;
            last = DateTime.UtcNow;
            Console.Error.WriteLine($"  {p.BytesReceived / 1048576} / {p.TotalBytes / 1048576} MB  {p.BytesPerSecond / 1048576:0.0} MB/s");
        }), CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"Downloaded {model.Id} to {path}");
        return 0;
    }

    /// <summary>Reports on the caller's thread, in order — <c>Progress&lt;T&gt;</c> posts to the pool and can reorder lines.</summary>
    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
