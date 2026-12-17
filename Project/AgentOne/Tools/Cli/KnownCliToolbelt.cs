using System.Text;
using AgentOne.Agent;

namespace AgentOne.Tools.Cli;

/// <summary>
/// <c>cli_guide</c>: the built-in usage card of a well-known command-line tool
/// (<see cref="KnownCli"/>) and whether it is installed here. It reads no file
/// and runs nothing, so a route never rules it out.
/// </summary>
/// <param name="root">The workspace root <c>find_tool</c> searches from; null searches PATH and the user's folders only.</param>
public sealed class KnownCliToolbelt(IReadOnlyList<KnownCliStatus>? status = null, string? root = null, string? debuggingUrl = null) : IToolbelt
{
    /// <summary>Replaceable by a test, which must not depend on what this machine has installed.</summary>
    internal ToolSearch? Search { get; init; }

    private IReadOnlyList<KnownCliStatus> Status => status ?? KnownCli.Status;

    public string Scope => "built-in usage of known command-line tools";

    /// <summary>Replaceable by a test: the survey of a machine the test describes.</summary>
    internal SurveyProbes? Probes { get; init; }

    public Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken ct)
    {
        if (string.Equals(call.Tool, "survey_tools", StringComparison.OrdinalIgnoreCase))
        {
            // It runs a few `--version` probes and one local HTTP request: off the caller's thread.
            var keywords = call.Arg("keywords");
            return Task.Run(() => ToolResult.Success(ToolSurvey.Render(
                ToolSurvey.Gather(Probes ?? ToolSurvey.DefaultProbes(root, debuggingUrl)), keywords)), ct);
        }

        if (string.Equals(call.Tool, "find_tool", StringComparison.OrdinalIgnoreCase))
        {
            var wanted = call.Arg("name").Trim();
            if (wanted.Length == 0)
                return Task.FromResult(ToolResult.Failure("find_tool needs a name: a command, a Python module or a node package"));
            var search = Search ?? (root is null
                ? new ToolSearch([], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("PATH") ?? "")
                : ToolSearch.For(root));
            return Task.FromResult(ToolResult.Success(ToolLocator.Card(wanted, ToolLocator.Find(wanted, search))));
        }

        if (!string.Equals(call.Tool, "cli_guide", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(ToolResult.Failure($"unknown tool '{call.Tool}'"));

        var name = call.Arg("name").Trim();
        if (name.Length == 0) return Task.FromResult(ToolResult.Success(List()));

        var tool = KnownCli.Find(name);
        if (tool is null)
            return Task.FromResult(ToolResult.Failure(
                $"no built-in guide for '{name}'. Known: {string.Join(", ", KnownCli.All.Select(t => t.Name))}. " +
                $"For another tool, run `{name} --help` with run_command before guessing its flags."));

        var found = Status.FirstOrDefault(s => s.Tool == tool);
        var sb = new StringBuilder();
        sb.AppendLine(found is not { Installed: true }
            ? $"{tool.Name}: NOT installed on this machine. Do not install it yourself; tell the user it can be installed with: {tool.InstallHint}"
            : found.Run is { } run
                ? $"{tool.Name}: installed as a Python module ({found.Path}). Run it with run_command as `{run}` wherever the card says `{tool.Name}`."
                : $"{tool.Name}: installed ({found.Path}). Run it with run_command.");
        sb.AppendLine();
        sb.Append(tool.Card.Trim());
        return Task.FromResult(ToolResult.Success(sb.ToString()));
    }

    private string List()
    {
        var sb = new StringBuilder("Known command-line tools (cli_guide {\"name\":\"…\"} for usage):\n");
        foreach (var s in Status)
            sb.Append(s.Installed ? "  ✓ " : "  ✗ ").Append(s.Tool.Name).Append(" — ").Append(s.Tool.Summary)
              .AppendLine(!s.Installed ? " (not installed)" : s.Run is { } run ? $" (run as `{run}`)" : "");
        return sb.ToString().TrimEnd();
    }
}
