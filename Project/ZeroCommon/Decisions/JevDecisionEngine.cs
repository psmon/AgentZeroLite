using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agent.Common.Decisions;

// TypeSafe's System One wire format (https://docs.typesafe.ai/primitives/choice): one request carries a
// state and a map of typed questions; one response carries an answer per question id. Ported from
// agent-one's JevClient — same endpoint, same shapes, same failure sentences.

internal sealed class JevRequest
{
    [JsonPropertyName("state")] public string State { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "jev-latest";
    [JsonPropertyName("questions")] public Dictionary<string, JevQuestion> Questions { get; set; } = [];
}

internal sealed class JevQuestion
{
    /// <summary>"choice", "score" or "noul".</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "noul";
    [JsonPropertyName("instructions")] public string Instructions { get; set; } = "";
    [JsonPropertyName("criteria")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Criteria { get; set; }
}

internal sealed class JevResponse
{
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("answers")] public Dictionary<string, JevAnswer>? Answers { get; set; }
    [JsonPropertyName("usage")] public JevUsage? Usage { get; set; }
    [JsonPropertyName("error")] public JevError? Error { get; set; }
}

internal sealed class JevAnswer
{
    [JsonPropertyName("choice")] public string? Choice { get; set; }
    [JsonPropertyName("noul")] public double? Noul { get; set; }
    [JsonPropertyName("confidence")] public double? Confidence { get; set; }
    [JsonPropertyName("probabilities")] public Dictionary<string, double>? Probabilities { get; set; }
}

internal sealed class JevUsage
{
    [JsonPropertyName("input_tokens")] public int InputTokens { get; set; }
    [JsonPropertyName("output_tokens")] public int OutputTokens { get; set; }
}

internal sealed class JevError
{
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
}

/// <summary>
/// TypeSafe's hosted Jev. Not an LLM: it returns typed judgements, never text, so it sits beside the
/// chat providers, not among them.
/// </summary>
public sealed class JevDecisionEngine : IDecisionEngine, IDisposable
{
    private const string DecisionId = "decision";

    private readonly HttpClient _http;
    private readonly string _model;
    private readonly bool _hasKey;

    public JevDecisionEngine(DecisionSettings settings, HttpMessageHandler? handler = null)
    {
        _model = string.IsNullOrWhiteSpace(settings.JevModel) ? "jev-latest" : settings.JevModel.Trim();
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        _http.BaseAddress = new Uri(settings.JevBaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.JevTimeoutSeconds, 5, 300));

        var (key, source) = DecisionSettingsStore.ResolveJevKey(settings);
        KeySource = source;
        _hasKey = key.Length > 0;
        if (_hasKey) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("agentzero-lite");
    }

    public string Name => DecisionEngineKinds.Jev;

    public bool HasKey => _hasKey;

    /// <summary>Where the key came from — never the key itself.</summary>
    public string KeySource { get; }

    private const string NoKey = "no TypeSafe key — Settings → Decision AI, or `-cli decide import-key`";

    public async Task<Decision> ChooseAsync(string state, string question, IReadOnlyList<DecisionOption> options, CancellationToken ct)
    {
        if (DecisionEngineExtensions.Trivial(options, Name) is { } trivial) return trivial;
        if (!_hasKey) return Decision.Failed(NoKey, 0, Name);

        var request = new JevRequest
        {
            State = state,
            Model = _model,
            Questions = new()
            {
                [DecisionId] = new()
                {
                    Type = "choice",
                    Instructions = question,
                    Criteria = options.ToDictionary(o => o.Name, o => o.Description, StringComparer.Ordinal),
                },
            },
        };

        var sw = Stopwatch.StartNew();
        var (parsed, failure) = await PostAsync(request, ct);
        sw.Stop();
        if (failure is not null) return Decision.Failed(failure, sw.ElapsedMilliseconds, Name);

        if (parsed!.Answers is null || !parsed.Answers.TryGetValue(DecisionId, out var answer))
            return Decision.Failed("answered without the question that was asked", sw.ElapsedMilliseconds, Name);
        if (string.IsNullOrWhiteSpace(answer.Choice))
            return Decision.Failed("answer carried no choice", sw.ElapsedMilliseconds, Name);
        // An option we never offered means the request and the answer drifted apart — refuse it.
        if (!options.Any(o => string.Equals(o.Name, answer.Choice, StringComparison.Ordinal)))
            return Decision.Failed($"chose '{answer.Choice}', which was not one of the options", sw.ElapsedMilliseconds, Name);

        return new Decision(true, answer.Choice!, answer.Confidence ?? 0,
            answer.Probabilities ?? new Dictionary<string, double>(),
            $"{parsed.Model ?? _model} · {sw.ElapsedMilliseconds} ms" +
                (parsed.Usage is { } u ? $" · {u.InputTokens}+{u.OutputTokens} tokens" : ""),
            sw.ElapsedMilliseconds, Name);
    }

    public async Task<DecisionCheck> CheckAsync(CancellationToken ct)
    {
        if (!_hasKey) return new DecisionCheck(false, NoKey);
        var request = new JevRequest
        {
            State = "AgentZero is verifying that its TypeSafe credentials work.",
            Model = _model,
            Questions = new() { ["reachable"] = new() { Type = "noul", Instructions = "Is this text about verifying credentials?" } },
        };
        var sw = Stopwatch.StartNew();
        var (parsed, failure) = await PostAsync(request, ct);
        sw.Stop();
        if (failure is not null) return new DecisionCheck(false, failure);
        if (parsed!.Answers is null || !parsed.Answers.TryGetValue("reachable", out var answer))
            return new DecisionCheck(false, "answered without the question that was asked");
        var noul = answer.Noul is { } n ? $", noul {n:0.00}" : "";
        var tokens = parsed.Usage is { } usage ? $", {usage.InputTokens}+{usage.OutputTokens} tokens" : "";
        return new DecisionCheck(true, $"✓ {parsed.Model ?? _model} · {sw.ElapsedMilliseconds} ms{noul}{tokens} · key from {KeySource}");
    }

    /// <summary>One POST, with every transport failure already turned into a sentence.</summary>
    private async Task<(JevResponse? Parsed, string? Failure)> PostAsync(JevRequest request, CancellationToken ct)
    {
        var url = $"{_http.BaseAddress}systemone";
        HttpResponseMessage response;
        try
        {
            response = await _http.PostAsJsonAsync("systemone", request, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, $"timed out calling {url}");
        }
        catch (HttpRequestException ex)
        {
            return (null, $"cannot reach {url} — {ex.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            // The body of a rejection is not echoed: some gateways quote the presented token back.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (null, $"HTTP {(int)response.StatusCode} — the TypeSafe key was rejected");
            if (!response.IsSuccessStatusCode)
                return (null, $"HTTP {(int)response.StatusCode} from {url}: {Trim(body)}");

            JevResponse? parsed;
            try { parsed = JsonSerializer.Deserialize<JevResponse>(body); }
            catch (JsonException) { return (null, $"{url} did not return JSON: {Trim(body)}"); }
            if (parsed is null) return (null, $"{url} returned an empty body");
            if (parsed.Error is { } error) return (null, "TypeSafe error: " + (error.Message ?? error.Type ?? "unknown"));
            return (parsed, null);
        }
    }

    private static string Trim(string body) => body.Length <= 300 ? body : body[..300] + "...";

    public void Dispose() => _http.Dispose();
}
