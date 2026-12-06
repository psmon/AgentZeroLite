using System.Text.RegularExpressions;

namespace Agent.Common.Capture;

/// <summary>
/// Dates in captured chat text, and the range filter built on them. Ported unchanged in
/// behaviour from the WPF host's <c>DateMatchHelper</c>: the patterns are the ones Teams and
/// KakaoTalk print in Korean ("2026년 2월 21일", "02-03 오후", "어제 오후", "2월 21일") plus ISO.
/// <paramref name="today"/> parameters exist for tests; callers leave them out.
/// </summary>
public static partial class CaptureDateFilter
{
    [GeneratedRegex(@"^\s*(\d{4})년\s*(\d{1,2})월\s*(\d{1,2})일")] private static partial Regex KoreanFullDate();
    [GeneratedRegex(@"^\s*(\d{4})-(\d{1,2})-(\d{1,2})")] private static partial Regex IsoDate();
    [GeneratedRegex(@"^\s*(\d{1,2})-(\d{1,2})\s+오[전후]")] private static partial Regex MonthDayTime();
    [GeneratedRegex(@"^\s*(어제|오늘)\s+오[전후]")] private static partial Regex RelativeDate();
    [GeneratedRegex(@"^\s*(\d{1,2})월\s*(\d{1,2})일")] private static partial Regex KoreanShortDate();

    /// <summary>The date a line starts with, or null when it starts with none of the known patterns.</summary>
    public static DateTime? ExtractDate(string line, DateTime? today = null)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var now = (today ?? DateTime.Today).Date;

        var m = KoreanFullDate().Match(line);
        if (m.Success && TryBuild(Int(m, 1), Int(m, 2), Int(m, 3), out var d)) return d;

        m = IsoDate().Match(line);
        if (m.Success && TryBuild(Int(m, 1), Int(m, 2), Int(m, 3), out d)) return d;

        m = MonthDayTime().Match(line);
        if (m.Success && TryBuild(now.Year, Int(m, 1), Int(m, 2), out d)) return d;

        m = RelativeDate().Match(line);
        if (m.Success) return m.Groups[1].Value == "오늘" ? now : now.AddDays(-1);

        m = KoreanShortDate().Match(line);
        if (m.Success && TryBuild(now.Year, Int(m, 1), Int(m, 2), out d)) return d;

        return null;
    }

    private static int Int(Match m, int group) => int.Parse(m.Groups[group].Value);

    private static bool TryBuild(int y, int mo, int d, out DateTime result)
    {
        result = default;
        if (mo is < 1 or > 12 || d is < 1 or > 31) return false;
        try { result = new DateTime(y, mo, d); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    public static bool IsInRange(DateTime date, DateTime? start, DateTime? end)
        => (!start.HasValue || date.Date >= start.Value.Date) && (!end.HasValue || date.Date <= end.Value.Date);

    /// <summary>
    /// True when freshly collected lines show the scroll has gone past the start date: at least
    /// three short date-only lines (&lt; 60 chars) older than it. Short only, so an old date
    /// quoted inside a message does not stop the scroll; three, because Teams prints one
    /// message's date twice (Korean + MM-DD).
    /// </summary>
    public static bool ShouldStopScrolling(IEnumerable<string> newLines, DateTime startDate, DateTime? today = null)
    {
        var before = 0;
        foreach (var line in newLines)
        {
            if (line.Length > 60) continue;
            if (ExtractDate(line, today) is { } date && date.Date < startDate.Date) before++;
        }
        return before >= 3;
    }

    /// <summary>
    /// Keep only the lines that belong to a date inside the range. A date line sets the date
    /// for the lines after it; lines before the first date have none and are dropped. The line
    /// just above an included date line (the sender, in Teams) is kept with it. No date at all
    /// → empty: a filter that cannot place anything keeps nothing rather than everything.
    /// </summary>
    public static string FilterByDateRange(string text, DateTime? start, DateTime? end, DateTime? today = null)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++) lines[i] = lines[i].TrimEnd('\r');

        var dateOf = new DateTime?[lines.Length];
        var isDateLine = new bool[lines.Length];
        DateTime? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var d = ExtractDate(lines[i], today);
            if (d.HasValue) { current = d; isDateLine[i] = true; }
            dateOf[i] = current;
        }
        if (current is null) return string.Empty;

        var include = new bool[lines.Length];
        for (var i = 0; i < lines.Length; i++)
            include[i] = dateOf[i] is { } ld && IsInRange(ld, start, end);

        for (var i = 1; i < lines.Length; i++)
            if (include[i] && isDateLine[i] && !include[i - 1] && !string.IsNullOrWhiteSpace(lines[i - 1]) && !isDateLine[i - 1])
                include[i - 1] = true;

        var kept = new List<string>();
        for (var i = 0; i < lines.Length; i++)
            if (include[i]) kept.Add(lines[i]);
        while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1])) kept.RemoveAt(kept.Count - 1);
        return string.Join(Environment.NewLine, kept);
    }
}
