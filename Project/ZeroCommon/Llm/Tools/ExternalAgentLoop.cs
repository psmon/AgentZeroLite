using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Common;
using Agent.Common.Llm.Providers;

namespace Agent.Common.Llm.Tools;

/// <summary>
/// AIMODE agent loop that drives an external OpenAI-compatible provider
/// (Ollama/OpenAI/LMStudio) instead of an on-device LLamaSharp model.
///
/// Toolchain stance: <b>Gemma 4 is the standard.</b> We send the same
/// <see cref="AgentToolGrammar.SystemPrompt"/> + tool catalog as the local
/// loop, but <i>without</i> GBNF — REST providers don't expose a grammar
/// hook. Gemma 4 follows the in-context schema reliably; non-Gemma models
/// (OpenAI's gpt-*, Llama-3.x via Ollama, etc.) will likely emit free-form
/// prose around or instead of the JSON envelope. That mismatch is
/// <b>by design</b>: the user has explicitly scoped non-Gemma compatibility
/// as follow-up work, so this loop fails fast (with a clear failure
/// reason) rather than special-casing each model family.
///
/// Stateful concerns the local loop solves with KV cache (rolling system
/// prompt + history) we solve here with an explicit <see cref="LlmMessage"/>
/// list — REST is stateless so each turn replays the full history. The
/// provider's context window bounds growth; we don't trim client-side yet.
/// </summary>
public sealed class ExternalAgentLoop : IAgentLoop
{
    private readonly ILlmProvider _provider;
    private readonly string _model;
    private readonly IAgentToolbelt _host;
    private readonly AgentLoopOptions _opts;
    private readonly List<LlmMessage> _messages = [];
    private bool _isFirstUserSend = true;
    private int _userSendCount;
    private bool _envelopeRepairUsed;
    private int _formatCorrections;
    private bool _disposed;

    public int UserSendCount => _userSendCount;

    /// <summary>Whether the once-per-session inner-args repair has fired.</summary>
    internal bool EnvelopeRepairUsed => _envelopeRepairUsed;

    /// <summary>
    /// How many self-correction feedback turns have been injected this
    /// session. Per-instance (like <see cref="EnvelopeRepairUsed"/>) so a
    /// chronically non-conforming model can't burn the correction budget on
    /// every single user message.
    /// </summary>
    internal int FormatCorrectionsUsed => _formatCorrections;

    public ExternalAgentLoop(ILlmProvider provider, string model, IAgentToolbelt host,
        AgentLoopOptions? opts = null)
    {
        _provider = provider;
        _model = model;
        _host = host;
        _opts = opts ?? new AgentLoopOptions();
    }

