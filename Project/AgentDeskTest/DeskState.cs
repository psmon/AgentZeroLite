using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentDeskTest;

/// <summary>What the panel says. One file is the whole protocol between the test script and the panel.</summary>
public enum DeskPhase
{
    /// <summary>Running, nothing asked of the person (blue).</summary>
    Info,
    /// <summary>The test is driving the mouse / keyboard: the person must not touch them (red).</summary>
    HandsOff,
    /// <summary>The test let go: the person may use the mouse and keyboard again (green).</summary>
    Free,
    /// <summary>Finished well: the panel shows the summary and stays until the person closes it (green).</summary>
    Done,
    /// <summary>Finished badly: the summary, until closed (red).</summary>
    Failed,
    /// <summary>Close the panel now.</summary>
    Closed,
}

/// <summary>One reported check.</summary>
public sealed record DeskResult(bool Pass, string Text, DateTime AtUtc);

/// <summary>
/// The panel's state, written by the commands (<c>agent-desk-test hands-off "…"</c>) and polled by the
/// panel. A file rather than a pipe or a port: it works the same on every OS, needs no listener, and a
/// test script in any language can write it. Written to a temp file and moved over, so the panel never
/// reads half of it.
/// </summary>
public sealed record DeskState
{
    public string Title { get; init; } = "E2E test";
    public DeskPhase Phase { get; init; } = DeskPhase.Info;
    public string Message { get; init; } = "";
    public string Step { get; init; } = "";
    public DateTime StartedUtc { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; init; } = DateTime.UtcNow;
    /// <summary>Bumped by every write, so the panel redraws even when the text did not change.</summary>
    public long Seq { get; init; }
    /// <summary>
    /// The window that was in front when the test began (<c>show</c>) — on Windows its HWND — so
    /// <c>done</c> / <c>fail</c> can hand the focus back: the person reads the result where they were.
    /// </summary>
    public long ReturnWindow { get; init; }

    /// <summary>Checks the test reported (<c>result pass|fail "…"</c>), in order — the summary at the end.</summary>
    public IReadOnlyList<DeskResult> Results { get; init; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static DeskState? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<DeskState>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>The state folder: one per user, in the OS temp folder (<c>AGENT_DESK_TEST_HOME</c> overrides).</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("AGENT_DESK_TEST_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Path.GetTempPath(), "agent-desk-test");

    public static string FilePath => Path.Combine(Folder, "state.json");

    /// <summary>
    /// Written by a newly started panel once it no longer moves the focus (macOS: it handed back the
    /// activation the UI toolkit took at launch). "show" waits for it, so a script that brings the app
    /// under test forward right after "show" cannot lose it to the panel's hand-back — it did, measured,
    /// and the script's next clicks only re-activated the window.
    /// </summary>
    public static string SettledPath => Path.Combine(Folder, "panel.settled");

    public static void MarkPanelSettled()
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(SettledPath, Environment.ProcessId.ToString()); } catch { }
    }

    /// <summary>The current state, or null when there is none (no file).</summary>
    public static DeskState? Load() => TryLoad(out var s) ? s : null;

    /// <summary>
    /// False only when the file exists but could not be read this instant (it is being replaced) — the
    /// panel must then wait for the next poll, not take it for "no test" and close (it did, measured).
    /// The read lets the file be deleted / replaced under it (<see cref="FileShare.Delete"/>): the
    /// writer's move-over fails with access denied otherwise, and that write was lost.
    /// </summary>
    public static bool TryLoad(out DeskState? state)
    {
        state = null;
        try
        {
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            state = FromJson(reader.ReadToEnd());
            return state is not null;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Writes the state (temp file + move over). Throws only when the file stayed locked for ~2 s.</summary>
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp, ToJson());
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, FilePath, overwrite: true); return; }
            // A reader without FILE_SHARE_DELETE (an editor, a script's Get-Content) makes the replace
            // fail with access denied, not a sharing IOException.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 100) { Thread.Sleep(20); }
        }
    }
}
