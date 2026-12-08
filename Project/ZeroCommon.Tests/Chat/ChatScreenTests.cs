using Agent.Common.Chat;
using Xunit;

namespace ZeroCommon.Tests.Chat;

/// <summary>A screen goes out rendered, fenced, within Discord's limit; the lobby lists and picks.</summary>
public class ChatScreenTests
{
    private static readonly ChatTab Tab = new("u1", "infra", "claude", "Claude", true, "blocked");

    [Fact]
    public void A_snapshot_is_the_tidied_bottom_of_the_screen_in_a_code_block()
    {
        var screen = string.Join('\n', Enumerable.Range(1, 60).Select(i => $"line {i}")) + "\n\x1b[32mprompt>\x1b[0m\n\n";
        var msg = ChatScreen.Snapshot(Tab, screen, lines: 10, lead: "⚠ Waiting for you");
        Assert.StartsWith("⚠ Waiting for you · ⚠ **infra/claude**", msg.Text);
        Assert.Contains("```\nline 52", msg.Text);
        Assert.EndsWith("prompt>\n```", msg.Text);
        Assert.DoesNotContain("line 51\n", msg.Text);
        Assert.True(msg.Text.IndexOf('\u001b') < 0, "ESC left: " + msg.Text.Replace("\u001b", "<ESC>"));
        Assert.Null(msg.File);
        Assert.Equal(ChatScreen.Ids.Screen("u1"), msg.Buttons.Single().Id);
    }

    [Fact]
    public void A_screen_too_long_for_a_message_keeps_its_bottom_and_travels_as_a_file()
    {
        var screen = string.Join('\n', Enumerable.Range(1, 80).Select(i => $"{i:D3} " + new string('x', 70)));
        var msg = ChatScreen.Snapshot(Tab, screen, lines: 80);
        Assert.True(msg.Text.Length <= ChatScreen.MessageLimit, $"{msg.Text.Length} chars");
        Assert.Contains("080 ", msg.Text);
        Assert.DoesNotContain("001 ", msg.Text);
        Assert.NotNull(msg.File);
        Assert.Contains("001 ", msg.File!.Text);
    }

    [Fact]
    public void A_fence_on_the_screen_cannot_close_the_block()
    {
        var msg = ChatScreen.Snapshot(Tab, "before\n```\nafter", lines: 10);
        Assert.Equal(2, msg.Text.Split("```").Length - 1);
    }

    [Fact]
    public void A_tab_that_has_not_started_says_so()
    {
        var msg = ChatScreen.Snapshot(Tab with { Started = false, State = "not-started" }, null, 40);
        Assert.Contains("Not started yet", msg.Text);
    }

    [Fact]
    public void Markdown_in_a_title_is_escaped()
        => Assert.Contains(@"my\_tab", ChatScreen.Snapshot(Tab with { Title = "my_tab" }, "x", 10).Text);

    [Fact]
    public void The_lobby_splits_more_than_25_terminals_over_several_lists()
    {
        var tabs = Enumerable.Range(1, 30).Select(i => new ChatTab($"u{i}", "ws", $"t{i}", "CMD", true, "idle")).ToList();
        var card = ChatScreen.Lobby([new ChatWorkspace("ws", "C:\\ws", tabs)], _ => false);
        Assert.Equal(2, card.Selects.Count);
        Assert.Equal(25, card.Selects[0].Options.Count);
        Assert.Equal(5, card.Selects[1].Options.Count);
        Assert.NotEqual(card.Selects[0].Id, card.Selects[1].Id);
        Assert.True(card.Text.Length <= ChatScreen.MessageLimit);
    }

    [Fact]
    public void The_lobby_marks_terminals_that_have_a_thread()
    {
        var card = ChatScreen.Lobby([new ChatWorkspace("ws", "C:\\ws", [Tab])], uid => uid == "u1");
        Assert.Contains("🧵", card.Text);
    }
}
