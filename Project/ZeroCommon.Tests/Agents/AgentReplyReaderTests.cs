using Agent.Common.Agents;
using Xunit;

namespace ZeroCommon.Tests.Agents;

/// <summary>The agent's answer is read from its own log — Claude's transcript, Codex's rollout — not from the screen.</summary>
public class AgentReplyReaderTests
{
    private static string Claude(string uuid, string msgId, string content, string? stop, string at = "2026-12-09T01:00:00Z")
        => "{\"type\":\"assistant\",\"timestamp\":\"" + at + "\",\"uuid\":\"" + uuid + "\",\"message\":{\"id\":\"" + msgId
           + "\",\"role\":\"assistant\",\"content\":[" + content + "],\"stop_reason\":" + (stop is null ? "null" : "\"" + stop + "\"") + "}}";

    [Fact]
    public void Claude_answer_is_the_text_of_the_newest_end_turn_message()
    {
        var lines = new List<string>
        {
            """{"type":"user","timestamp":"2026-12-09T00:59:00Z","message":{"role":"user","content":"fix it"}}""",
            Claude("a1", "msg_old", """{"type":"text","text":"Looking."}""", "tool_use"),
            Claude("a2", "msg_new", """{"type":"thinking","thinking":"hmm"}""", null),
            Claude("a3", "msg_new", """{"type":"text","text":"Fixed **two** files."}""", null),
            Claude("a4", "msg_new", """{"type":"text","text":"Tests pass."}""", "end_turn", "2026-12-09T01:02:03Z"),
        };
        var reply = AgentReplyReader.LastClaude(lines)!;
        Assert.Equal("Fixed **two** files.\n\nTests pass.", reply.Text);
        Assert.Equal("claude:msg_new", reply.Key);
        Assert.Equal(new DateTime(2026, 12, 9, 1, 2, 3, DateTimeKind.Utc), reply.AtUtc);
    }

    [Fact]
    public void Claude_with_no_finished_turn_yet_has_no_answer()
    {
        // The turn is still running (tool_use) — or its final message has not reached the transcript yet.
        var lines = new List<string> { Claude("a1", "msg_1", """{"type":"text","text":"Working on it"}""", "tool_use") };
        Assert.Null(AgentReplyReader.LastClaude(lines));
    }

    [Fact]
    public void A_half_written_last_line_is_skipped()
    {
        var lines = new List<string>
        {
            Claude("a1", "msg_1", """{"type":"text","text":"Done."}""", "end_turn"),
            """{"type":"assistant","message":{"id":"msg_2","stop_reason":"end_tu""",
        };
        Assert.Equal("Done.", AgentReplyReader.LastClaude(lines)!.Text);
    }

    [Fact]
    public void Codex_answer_is_the_newest_task_complete_message()
    {
        var lines = new List<string>
        {
            """{"timestamp":"2026-12-09T01:00:00Z","type":"event_msg","payload":{"type":"task_complete","last_agent_message":"first"}}""",
            """{"timestamp":"2026-12-09T01:05:00Z","type":"event_msg","payload":{"type":"task_started"}}""",
            """{"timestamp":"2026-12-09T01:06:00Z","type":"event_msg","payload":{"type":"task_complete","last_agent_message":"Renamed 3 files."}}""",
        };
        var reply = AgentReplyReader.LastCodex(lines)!;
        Assert.Equal("Renamed 3 files.", reply.Text);
        Assert.Equal(new DateTime(2026, 12, 9, 1, 6, 0, DateTimeKind.Utc), reply.AtUtc);
    }

    [Fact]
    public void Other_agents_have_no_reader()
        => Assert.Null(AgentReplyReader.Last(new AgentSessionRef("hermes", "x", "y", "z")));

    [Fact]
    public void The_tail_of_a_file_drops_its_cut_first_line()
    {
        var path = Path.Combine(Path.GetTempPath(), "az-tail-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            File.WriteAllText(path, new string('x', AgentReplyReader.TailBytes) + "\n" + Claude("a", "m", """{"type":"text","text":"end"}""", "end_turn") + "\n");
            var lines = AgentReplyReader.ReadTail(path);
            Assert.Equal("end", AgentReplyReader.LastClaude(lines)!.Text);
            Assert.DoesNotContain(lines, l => l.StartsWith("xxxx"));
        }
        finally { File.Delete(path); }
    }
}
