using Avalonia;

namespace AgentDeskTest.Tests;

/// <summary>The panel's protocol and rules, without a window (the window itself is checked by a person).</summary>
public class DeskTests
{
    private static readonly DateTime T0 = new(2026, 12, 6, 4, 0, 0, DateTimeKind.Utc);

    private static DeskState Run(params string[] lines)
    {
        DeskState? s = null;
        var t = T0;
        foreach (var line in lines)
        {
            t = t.AddSeconds(10);
            s = DeskCommand.Parse(Split(line)).Apply(s, t, frontWindow: 4242);
        }
        return s!;
    }

    private static string[] Split(string line)
    {
        // "verb rest…" with one optional quoted message, enough for these tests
        var parts = new List<string>();
        var quoted = line.Split('"');
        for (var i = 0; i < quoted.Length; i++)
            if (i % 2 == 1) parts.Add(quoted[i]);
            else parts.AddRange(quoted[i].Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return parts.ToArray();
    }

    [Theory]
    [InlineData("hands-off", "hands-off")]
    [InlineData("busy", "hands-off")]
    [InlineData("release", "free")]
    [InlineData("stop", "hide")]
    [InlineData("--help", "help")]
    public void Parse_knows_the_verbs_and_their_aliases(string arg, string verb) => Assert.Equal(verb, DeskCommand.Parse([arg]).Verb);

    [Fact]
    public void Parse_an_unknown_verb_is_help_naming_it()
    {
        var c = DeskCommand.Parse(["jump"]);
        Assert.Equal(("help", "jump"), (c.Verb, c.Message));
    }

    [Fact]
    public void Parse_takes_step_and_title_out_of_the_message()
    {
        var c = DeskCommand.Parse(["say", "dragging", "T1", "--step", "1/2", "--title", "tabs"]);
        Assert.Equal(("say", "dragging T1", "1/2", "tabs"), (c.Verb, c.Message, c.Step, c.Title));
    }

    [Fact]
    public void A_test_runs_through_its_phases_keeping_its_clock_window_and_step()
    {
        var s = Run("show --title tabs", "hands-off --step 1/2", "free", "say \"checking\"");
        Assert.Equal(DeskPhase.Info, s.Phase);
        Assert.Equal("tabs", s.Title);
        Assert.Equal("1/2", s.Step);            // a step stays until another is named
        Assert.Equal(T0.AddSeconds(10), s.StartedUtc);
        Assert.Equal(4242, s.ReturnWindow);     // the window in front at "show"
        Assert.Equal(4, s.Seq);
    }

    [Fact]
    public void Default_messages_say_what_the_person_may_do()
    {
        Assert.Equal("마우스와 키보드를 움직이지 마세요", Run("hands-off").Message);
        Assert.Contains("돌려드렸습니다", Run("free").Message);
    }

    [Fact]
    public void Results_collect_into_the_summary_and_a_late_one_still_counts()
    {
        var s = Run("show", "result pass \"drag 1: [T4,T3,T1]\"", "result fail \"drag 2\"", "fail", "result pass \"late\"");
        Assert.Equal(DeskPhase.Failed, s.Phase);
        Assert.Equal(new[] { true, false, true }, s.Results.Select(r => r.Pass));
        Assert.Equal("drag 1: [T4,T3,T1]", s.Results[0].Text);
        Assert.StartsWith("1건 실패 · 2/3 통과", DeskView.Summary(s));
    }

    [Fact]
    public void A_running_verb_after_a_finished_test_starts_a_new_one()
    {
        var s = Run("show", "result pass \"a\"", "done", "hands-off");
        Assert.Empty(s.Results);
        Assert.Equal(T0.AddSeconds(40), s.StartedUtc);
    }

    [Fact]
    public void Summary_of_an_all_pass_run()
    {
        var s = Run("show", "result ok \"a\"", "result 통과 \"b\"", "done");
        Assert.Equal("2/2 통과 · 소요 00:30", DeskView.Summary(s));
    }

    [Fact]
    public void A_finished_summary_closes_after_five_seconds_hide_at_once()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), DeskView.CloseAfter(DeskPhase.Done));
        Assert.Equal(TimeSpan.FromSeconds(5), DeskView.CloseAfter(DeskPhase.Failed));
        Assert.Equal(TimeSpan.Zero, DeskView.CloseAfter(DeskPhase.Closed));
        Assert.Null(DeskView.CloseAfter(DeskPhase.HandsOff));
    }

    [Fact]
    public void Stale_warns_only_when_hands_off_went_quiet()
    {
        var s = Run("hands-off");
        Assert.Null(DeskView.Stale(s, s.UpdatedUtc.AddSeconds(30)));
        Assert.NotNull(DeskView.Stale(s, s.UpdatedUtc.AddMinutes(3)));
        Assert.Null(DeskView.Stale(Run("free"), T0.AddHours(1)));
    }

    [Fact]
    public void Corner_is_lower_right_of_the_work_area()
    {
        var work = new PixelRect(0, 0, 2560, 1400);   // taskbar below 1400
        Assert.Equal(new PixelPoint(2560 - 700 - 32, 1400 - 200 - 32), DeskView.Corner(work, new PixelSize(700, 200), 32));
    }

    [Fact]
    public void State_round_trips_through_its_file()
    {
        var home = Path.Combine(Path.GetTempPath(), "agent-desk-test-tests-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("AGENT_DESK_TEST_HOME", home);
        try
        {
            Assert.True(DeskState.TryLoad(out var none));
            Assert.Null(none);                                  // no file: no test (not "unreadable")
            var s = Run("show --title t", "result pass \"x\"", "done");
            s.Save();
            Assert.Equal(s.ToJson(), DeskState.Load()!.ToJson());
            Assert.Contains("\"Phase\": \"done\"", File.ReadAllText(DeskState.FilePath));

            File.WriteAllText(DeskState.FilePath, "{ half a write");
            Assert.False(DeskState.TryLoad(out _));             // unreadable: wait, do not close
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_DESK_TEST_HOME", null);
            Directory.Delete(home, true);
        }
    }
}
