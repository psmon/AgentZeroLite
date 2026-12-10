using System.Text.Json.Serialization;

namespace Agent.Common.Decisions;

/// <param name="Name">The identifier the engine returns when this option wins.</param>
/// <param name="Description">What the option means. Both name and description reach the engine.</param>
public readonly record struct DecisionOption(string Name, string Description);

/// <summary>
/// One judgement: which option won, how sure the engine is, and the whole distribution.
/// The shape is agent-one's (<c>Project/AgentOne/Llm/Decision</c>) so a result reads the same
/// whichever product produced it; agent-one references nothing here, so the type is repeated
/// rather than shared.
/// </summary>
/// <param name="Ok">False when no decision could be made; <paramref name="Message"/> says why.</param>
/// <param name="Choice">The winning option's name, or empty when Ok is false.</param>
/// <param name="Confidence">0–1. For Jev it is the service's figure; for a local engine the top probability.</param>
/// <param name="Probabilities">The full distribution, so callers are never limited to our reading of it.</param>
/// <param name="Engine">Which engine answered — "jev", "local:&lt;model id&gt;".</param>
/// <param name="Called">False when the answer was reached without asking an engine (one option).</param>
public sealed record Decision(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("confidence")] double Confidence,
    [property: JsonPropertyName("probabilities")] IReadOnlyDictionary<string, double> Probabilities,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("elapsedMs")] long ElapsedMs,
    [property: JsonPropertyName("engine")] string Engine = "",
    [property: JsonPropertyName("called")] bool Called = true)
{
    public static Decision Failed(string message, long elapsedMs = 0, string engine = "") =>
        new(false, "", 0, new Dictionary<string, double>(), message, elapsedMs, engine);

    /// <summary>The options ordered by probability, strongest first — for showing the runner-up.</summary>
    [JsonIgnore]
    public IEnumerable<KeyValuePair<string, double>> Ranked =>
        Probabilities.OrderByDescending(p => p.Value);

    /// <summary>Whether the answer is sure enough to act on without asking a person.</summary>
    public bool Clears(double floor) => Ok && Confidence >= floor;
}

/// <param name="Ok">True when the engine answered a real question.</param>
/// <param name="Message">One line for the operator — what worked, or exactly what did not.</param>
public readonly record struct DecisionCheck(bool Ok, string Message);

/// <summary>
/// Picks one option from a short list, and says how sure it is — a "System One" judgement.
///
/// <para>Deliberately not a chat model: it neither generates text nor holds a conversation.
/// The code (or an LLM) proposes the options; this decides between them, and the confidence is
/// what lets the caller act on the answer without asking a person.</para>
/// </summary>
public interface IDecisionEngine
{
    /// <summary>"jev" or "local:&lt;model id&gt;".</summary>
    string Name { get; }

    /// <param name="state">The context to judge: the request, plus what is known so far.</param>
    /// <param name="question">What is being decided, phrased as a question or criterion.</param>
    /// <param name="options">The candidates. Fewer than two is not a decision.</param>
    Task<Decision> ChooseAsync(string state, string question, IReadOnlyList<DecisionOption> options, CancellationToken ct);

    /// <summary>The smallest real question, to prove the engine works and give a first latency figure.</summary>
    Task<DecisionCheck> CheckAsync(CancellationToken ct);
}

public static class DecisionEngineExtensions
{
    /// <summary>
    /// A yes/no question as a two-option choice (<c>true</c> / <c>false</c>, Jev's "noul" names),
    /// so every engine answers it the same way. <see cref="Decision.Probabilities"/>["true"] is P(yes).
    /// </summary>
    public static Task<Decision> YesNoAsync(this IDecisionEngine engine, string state, string question, CancellationToken ct) =>
        engine.ChooseAsync(state, question,
        [
            new DecisionOption("true", "The proposition is true."),
            new DecisionOption("false", "The proposition is false."),
        ], ct);

    /// <summary>The answers that need no engine: none, or exactly one option.</summary>
    internal static Decision? Trivial(IReadOnlyList<DecisionOption> options, string engine)
    {
        if (options.Count == 0) return Decision.Failed("no options to choose from", 0, engine);
        if (options.Count == 1)
            return new Decision(true, options[0].Name, 1.0,
                new Dictionary<string, double> { [options[0].Name] = 1.0 },
                "only one option — nothing to decide", 0, engine, Called: false);
        var dup = options.GroupBy(o => o.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        return dup is null ? null : Decision.Failed($"option '{dup.Key}' is listed twice", 0, engine);
    }
}
