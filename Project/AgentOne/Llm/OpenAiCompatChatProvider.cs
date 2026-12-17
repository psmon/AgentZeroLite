using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentOne.Services;

namespace AgentOne.Llm;

/// <summary>
/// Talks to any OpenAI-compatible <c>/chat/completions</c> endpoint — the one
/// wire format that covers OpenAI, Ollama, LM Studio, vLLM, llama.cpp's server
/// and the gateway crowd, which is why v0 implements it and nothing else.
///
/// The API key is read from the environment variable named in the config; it is
/// never persisted. An empty key is allowed, because local servers do not want one.
/// </summary>
public sealed partial class OpenAiCompatChatProvider : IChatProvider, IModelCatalog, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly double? _temperature;
    private readonly int? _maxTokens;
    private readonly string _keySource;
    private readonly string _keyAdvice;
    private readonly bool _hasKey;

    public string Name => "openai";

    /// <summary>How long a stream may go silent before it counts as stalled. Null: the request timeout. Tests shorten it.</summary>
    internal TimeSpan? StreamIdleTimeout { get; set; }

    public OpenAiCompatChatProvider(AgentConfig config, HttpMessageHandler? handler = null)
    {
        _model = config.Model;
        // Measured 2026-10-09 against api.openai.com: gpt-5-mini refused temperature 0.2
        // ("unsupported_value", only the default 1), gpt-4o-mini took it. The model name
        // decides, not the base URL, so OpenRouter's "openai/gpt-5" is covered too.
        _temperature = IsReasoningModel(config.Model) ? null : config.Temperature;
        // Same rule as temperature: OpenAI reasoning models reject max_tokens (they use
        // max_completion_tokens), so leave it out for them. 0 means "server default".
        _maxTokens = IsReasoningModel(config.Model) || config.MaxTokens <= 0 ? null : config.MaxTokens;

        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        _http.BaseAddress = new Uri(config.BaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds);

        // One resolver decides where the key comes from — stored first, then the
        // environment — so every message here can name the same places.
        var resolved = ApiKey.Resolve(config);
        _keySource = resolved.Source;
        _keyAdvice = ApiKey.WhereToPutIt(config);
        _hasKey = resolved.Found;
        if (_hasKey)
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resolved.Value!);

        _http.DefaultRequestHeaders.UserAgent.ParseAdd("agent-one");

        // The strong model is asked to think: a design or a redo plan legitimately
        // reasons far longer than a tool step. Measured (2026-11-07): qwen's redo
        // plan was cut at 60 000 characters of reasoning, 15 minutes in.
        if (config.KeySlot == CredentialStore.Slot.Reasoning)
        {
            ThinkingLimitChars = ReasoningThinkingLimitChars;
            ReplyLimitChars = ReasoningReplyLimitChars;
            ThinkingLimitTime = ReasoningThinkingLimitTime;
            FirstFrameTimeout = ReasoningFirstFrameTimeout;
            // A server may hold the headers back until the prompt is read, too: the
            // request's own timeout must not cut what the first-frame allowance permits.
            if (_http.Timeout < ReasoningFirstFrameTimeout) _http.Timeout = ReasoningFirstFrameTimeout;
        }
        _idle = TimeSpan.FromSeconds(config.TimeoutSeconds);
    }

    /// <summary>The configured idle limit — kept apart from the request timeout, which the strong model widens.</summary>
    private readonly TimeSpan _idle;

    /// <summary>
    /// How long the strong model may take before its first frame. Measured (2026-11-18, qwen3.8-27b
    /// Q4 on LM Studio): a design request sat silent past the 120 s idle limit and was cut with 0
    /// characters received — the server reads the whole prompt before it streams anything, and the
    /// design prompt carries the workspace guide, the probe's files and the earlier answers (20 000
    /// characters of AGENTS.md alone took 30 s to the first frame). Silence before the first frame is
    /// the prompt being read; silence after it is a stall.
    /// </summary>
    public static readonly TimeSpan ReasoningFirstFrameTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The idle limit before the first data frame. Null: the same as the idle limit.</summary>
    public TimeSpan? FirstFrameTimeout { get; init; }

    /// <summary>The strong model's reasoning budget before a reply counts as a runaway.</summary>
    public const int ReasoningThinkingLimitChars = 240_000;

    /// <summary>The strong model's reasoning time before a reply counts as a runaway.</summary>
    public static readonly TimeSpan ReasoningThinkingLimitTime = TimeSpan.FromMinutes(40);

    /// <summary>OpenAI reasoning models — gpt-5 and later (not the -chat variants) and o1/o3/o4* — take only the default temperature.</summary>
    internal static bool IsReasoningModel(string? model)
    {
        if (string.IsNullOrEmpty(model)) return false;
        var m = model.ToLowerInvariant();
        var slash = m.LastIndexOf('/');
        if (slash >= 0) m = m[(slash + 1)..];
        if (m.StartsWith("gpt-", StringComparison.Ordinal))
        {
            // gpt-5, gpt-5.6-luna, gpt-6-luna …: every generation from 5 on is a reasoning
            // model (measured: gpt-6-luna refused max_tokens and temperature 0.2 like gpt-5-mini);
            // only the "-chat" variants still take a temperature.
            var end = 4;
            while (end < m.Length && char.IsDigit(m[end])) end++;
            return int.TryParse(m.AsSpan(4, end - 4), out var generation) && generation >= 5 && !m.Contains("-chat");
        }
        return m.Length > 1 && m[0] == 'o' && char.IsDigit(m[1]);
    }

    public async Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct, Action<string>? onDelta = null)
    {
        // Streaming is asked for only when someone is watching. It costs an extra
        // parse per chunk and, on a provider that mishandles it, an extra way to
        // fail — so a non-interactive run keeps the simpler request.
        if (onDelta is not null) return await StreamAsync(messages, onDelta, ct);

        var request = new ChatCompletionRequest
        {
            Model = _model,
            Messages = [.. messages],
            Temperature = _temperature,
            MaxTokens = _maxTokens,
            Stream = false
        };

        HttpResponseMessage response;
        try
        {
            response = await _http.PostAsJsonAsync(
                "chat/completions", request, AgentOneWireJson.Default.ChatCompletionRequest, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChatProviderStalledException($"{_http.BaseAddress}chat/completions did not answer within {_http.Timeout.TotalSeconds:0}s");
        }
        catch (HttpRequestException ex)
        {
            throw new ChatProviderStalledException($"cannot reach {_http.BaseAddress}chat/completions: {ex.Message}", 0, ex, dropped: true);
        }

        string body;
        try { body = await response.Content.ReadAsStringAsync(ct); }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw new ChatProviderStalledException(
                $"{_http.BaseAddress}chat/completions: the connection dropped mid-answer: {ex.Message}", 0, ex, dropped: true);
        }

        if (!response.IsSuccessStatusCode)
            throw new ChatProviderException($"HTTP {(int)response.StatusCode} from provider: {Trim(body)}");

        ChatCompletionResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(body, AgentOneWireJson.Default.ChatCompletionResponse);
        }
        catch (JsonException ex)
        {
            throw new ChatProviderException($"provider returned non-JSON body: {Trim(body)}", ex);
        }

        if (parsed?.Error is { } error)
            throw new ChatProviderException($"provider error: {error.Message ?? error.Type ?? "unknown"}");

        var content = parsed?.Choices?.FirstOrDefault()?.Message?.Content;
        if (string.IsNullOrWhiteSpace(content))
            throw new ChatProviderException($"provider returned no message content: {Trim(body)}");

        return content;
    }

    /// <summary>
    /// The same completion over server-sent events. Each chunk is handed to
    /// <paramref name="onDelta"/> as it lands and also accumulated, so the caller
    /// still gets one whole reply to parse — the deltas are for showing progress,
    /// never for deciding what the model said.
    /// </summary>
    private async Task<string> StreamAsync(IReadOnlyList<ChatMessage> messages, Action<string> onDelta, CancellationToken ct)
    {
        var request = new ChatCompletionRequest
        {
            Model = _model,
            Messages = [.. messages],
            Temperature = _temperature,
            MaxTokens = _maxTokens,
            Stream = true
        };

        var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(request, AgentOneWireJson.Default.ChatCompletionRequest)
        };

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChatProviderStalledException($"{_http.BaseAddress}chat/completions did not answer within {_http.Timeout.TotalSeconds:0}s");
        }
        catch (HttpRequestException ex)
        {
            throw new ChatProviderStalledException($"cannot reach {_http.BaseAddress}chat/completions: {ex.Message}", 0, ex, dropped: true);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                throw new ChatProviderException($"HTTP {(int)response.StatusCode} from provider: {Trim(body)}");
            }

            var whole = new System.Text.StringBuilder();
            var thinkTail = new System.Text.StringBuilder();
            int thinking = 0, thinkingChecked = 0, contentChecked = 0;
            var started = System.Diagnostics.Stopwatch.StartNew();
            // What it was thinking when it was cut off goes into the message (and so the
            // session log): measured (2026-11-16), five runaways in one evening left nothing
            // to tell a loop of doubt from a plan being written out in the wrong channel.
            ChatProviderStalledException Degenerate(string what, int received, string? loop = null, bool overlong = false) =>
                new($"{_model} {what} — the call was cut off" + ThoughtTail(thinkTail), received, degenerate: true, loop: loop, overlong: overlong);

            // HttpClient.Timeout stops at the headers when they are read first, so
            // the body has no clock of its own. Measured (2026-09-29): a design
            // call got its headers, then nothing, and the chat sat for 36 minutes
            // with the socket open and no way out but Ctrl+C. Every line —
            // keep-alive comments included — restarts this timer; silence for a
            // whole timeout ends the read as a stall, which callers can retry.
            var idleLimit = StreamIdleTimeout ?? _idle;
            var firstLimit = FirstFrameTimeout is { } first && first > idleLimit ? first : idleLimit;
            var framed = false;
            string? finish = null;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(firstLimit);

            try
            {
                using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
                using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);

                while (await reader.ReadLineAsync(idle.Token) is { } line)
                {
                    // Reset the idle clock only on a real SSE data frame. A server that
                    // keeps the socket warm with comment lines (": ping") or blank
                    // separators while the model produces no token would otherwise reset
                    // the clock on every keep-alive and never time out — the call then
                    // hangs forever on a stream that is technically "not silent" but is
                    // sending nothing. Only forward progress (a data frame) earns more time.
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

                    idle.CancelAfter(idleLimit);
                    framed = true;

                    var payload = line[5..].Trim();
                    if (payload.Length == 0 || payload == "[DONE]") continue;

                    var (piece, thought, reason) = ChunkParts(payload);
                    if (reason is not null) finish = reason;

                    // A thinking model streams its reasoning first, and every such
                    // frame is forward progress to the idle clock above — so a
                    // reasoning that never ends never times out. Measured
                    // (2026-11-07, gemma-4 on LM Studio): one step sat 44 minutes
                    // on "thinking about what came back" with nothing on screen.
                    if (thought.Length > 0)
                    {
                        thinking += thought.Length;
                        thinkTail.Append(thought);
                        if (thinkTail.Length > 8_192) thinkTail.Remove(0, thinkTail.Length - 4_096);
                        if (whole.Length == 0 && thinking > ThinkingLimitChars)
                            throw Degenerate($"thought for {thinking:N0} chars without starting an answer", whole.Length);
                        // A slow server makes a character budget a long wait: measured
                        // (2026-11-07) gemma at ~15 tok/s sat 34 minutes on one step's
                        // reasoning, still under the budget. Time bounds it too.
                        if (whole.Length == 0 && started.Elapsed > ThinkingLimitTime)
                            throw Degenerate($"thought for {started.Elapsed.TotalMinutes:0} minutes ({thinking:N0} chars) without starting an answer", whole.Length);
                        if (thinking - thinkingChecked >= 2_000)
                        {
                            thinkingChecked = thinking;
                            if (RepeatingTail(thinkTail) is { } period)
                                throw Degenerate($"its reasoning went into a loop (a {period}-char cycle)", whole.Length);
                            // The loop a small model actually falls into is not exact: measured (2026-12-17, PDSA
                            // cycle 3), five reasonings ran to the 24,000-char cap — 6 to 10 minutes each, 36 % of a
                            // 134-minute turn — circling one sentence with a word changed between rounds ("Wait, I see
                            // the error in my edit_file attempt … It should match! Maybe there's a-"). Same sentence,
                            // four times, is a loop whatever lies between.
                            if (whole.Length == 0 && RepeatedSentence(thinkTail) is { } again)
                                throw Degenerate($"its reasoning kept coming back to one sentence ({thinking:N0} chars)", whole.Length, again);
                        }
                    }

                    if (piece.Length == 0) continue;

                    whole.Append(piece);
                    onDelta(piece);

                    // A reply with no end: the reasoning has a budget, and so does what follows it.
                    if (whole.Length > ReplyLimitChars)
                        throw Degenerate($"its reply ran past {ReplyLimitChars:N0} chars without ending", whole.Length, overlong: true);

                    // The same collapse in the answer itself ("을 아수 을 아수 …"):
                    // tokens keep flowing, so only the content shows it.
                    if (whole.Length - contentChecked >= 2_000)
                    {
                        contentChecked = whole.Length;
                        if (RepeatingTail(whole) is { } period)
                            throw Degenerate($"its answer went into a loop (a {period}-char cycle)", whole.Length);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ChatProviderStalledException(
                    (framed
                        ? $"{_http.BaseAddress}chat/completions stopped sending for {idleLimit.TotalSeconds:0}s "
                        : $"{_http.BaseAddress}chat/completions sent no first frame within {firstLimit.TotalSeconds:0}s ") +
                    $"({whole.Length:N0} chars received)", whole.Length);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                // "The response ended prematurely", a reset socket: the request
                // was fine, the line was not. The same messages may be sent again.
                // How far it had got says whether the server cut a long think (measured 2026-11-18: the
                // strong model's design dropped at 416 s and 623 s with 0 answer characters).
                throw new ChatProviderStalledException(
                    $"{_http.BaseAddress}chat/completions: the connection dropped mid-answer " +
                    $"({whole.Length:N0} chars received, {thinking:N0} chars of reasoning, {started.Elapsed.TotalSeconds:0}s): {ex.Message}",
                    whole.Length, ex, dropped: true);
            }

            // Measured (2026-11-18): a design call ran 750 s and ended with nothing but
            // "streamed no content" — whether it hit a length cap or closed after reasoning
            // could not be told afterwards. The finish reason, how much it thought and its
            // last thoughts now go into the message, and so into the session log.
            // A reply that thought and then closed with nothing said is the runaway in another shape:
            // measured (2026-11-18), gemma drafted a whole build_timeline.py in its reasoning (10,401
            // chars, finish_reason stop) and answered nothing — a ProviderError that ended a 57-step turn.
            // As a degenerate stall it gets the loop's runaway retry and its "do not draft in reasoning".
            if (whole.Length == 0 && thinking > 0)
                throw Degenerate($"thought for {thinking:N0} chars and closed (finish_reason: {finish ?? "none"}) without an answer", 0);

            if (whole.Length == 0)
                throw new ChatProviderException(
                    $"{_http.BaseAddress}chat/completions streamed no content" +
                    $" (finish_reason: {finish ?? "none"}, {thinking:N0} chars of reasoning, {started.Elapsed.TotalSeconds:0}s)" +
                    ThoughtTail(thinkTail));

            return whole.ToString();
        }
    }

    /// <summary>
    /// The text in one SSE payload, or nothing. A chunk that does not parse is
    /// skipped rather than fatal: providers interleave keep-alives and metadata
    /// frames, and losing the run over one of those would be absurd.
    /// </summary>
    /// <summary>Reasoning past this many characters, with no answer begun, is a runaway — not thinking.</summary>
    public int ThinkingLimitChars { get; init; } = 24_000;

    /// <summary>The end of a cut-off reasoning, flattened to one line, for the log.</summary>
    private static string ThoughtTail(System.Text.StringBuilder tail)
    {
        if (tail.Length == 0) return "";
        var text = tail.ToString();
        text = string.Join(' ', text[Math.Max(0, text.Length - 400)..].Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "" : " · last thoughts: …" + text;
    }

    /// <summary>
    /// A reply (an answer or one tool call) longer than this is cut off. A step writes one file or makes one call; the
    /// largest file a build here has needed was about 7,000 characters, and edit_file exists so that a change never
    /// re-sends a whole file.
    /// </summary>
    public int ReplyLimitChars { get; init; } = 48_000;

    /// <summary>The strong model's reply budget: a design or a redo plan is prose, and may be long.</summary>
    public const int ReasoningReplyLimitChars = 160_000;

    /// <summary>Reasoning longer than this, with no answer begun, is a runaway too — the everyday model's step is not a design.</summary>
    public TimeSpan ThinkingLimitTime { get; init; } = TimeSpan.FromMinutes(12);

    /// <summary>The window a repetition must fill to count as a loop, and the longest cycle looked for.</summary>
    internal const int LoopWindow = 1_600, LoopMaxPeriod = 256;

    /// <summary>
    /// The period of a cycle the text's tail is stuck in, or null. Exact
    /// repetition over 1 600 characters is not prose: a sentence, a table rule
    /// or a code line repeats a few times, not forty.
    /// </summary>
    internal static int? RepeatingTail(System.Text.StringBuilder text)
    {
        if (text.Length < LoopWindow + LoopMaxPeriod) return null;
        var s = text.ToString(text.Length - LoopWindow - LoopMaxPeriod, LoopWindow + LoopMaxPeriod);
        var tail = s.AsSpan(LoopMaxPeriod);
        for (var p = 1; p <= LoopMaxPeriod; p++)
        {
            if (!tail.SequenceEqual(s.AsSpan(LoopMaxPeriod - p, LoopWindow))) continue;
            // A run of one character (a long ---- rule, spaces) is layout, not a loop.
            return tail.ToString().Distinct().Count() <= 2 ? null : p;
        }
        return null;
    }

    /// <summary>A sentence must be this long (normalised) and come back this often to count as a reasoning loop.</summary>
    internal const int SentenceMinChars = 40, SentenceRepeats = 4;

    /// <summary>
    /// A sentence of at least <see cref="SentenceMinChars"/> characters that the text's tail holds
    /// <see cref="SentenceRepeats"/> times or more, or null. Compared after lower-casing, dropping backticks and
    /// collapsing whitespace, so a round that only reflows the same words still matches. Prose restates a point once
    /// or twice; four times in a few thousand characters is a reasoning going round.
    /// </summary>
    internal static string? RepeatedSentence(System.Text.StringBuilder text)
    {
        if (text.Length < SentenceMinChars * SentenceRepeats) return null;
        var counts = new Dictionary<string, (int Count, string Shown)>(StringComparer.Ordinal);
        foreach (var raw in SentenceSplit().Split(text.ToString()))
        {
            var shown = string.Join(' ', raw.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
            var key = shown.Replace("`", "").ToLowerInvariant();
            if (key.Length < SentenceMinChars || key.Count(char.IsLetter) < SentenceMinChars / 2) continue;
            var seen = counts.TryGetValue(key, out var c) ? c.Count + 1 : 1;
            counts[key] = (seen, shown);
            if (seen >= SentenceRepeats) return shown.Length <= 240 ? shown : shown[..237] + "...";
        }
        return null;
    }

    // A sentence ends at . ! ? followed by space, or at a line break.
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[.!?])\s+|\n+")]
    private static partial System.Text.RegularExpressions.Regex SentenceSplit();

    /// <summary>The answer text and the reasoning text of one SSE payload; empty when it carries neither.</summary>
    internal static (string Content, string Reasoning, string? FinishReason) ChunkParts(string payload)
    {
        try
        {
            var choice = JsonSerializer.Deserialize(payload, AgentOneWireJson.Default.ChatCompletionChunk)?.Choices?.FirstOrDefault();
            var delta = choice?.Delta;
            return (delta?.Content ?? "", delta?.ReasoningContent ?? delta?.Reasoning ?? "", choice?.FinishReason);
        }
        catch (JsonException)
        {
            return ("", "", null);
        }
    }

    internal static string ChunkContent(string payload)
    {
        try
        {
            var chunk = JsonSerializer.Deserialize(payload, AgentOneWireJson.Default.ChatCompletionChunk);
            return chunk?.Choices?.FirstOrDefault()?.Delta?.Content ?? "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>
    /// GET /models. Every failure is translated into something the operator can
    /// act on — above all a 401/403, which almost always means the API key, and
    /// which is the whole reason this doubles as the health check.
    /// </summary>
    public async Task<ModelCatalogResult> ListModelsAsync(CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync("models", ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return ModelCatalogResult.Failure($"timed out asking {_http.BaseAddress}models");
        }
        catch (HttpRequestException ex)
        {
            return ModelCatalogResult.Failure($"cannot reach {_http.BaseAddress}models — {ex.Message}");
        }

        var body = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            return ModelCatalogResult.Failure(_hasKey
                ? $"HTTP {(int)response.StatusCode} — the endpoint rejected the key from {_keySource}"
                : $"HTTP {(int)response.StatusCode} — no API key found · {_keyAdvice}");
        }

        if (!response.IsSuccessStatusCode)
            return ModelCatalogResult.Failure($"HTTP {(int)response.StatusCode} from {_http.BaseAddress}models: {Trim(body)}");

        ModelListResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(body, AgentOneWireJson.Default.ModelListResponse);
        }
        catch (JsonException)
        {
            return ModelCatalogResult.Failure($"{_http.BaseAddress}models did not return JSON: {Trim(body)}");
        }

        if (parsed?.Error is { } error)
            return ModelCatalogResult.Failure("endpoint error: " + (error.Message ?? error.Type ?? "unknown"));

        var models = (parsed?.Data ?? [])
            .Select(m => m.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        if (models.Length == 0)
            return ModelCatalogResult.Failure($"{_http.BaseAddress}models answered, but listed no models");

        return ModelCatalogResult.Success(models, $"{models.Length} models from {_http.BaseAddress}models");
    }

    private static string Trim(string body) =>
        body.Length <= 400 ? body : body[..400] + "...";

    public void Dispose() => _http.Dispose();
}
