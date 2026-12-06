namespace Agent.Common.Capture;

/// <summary>
/// Which way a scrolling capture walks.
/// <list type="bullet">
/// <item><see cref="Down"/> — start at the top and scroll down (documents, feeds: newest on top).</item>
/// <item><see cref="Up"/> — start at the bottom and scroll up (chat: newest at the bottom).</item>
/// </list>
/// </summary>
public enum CaptureDirection
{
    Down = 0,
    Up = 1,
}

/// <summary>
/// How a capture scrolls and what it keeps. Ported from the WPF host's <c>ScrollOptions</c>
/// (Scrap page, M0019); the defaults are the ones that page shipped with.
/// </summary>
public sealed record CaptureOptions(
    int DelayMs = 200,
    int MaxAttempts = 500,
    int DeltaMultiplier = 3,
    DateTime? FilterStartDate = null,
    DateTime? FilterEndDate = null,
    CaptureDirection Direction = CaptureDirection.Down)
{
    /// <summary>Scrolling upward (chat order).</summary>
    public bool IsReverse => Direction == CaptureDirection.Up;

    /// <summary>A date range is set, so the text is filtered by the dates it carries.</summary>
    public bool HasDateFilter => FilterStartDate.HasValue || FilterEndDate.HasValue;

    /// <summary>The page's three number boxes, clamped the way the WPF page clamped them.</summary>
    public CaptureOptions Clamped() => this with
    {
        DelayMs = Math.Clamp(DelayMs, 50, 2000),
        MaxAttempts = Math.Clamp(MaxAttempts, 10, 9999),
        DeltaMultiplier = Math.Clamp(DeltaMultiplier, 1, 20),
    };
}
