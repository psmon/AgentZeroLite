namespace AgentOne.Llm;

/// <summary>
/// The one seam between the agent loop and the outside world. The loop never
/// learns which provider it is talking to, which is what keeps `--provider echo`
/// an honest test of the loop itself rather than a separate code path.
/// </summary>
public interface IChatProvider
{
    string Name { get; }

    /// <summary>
    /// Returns the assistant's raw reply text for the given conversation.
    /// </summary>
    /// <param name="onDelta">
    /// When supplied, called with each fragment as it arrives. A provider that
    /// cannot stream simply never calls it and returns the whole reply — callers
    /// must treat the return value as the truth and the deltas as a preview.
    /// </param>
    Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct, Action<string>? onDelta = null);
}

/// <summary>A provider-side failure the CLI should report as a clean error, not a stack trace.</summary>
public class ChatProviderException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// The provider went quiet: no answer, or a stream that stopped sending, for
/// longer than the timeout. Unlike a refusal or a bad key this says nothing
/// about the request, so the same call may well succeed if it is sent again —
/// which is why callers offer a retry instead of treating it as final.
/// </summary>
public sealed class ChatProviderStalledException(string message, int receivedChars = 0, Exception? inner = null,
    bool dropped = false, bool degenerate = false, string? loop = null, bool overlong = false)
    : ChatProviderException(message, inner)
{
    /// <summary>
    /// The sentence a cut-off reasoning kept coming back to, when that is why it was cut off. It is usually the
    /// action the model had already decided on ("Let's rewrite main.js with window.game = …") and never took, so the
    /// retry hands it back as the next step.
    /// </summary>
    public string? Loop { get; } = loop;

    /// <summary>
    /// The reply itself — an answer or a tool call — ran past the size any step needs and was still going. Measured
    /// (2026-12-18, PDSA cycle 4, turn D): one tool call was 63,043 characters and 27 minutes in when the turn was
    /// cancelled; the reasoning had a bound, the reply had none.
    /// </summary>
    public bool Overlong { get; } = overlong;

    /// <summary>
    /// The model was still sending, but nothing a turn can use: reasoning with
    /// no end, or an answer stuck in a cycle. Cut off by the provider and, like
    /// a drop, retried on its own before anyone is asked.
    /// </summary>
    public bool Degenerate { get; } = degenerate;

    /// <summary>How much of the reply had arrived before it stopped; 0 when nothing came.</summary>
    public int ReceivedChars { get; } = receivedChars;

    /// <summary>
    /// The connection itself failed — reset, closed mid-stream, unreachable —
    /// rather than going quiet. Measured (2026-11-06, music-harness): a
    /// mid-stream drop surfaced as a raw IOException, which nothing caught: the
    /// turn vanished with no result and no memory, after it had written a file.
    /// A drop is retried on its own a couple of times before anyone is asked.
    /// </summary>
    public bool Dropped { get; } = dropped;
}