    public async Task<AgentLoopRun> RunAsync(string userRequest, CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ExternalAgentLoop));

        _userSendCount++;
        var turns = new List<ToolTurn>();
        string? failure = null;
        var guards = new AgentLoopGuards();

        // First send seeds the system prompt + tool catalog. Follow-up sends
        // append only the new user request — the system message is already in
        // the messages[] list (REST history) and re-sending it would inflate
        // every prompt.
        if (_isFirstUserSend)
        {
            _messages.Add(LlmMessage.System(AgentToolGrammar.BuildSystemPrompt(_opts.DynamicTools)));
            _messages.Add(LlmMessage.User($"--- USER REQUEST ---\n{userRequest}"));
            _isFirstUserSend = false;
        }
        else
        {
            _messages.Add(LlmMessage.User($"--- USER REQUEST ---\n{userRequest}"));
        }

        for (var iter = 0; iter < _opts.MaxIterations; iter++)
        {
            ct.ThrowIfCancellationRequested();

            var (assistantText, callError) = await CallProviderWithRetryAsync(iter, guards, ct);
            if (callError is not null)
            {
                failure = callError;
                break;
            }

            _messages.Add(LlmMessage.Assistant(assistantText!));

            // RCA #3 (2026-05-25 Gemma toolcall RCA): the loop used to
            // `break` on the first unparseable turn. On a REST provider that
            // single bad turn is often transient — a follow-up user-role
            // instruction naming the exact envelope shape lets the model
            // self-repair within the same run. The cap is per-instance so a
            // chronically non-conforming model still fails fast (and can't
            // burn the budget every user message). `return false` = budget
            // exhausted → caller sets `failure` and `break`s.
            bool TryOfferFormatCorrection(string detail, string? offendingPreview, out string instruction)
            {
                instruction = "";
                if (_formatCorrections >= _opts.MaxFormatCorrections) return false;
                _formatCorrections++;
                instruction = BuildFormatCorrectionInstruction(offendingPreview, _opts.DynamicTools);
                AppLogger.Log(
                    $"[ExternalAgentLoop] format correction {_formatCorrections}/{_opts.MaxFormatCorrections} " +
                    $"injected — {detail}");
                return true;
            }

            // Gemma 4 may answer in its native call syntax rather than the envelope; take
            // it as the envelope it means instead of spending a format correction on it.
            if (GemmaNativeToolCall.TryConvert(assistantText, out var nativeEnvelope))
            {
                AppLogger.Log($"[ExternalAgentLoop] native tool-call syntax converted to the JSON envelope at iteration {iter}");
                assistantText = nativeEnvelope;
            }
            var rawJson = ExtractFirstJsonObject(assistantText!);
            if (rawJson is null)
            {
                if (TryOfferFormatCorrection(
                        $"model emitted no JSON envelope at iteration {iter} (non-Gemma toolchain mismatch?)",
                        Truncate(assistantText!, 200), out var noEnvelopeInstruction))
                {
                    _messages.Add(LlmMessage.User(noEnvelopeInstruction));
                    continue;
                }
                // The corrections are spent and the model still writes a plain reply. When it
                // is plainly prose — not a broken envelope — it IS the answer; failing the run
                // threw it away. Measured (2026-10-09, gpt-6-luna on the watch): "why do you
                // keep lying?" got a correct apology three times and the watch got nothing.
                if (LooksLikeProseAnswer(assistantText))
                {
                    AppLogger.Log($"[ExternalAgentLoop] corrections spent; plain reply taken as the answer at iteration {iter}");
                    return new AgentLoopRun(turns, assistantText!.Trim(), TerminatedCleanly: true, FailureReason: null)
                        { GuardStats = guards.Snapshot() };
                }
                failure = $"model emitted no JSON envelope at iteration {iter} after {_formatCorrections} correction(s): \"{Truncate(assistantText!, 200)}\"";
                break;
            }

            ToolCall call;
            try
            {
                call = LocalAgentLoop.ParseToolCall(rawJson);
            }
            catch (JsonException ex)
            {
                // Gemma-4 mimic-the-example regression: the model copies the
                // inner args of `done` verbatim (e.g. {"message":"안녕…"}) and
                // drops the {"tool":"done","args":...} envelope. Once per
                // session — and only if the payload looks unambiguously like
                // a `done` body — wrap it ourselves and re-parse so the turn
                // can still terminate cleanly. Cap is per-instance to avoid
                // masking persistent schema drift; the second occurrence
                // surfaces as a hard failure.
                if (!_envelopeRepairUsed && TryRepairAsDoneEnvelope(rawJson, out var repaired))
                {
                    _envelopeRepairUsed = true;
                    try
                    {
                        call = LocalAgentLoop.ParseToolCall(repaired);
                    }
                    catch (JsonException ex2)
                    {
                        failure = $"model returned unparseable JSON at iteration {iter} (post-repair): {ex2.Message}; raw=\"{Truncate(rawJson, 200)}\"";
                        break;
                    }
                }
                // Not a done-body we can auto-wrap. This is a JSON object we
                // still can't route (missing/duplicate `tool`, malformed
                // `args`, …). Offer the same self-correction feedback turn the
                // no-envelope branch uses — the BuildFormatCorrectionInstruction
                // doc covers exactly this case, and a REST model often fixes an
                // unparseable envelope once told the exact shape. The budget is
                // shared/per-instance so a persistently broken model still
                // fails fast rather than looping.
                else if (TryOfferFormatCorrection(
                             $"model returned unparseable JSON at iteration {iter}: {ex.Message}",
                             Truncate(rawJson, 200), out var badJsonInstruction))
                {
                    _messages.Add(LlmMessage.User(badJsonInstruction));
                    continue;
                }
                else
                {
                    failure = $"model returned unparseable JSON at iteration {iter} after {_formatCorrections} correction(s): {ex.Message}; raw=\"{Truncate(rawJson, 200)}\"";
                    break;
                }
            }

            if (!AgentToolGrammar.IsKnownTool(call.Tool, _opts.DynamicTools))
            {
                // A well-formed envelope naming a tool that doesn't exist.
                // BuildFormatCorrectionInstruction lists the exact KnownTools,
                // so a correction turn is precisely the right nudge — the model
                // usually picks the right name on the retry. Shared per-instance
                // budget keeps a chronically-wrong model failing fast.
                if (TryOfferFormatCorrection(
                        $"model called unknown tool '{call.Tool}' at iteration {iter}",
                        Truncate(rawJson, 200), out var unknownToolInstruction))
                {
                    _messages.Add(LlmMessage.User(unknownToolInstruction));
                    continue;
                }
                failure = $"model called unknown tool '{call.Tool}' at iteration {iter} after {_formatCorrections} correction(s)";
                break;
            }

            if (call.Tool == AgentToolGrammar.DoneToolName)
            {
                var doneMsg = call.Args.TryGetPropertyValue("message", out var m) && m is JsonValue v
                    ? v.GetValue<string>()
                    : "(no message)";
                return new AgentLoopRun(turns, doneMsg, TerminatedCleanly: true, FailureReason: null)
                    { GuardStats = guards.Snapshot() };
            }

            // Same 2-stage repeat defense as LocalAgentLoop. The block message
            // is also fed back through the REST history so the model sees it
            // on the next turn just like any other tool result.
            var blockMsg = guards.CheckRepeat(call, _opts.MaxSameCallRepeats);
            if (blockMsg is not null)
            {
                if (guards.ShouldHardStop(_opts.MaxConsecutiveBlocks))
                {
                    failure = $"aborted after {guards.ConsecutiveBlocks} consecutive blocked repeats";
                    break;
                }
                var blockTurn = new ToolTurn(call, blockMsg);
                turns.Add(blockTurn);
                try { _opts.OnTurnCompleted?.Invoke(blockTurn); } catch { /* UI errors must not break the loop */ }
                _messages.Add(LlmMessage.User(
                    $"--- TOOL RESULT ---\n{blockMsg}\n\n(Reply with the next single JSON tool call. Call \"done\" when satisfied.)"));
                continue;
            }

            string toolResult;
            try
            {
                toolResult = await ExecuteToolAsync(call, ct);
            }
            catch (Exception ex)
            {
                toolResult = $"{{\"error\":\"{EscapeJsonString(ex.Message)}\"}}";
            }
            var turn = new ToolTurn(call, toolResult);
            turns.Add(turn);
            guards.RecordResult(call, toolResult);

            try { _opts.OnTurnCompleted?.Invoke(turn); } catch { /* UI errors must not break the loop */ }

            _messages.Add(LlmMessage.User(
                $"--- TOOL RESULT ---\n{toolResult}\n\n(Reply with the next single JSON tool call. Call \"done\" when satisfied.)"));
        }

        return new AgentLoopRun(
            turns,
            FinalMessage: failure ?? $"max iterations ({_opts.MaxIterations}) reached without 'done'",
            TerminatedCleanly: false,
            FailureReason: failure)
            { GuardStats = guards.Snapshot() };
    }

    /// <summary>
    /// Generates one turn with transient-HTTP retry. Exhausting
    /// <see cref="AgentLoopOptions.MaxLlmRetries"/> turns the next failure
    /// into the loop's overall <c>failure</c>; non-transient exceptions bubble
    /// out immediately so we don't burn the budget on permanent errors
    /// (auth, model-not-found, etc.). OperationCanceledException always
    /// propagates.
    /// </summary>
    private async Task<(string? Text, string? Error)> CallProviderWithRetryAsync(
        int iter, AgentLoopGuards guards, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                return (await GenerateOneTurnAsync(ct), null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (AgentLoopGuards.IsTransientHttpError(ex)
                    && guards.TryConsumeLlmRetry(_opts.MaxLlmRetries))
                {
                    var backoff = guards.CurrentBackoff();
                    if (backoff > TimeSpan.Zero)
                        await Task.Delay(backoff, ct);
                    continue;
                }
                return (null, $"provider call failed at iteration {iter}: {ex.Message}");
            }
        }
    }

    private async Task<string> GenerateOneTurnAsync(CancellationToken ct)
    {
        // M0017 후속 #2: bound each turn with TurnTimeout. Webnori (and other
        // OpenAI-compatible SSE endpoints) occasionally hold the connection
        // open without yielding chunks OR end-of-stream OR an error, so the
        // bare `await foreach` would hang forever. Linked CTS lets the caller
        // still cancel via the outer `ct` while we add our own deadline.
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        turnCts.CancelAfter(_opts.TurnTimeout);
        var turnCt = turnCts.Token;

        var request = new LlmRequest
        {
            Model = _model,
            Messages = _messages.ToList(),
            Temperature = _opts.Temperature,
            MaxTokens = _opts.MaxTokensPerTurn,
        };

        var startedAt = DateTime.UtcNow;
        AppLogger.Log(
            $"[ExternalAgentLoop] turn start — model={_model} historyMsgs={_messages.Count} " +
            $"timeout={_opts.TurnTimeout.TotalSeconds:F0}s maxTokens={_opts.MaxTokensPerTurn}");

        var sb = new StringBuilder();
        var chunksSeen = 0;
        var interval = Math.Max(1, _opts.ProgressTokenInterval);
        try { _opts.OnGenerationProgress?.Invoke("generating", 0); } catch { }
        try
        {
            await foreach (var chunk in _provider.StreamAsync(request, turnCt))
            {
                if (string.IsNullOrEmpty(chunk.Text)) continue;
                sb.Append(chunk.Text);
                // Approximate progress via SSE chunk count — real token count is not
                // exposed by the OpenAI streaming protocol. Each chunk is typically
                // 1–4 tokens, so chunksSeen ≈ tokens / 2.
                chunksSeen++;
                if (chunksSeen % interval == 0)
                {
                    try { _opts.OnGenerationProgress?.Invoke("generating", chunksSeen); }
                    catch { }
                }
            }
        }
        catch (OperationCanceledException) when (turnCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Our deadline fired, not the outer caller's cancel. Surface as
            // TimeoutException so CallProviderWithRetryAsync routes it through
            // AgentLoopGuards.IsTransientHttpError (matches on "timeout") and
            // the MaxLlmRetries budget engages instead of bubbling out as an
            // OperationCanceledException (which would propagate immediately).
            var elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
            AppLogger.Log(
                $"[ExternalAgentLoop] turn TIMEOUT after {elapsed:F1}s chunks={chunksSeen} " +
                $"chars={sb.Length} (limit={_opts.TurnTimeout.TotalSeconds:F0}s)");
            throw new TimeoutException(
                $"External provider stalled for {_opts.TurnTimeout.TotalSeconds:F0}s with no end-of-stream " +
                $"(chunks received: {chunksSeen}, chars buffered: {sb.Length}).");
        }

        var elapsedOk = (DateTime.UtcNow - startedAt).TotalSeconds;
        var text = sb.ToString().Trim();
        var preview = text.Length > 60 ? text[..60].Replace('\n', ' ') + "…" : text.Replace('\n', ' ');
        AppLogger.Log(
            $"[ExternalAgentLoop] turn ok — {elapsedOk:F1}s chunks={chunksSeen} chars={text.Length} preview=\"{preview}\"");
        return text;
    }

    /// <summary>
    /// Pulls the first balanced top-level JSON object from possibly-noisy
    /// model output. Tolerates markdown fences, leading prose, and trailing
    /// commentary. Returns null when no opening brace is found or the object
    /// is unterminated.
    /// </summary>
    /// <summary>
    /// Detects the Gemma-4 inner-args-only payload (an object that lacks a
    /// <c>tool</c> field but carries a string <c>message</c> field) and wraps
    /// it as <c>{"tool":"done","args":&lt;original&gt;}</c>. Returns false if
    /// the payload doesn't unambiguously match the done-body shape — we don't
    /// guess for any other tool because the other tools have required args
    /// the model didn't supply.
    /// </summary>
    internal static bool TryRepairAsDoneEnvelope(string rawJson, out string repaired)
    {
        repaired = "";
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("tool", out _)) return false;
            if (!root.TryGetProperty("message", out var msg)) return false;
            if (msg.ValueKind != JsonValueKind.String) return false;
            repaired = $"{{\"tool\":\"done\",\"args\":{rawJson}}}";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds the self-correction feedback instruction injected (as a user
    /// message) when the model emits a turn we can't route — no JSON envelope
    /// at all, an unparseable JSON object, or a well-formed envelope naming an
    /// unknown tool. It names the exact envelope shape and the known tool set
    /// so the next turn has a concrete target rather than an abstract "you were
    /// wrong". Keeping it terse and imperative matches the
    /// system-prompt tool-calling voice (R-1..R-5, prompts default English).
    /// </summary>
    internal static string BuildFormatCorrectionInstruction(string? offendingPreview,
        IReadOnlyList<DynamicToolSpec>? dynamicTools = null)
    {
        var names = dynamicTools is { Count: > 0 }
            ? AgentToolGrammar.KnownTools.Concat(dynamicTools.Select(t => t.Name))
            : AgentToolGrammar.KnownTools;
        var offending = offendingPreview is null
            ? ""
            : $"\n\nYour previous turn was not a valid tool call (it started with: \"{offendingPreview}\").";
        return "FORMAT ERROR — reply with EXACTLY one JSON tool call and nothing else. " +
               "No prose before or after. The envelope is: " +
               "{\"tool\":\"<tool_name>\",\"args\":{...}} " +
               "where <tool_name> is one of " +
               string.Join(", ", names) + ". " +
               "Call done when the user's request is satisfied." + offending;
    }

    /// <summary>A reply a person can read as it stands: words, no envelope fragments, no code fence.</summary>
    internal static bool LooksLikeProseAnswer(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length < 2) return false;
        if (t.Contains('{') || t.Contains("\"tool\"", StringComparison.Ordinal) || t.Contains("```", StringComparison.Ordinal)) return false;
        return t.Any(char.IsLetter);
    }

    internal static string? ExtractFirstJsonObject(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0) return null;
        var depth = 0;
        var inString = false;
        var escape = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (escape) { escape = false; continue; }
            if (c == '\\') { escape = true; continue; }
            if (c == '"') { inString = !inString; continue; }
            if (inString) continue;
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return text.Substring(start, i - start + 1);
            }
        }
        return null;
    }

    // Tool dispatch is deliberately duplicated from LocalAgentLoop instead of
    // extracted into a shared helper. The 5-tool switch is small and the two
    // loops have different evolution pressures (local will gain GBNF tweaks;
    // external will gain message-trimming / retry policies) — premature
    // abstraction would entangle them.
    private async Task<string> ExecuteToolAsync(ToolCall call, CancellationToken ct)
    {
        switch (call.Tool)
        {
            case "list_terminals":
                return await _host.ListTerminalsAsync(ct);

            case "read_terminal":
            {
                var (g, t) = ReadIntPair(call.Args, "group", "tab");
                var n = ReadInt(call.Args, "last_n", 2000);
                // One flat {ok,text}: the host's own envelope is unwrapped, not nested in a string.
                return TerminalReadResult.Normalize(await _host.ReadTerminalAsync(g, t, n, ct));
            }

            case "send_to_terminal":
            {
                var (g, t) = ReadIntPair(call.Args, "group", "tab");
                var text = ReadString(call.Args, "text", "");
                var ok = await _host.SendToTerminalAsync(g, t, text, ct);
                return JsonSerializer.Serialize(new { ok });
            }

            case "send_key":
            {
                var (g, t) = ReadIntPair(call.Args, "group", "tab");
                var key = ReadString(call.Args, "key", "");
                var ok = await _host.SendKeyAsync(g, t, key, ct);
                return JsonSerializer.Serialize(new { ok });
            }

            case "wait":
            {
                var requested = ReadInt(call.Args, "seconds", 5);
                var seconds = Math.Clamp(requested, 1, 30);
                return await PeerSignalInbox.WaitToolAsync(_opts, seconds, ct);
            }

            // ---- OS-control bridge (mission M0014) -----------------------
            // Mirror of LocalAgentLoop.ExecuteToolAsync. The two switches stay
            // hand-aligned by convention; the small duplication is preferred
            // over premature abstraction (per CLAUDE.md guidance).

            case "os_list_windows":
            {
                var filter = ReadString(call.Args, "title_filter", "");
                return await _host.OsListWindowsAsync(string.IsNullOrEmpty(filter) ? null : filter, ct);
            }

            case "os_screenshot":
            {
                var hwnd = ReadLong(call.Args, "hwnd", 0);
                var grayscale = ReadBool(call.Args, "grayscale", true);
                return await _host.OsScreenshotAsync(hwnd, grayscale, ct);
            }

            case "os_activate":
            {
                var hwnd = ReadLong(call.Args, "hwnd", 0);
                return await _host.OsActivateAsync(hwnd, ct);
            }

            case "os_element_tree":
            {
                var hwnd = ReadLong(call.Args, "hwnd", 0);
                var depth = Math.Clamp(ReadInt(call.Args, "depth", 30), 1, 50);
                var search = ReadString(call.Args, "search", "");
                return await _host.OsElementTreeAsync(hwnd, depth, string.IsNullOrEmpty(search) ? null : search, ct);
            }

            case "chat_read":
            {
                var hwnd = ReadLong(call.Args, "hwnd", 0);
                var scroll = ReadBool(call.Args, "scroll", false);
                var since = ReadString(call.Args, "since", "");
                var maxChars = Math.Clamp(ReadInt(call.Args, "max_chars", 8000), 1000, 30000);
                return await _host.ChatReadAsync(hwnd, scroll, string.IsNullOrWhiteSpace(since) ? null : since, maxChars, ct);
            }

            case "os_mouse_click":
            {
                var x = ReadInt(call.Args, "x", 0);
                var y = ReadInt(call.Args, "y", 0);
                var right = ReadBool(call.Args, "right", false);
                var dbl = ReadBool(call.Args, "double", false);
                return await _host.OsMouseClickAsync(x, y, right, dbl, ct);
            }

            case "os_key_press":
            {
                var key = ReadString(call.Args, "key", "");
                return await _host.OsKeyPressAsync(key, ct);
            }

            case "os_close_window":
            {
                var hwnd = ReadLong(call.Args, "hwnd", 0);
                return await _host.OsCloseWindowAsync(hwnd, ct);
            }

            case "os_list_screens":
                return await _host.OsListScreensAsync(ct);

            case "os_move_window":
            {
                var hwnd = ReadLong(call.Args, "hwnd", 0);
                var screen = ReadInt(call.Args, "screen", 0);
                var maximize = ReadBool(call.Args, "maximize", false);
                return await _host.OsMoveWindowAsync(hwnd, screen, maximize, ct);
            }

            case "os_type_text":
            {
                var text = ReadString(call.Args, "text", "");
                return await _host.OsTypeTextAsync(text, ct);
            }

            case "os_launch":
            {
                var program = ReadString(call.Args, "program", "");
                var file = ReadString(call.Args, "file", "");
                return await _host.OsLaunchAsync(program, string.IsNullOrWhiteSpace(file) ? null : file, ct);
            }

            // ---- Workspace files (mission W8) — mirror of LocalAgentLoop -
            case "read_file":
            {
                var path = ReadString(call.Args, "path", "");
                var maxBytes = ReadInt(call.Args, "max_bytes", FileToolCore.DefaultMaxReadBytes);
                return await _host.ReadFileAsync(path, maxBytes, ct);
            }

            case "write_file":
            {
                var path = ReadString(call.Args, "path", "");
                var content = ReadString(call.Args, "content", "");
                return await _host.WriteFileAsync(path, content, ct);
            }

            case "edit_file":
            {
                var path = ReadString(call.Args, "path", "");
                var oldStr = ReadString(call.Args, "old", "");
                var newStr = ReadString(call.Args, "new", "");
                var replaceAll = ReadBool(call.Args, "replace_all", false);
                return await _host.EditFileAsync(path, oldStr, newStr, replaceAll, ct);
            }

            case "grep":
            {
                var pattern = ReadString(call.Args, "pattern", "");
                var pathFilter = ReadString(call.Args, "path", "");
                var maxResults = ReadInt(call.Args, "max_results", 200);
                return await _host.GrepAsync(pattern, string.IsNullOrEmpty(pathFilter) ? null : pathFilter, maxResults, ct);
            }

            case "list_files":
            {
                var pathFilter = ReadString(call.Args, "path", "");
                var maxEntries = ReadInt(call.Args, "max_entries", 300);
                return await _host.ListFilesAsync(string.IsNullOrEmpty(pathFilter) ? null : pathFilter, maxEntries, ct);
            }

            // ---- Open + web (mission M0032) ------------------------------
            // Toolbelt returns a JSON envelope directly; forward verbatim.

            case "find_files":
            {
                var query = ReadString(call.Args, "query", "");
                var kind = ReadString(call.Args, "kind", "");
                var maxResults = ReadInt(call.Args, "max_results", 20);
                return await _host.FindFilesAsync(query, kind, maxResults, ct);
            }

            case "open_file":
            {
                var path = ReadString(call.Args, "path", "");
                return await _host.OpenFileAsync(path, ct);
            }

            case "stop_media":
                return await _host.StopMediaAsync(ct);

            case "delete_file":
            {
                var path = ReadString(call.Args, "path", "");
                return await _host.DeleteFileAsync(path, ct);
            }

            case "note_save":
            {
                var title = ReadString(call.Args, "title", "");
                var text = ReadString(call.Args, "text", "");
                var append = ReadBool(call.Args, "append", false);
                return await _host.NoteSaveAsync(title, text, append, ct);
            }

            case "note_read":
            {
                var title = ReadString(call.Args, "title", "");
                return await _host.NoteReadAsync(string.IsNullOrWhiteSpace(title) ? null : title, ct);
            }

            case "web_search":
            {
                var query = ReadString(call.Args, "query", "");
                var maxResults = Math.Clamp(ReadInt(call.Args, "max_results", 5), 1, 10);
                return await _host.WebSearchAsync(query, maxResults, ct);
            }

            case "web_open":
            {
                var url = ReadString(call.Args, "url", "");
                var tab = ReadInt(call.Args, "tab", 0);
                return await _host.WebOpenAsync(url, tab, ct);
            }

            case "web_read":
            {
                var tab = ReadInt(call.Args, "tab", 0);
                var mode = ReadString(call.Args, "mode", "summary");
                var find = ReadString(call.Args, "find", "");
                var maxChars = ReadInt(call.Args, "max_chars", 0);
                return await _host.WebReadAsync(tab, mode, string.IsNullOrEmpty(find) ? null : find, maxChars, ct);
            }

            default:
                if (DynamicToolCatalog.Contains(_opts.DynamicTools, call.Tool))
                    return await _host.CallDynamicToolAsync(call.Tool, call.Args, ct);
                return $"{{\"error\":\"unknown tool {EscapeJsonString(call.Tool)}\"}}";
        }
    }

    private static (int, int) ReadIntPair(JsonObject args, string a, string b)
        => (ReadInt(args, a, 0), ReadInt(args, b, 0));

    private static int ReadInt(JsonObject args, string key, int fallback)
        => args.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<int>(out var i)
            ? i
            : fallback;

    private static string ReadString(JsonObject args, string key, string fallback)
        => args.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s)
            ? s
            : fallback;

    private static long ReadLong(JsonObject args, string key, long fallback)
        => args.TryGetPropertyValue(key, out var v) && v is JsonValue jv
            && (jv.TryGetValue<long>(out var l) || (jv.TryGetValue<int>(out var i) && (l = i) == l))
            ? l
            : fallback;

    private static bool ReadBool(JsonObject args, string key, bool fallback)
        => args.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b)
            ? b
            : fallback;

    private static string EscapeJsonString(string s)
        => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        if (_provider is IDisposable d) d.Dispose();
        return ValueTask.CompletedTask;
    }
}
