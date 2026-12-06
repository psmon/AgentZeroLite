using System.IO;
using System.Linq;
using Agent.Common.Data.Entities;
using Agent.Common.Services;

namespace ZeroCommon.Tests;

/// <summary>
/// The rules behind "is Claude/Codex/agent-one on this machine, and how would we put it
/// there". All of it is pinned without npm being required, because what the plan says is
/// a decision about the OS, not about what happens to be installed when the suite runs.
/// </summary>
[Trait("Category", "AgentCli")]
public sealed class AgentCliToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aztest-clitool-" + Guid.NewGuid().ToString("n"));

    public AgentCliToolsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ── matching a definition to a tool ──────────────────────────────────────

    [Theory]
    [InlineData("powershell.exe", "-NoExit -Command claude", "Claude")]
    [InlineData("powershell.exe", "-NoExit -Command codex", "Codex")]
    [InlineData("/bin/zsh", "-l -c \"codex; exec zsh -l\"", "Codex")]
    [InlineData("claude", null, "Claude")]
    [InlineData("powershell.exe", "-NoExit -Command agent-one chat", "AgentOne")]
    [InlineData("/bin/zsh", "-l -c \"agent-one chat; exec zsh -l\"", "AgentOne")]
    [InlineData("C:\\Users\\me\\AppData\\Roaming\\npm\\agent-one.cmd", "chat", "AgentOne")]
    [InlineData("powershell.exe", "-NoExit -Command netclaw chat", "Netclaw")]
    [InlineData("/bin/zsh", "-l -c \"netclaw chat; exec zsh -l\"", "Netclaw")]
    [InlineData("powershell.exe", "-NoExit -Command hermes", "Hermes")]
    [InlineData(@"C:\Users\me\AppData\Local\hermes\bin\hermes.exe", null, "Hermes")]
    public void A_definition_that_launches_an_agent_is_matched_to_it(string exe, string? args, string expected)
    {
        var tool = AgentCliTools.Match(new CliDefinition { ExePath = exe, Arguments = args });
        Assert.NotNull(tool);
        Assert.Equal(expected, tool!.Name);
    }

    [Theory]
    [InlineData("cmd.exe", null)]
    [InlineData("powershell.exe", null)]
    [InlineData("/bin/zsh", "-l")]
    // A folder named after the tool is not the tool — offering to install a package
    // because a path contained the letters would be worse than offering nothing.
    [InlineData("powershell.exe", "-NoExit -Command C:\\codex-notes\\open.ps1")]
    public void A_plain_shell_is_matched_to_nothing(string exe, string? args)
    {
        Assert.Null(AgentCliTools.Match(new CliDefinition { ExePath = exe, Arguments = args }));
    }

    [Fact]
    public void Every_built_in_tool_names_exactly_one_install_route_and_docs()
    {
        Assert.Equal(new[] { "Claude", "Codex", "AgentOne", "Netclaw", "Hermes" }, AgentCliTools.All.Select(t => t.Name));
        foreach (var tool in AgentCliTools.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Command));
            Assert.StartsWith("https://", tool.DocsUrl); // the fallback when the install fails
            if (tool.NpmPackage is not null)
            {
                Assert.StartsWith("@", tool.NpmPackage);   // the npm tools publish under a scope
                Assert.Null(tool.WindowsInstallScript);
                Assert.Null(tool.PosixInstallScript);
            }
            else
            {
                // Not on npm: the vendor's scripts, for both OS families the app runs on.
                Assert.False(string.IsNullOrWhiteSpace(tool.WindowsInstallScript));
                Assert.False(string.IsNullOrWhiteSpace(tool.PosixInstallScript));
            }
        }
    }

    [Fact]
    public void Netclaw_launches_as_chat_and_installs_with_the_vendor_script()
    {
        var netclaw = AgentCliTools.Netclaw;
        Assert.Equal("netclaw chat", netclaw.Launch);
        Assert.Null(netclaw.NpmPackage);
        Assert.Equal("install script", netclaw.InstallRoute);

        var win = AgentCliTools.PlanInstall(netclaw, isWindows: true);
        Assert.True(win.CanRun);   // Windows PowerShell 5 is on every Windows
        Assert.Equal("powershell.exe", win.Exe);
        Assert.Contains("-ExecutionPolicy Bypass", win.Arguments);
        Assert.Contains("iwr -useb https://releases.netclaw.dev/install.ps1 | iex", win.Arguments);
        // The screen shows the one-liner the vendor publishes, not the wrapper.
        Assert.Equal("iwr -useb https://releases.netclaw.dev/install.ps1 | iex", win.CommandLine);
        Assert.Equal("Netclaw installer", win.Installer);

        var posix = AgentCliTools.PlanInstall(netclaw, isWindows: false);
        Assert.Equal("/bin/bash", posix.Exe);
        Assert.Equal("curl -sSL https://releases.netclaw.dev/install.sh | bash", posix.CommandLine);
        Assert.Equal("Netclaw installer", posix.Installer);
    }

    [Fact]
    public void Hermes_launches_bare_and_installs_with_the_vendor_script()
    {
        var hermes = AgentCliTools.Hermes;
        Assert.Equal("hermes", hermes.Launch);   // the bare command is the interactive agent
        Assert.Equal("install script", hermes.InstallRoute);

        var win = AgentCliTools.PlanInstall(hermes, isWindows: true);
        Assert.Equal("powershell.exe", win.Exe);
        Assert.Equal("iex (irm https://hermes-agent.nousresearch.com/install.ps1)", win.CommandLine);
        Assert.Equal("Hermes installer", win.Installer);

        var posix = AgentCliTools.PlanInstall(hermes, isWindows: false);
        Assert.Equal("curl -fsSL https://hermes-agent.nousresearch.com/install.sh | bash", posix.CommandLine);
    }

    [Fact]
    public void Agent_one_launches_as_chat_and_the_others_bare()
    {
        // Bare `agent-one` prints help and exits; the agent a tab wants is `agent-one chat`.
        Assert.Equal("agent-one chat", AgentCliTools.AgentOne.Launch);
        Assert.Equal("@webnori/agent-one", AgentCliTools.AgentOne.NpmPackage);
        Assert.Equal("claude", AgentCliTools.Claude.Launch);
        Assert.Equal("codex", AgentCliTools.Codex.Launch);
    }

    // ── locating the executable ──────────────────────────────────────────────

    [Fact]
    public void Locate_finds_a_command_by_extension_on_the_given_path()
    {
        // npm writes a .cmd shim and other installers an .exe, so the probe must try both
        // rather than assuming the shape of the install that happened.
        File.WriteAllText(Path.Combine(_dir, "codex.cmd"), "");
        var found = AgentCliTools.Locate("codex", new[] { _dir }, new[] { ".exe", ".cmd" });
        Assert.Equal(Path.Combine(_dir, "codex.cmd"), found);
    }

    [Fact]
    public void Locate_returns_null_when_only_an_unlisted_extension_exists()
    {
        File.WriteAllText(Path.Combine(_dir, "codex.txt"), "");
        Assert.Null(AgentCliTools.Locate("codex", new[] { _dir }, new[] { ".exe", ".cmd" }));
    }

    [Fact]
    public void Locate_survives_a_path_entry_that_is_not_a_usable_directory()
    {
        // A real PATH contains quoted entries, missing folders and the occasional
        // illegal character; one bad entry must not hide a tool that is on the next one.
        File.WriteAllText(Path.Combine(_dir, "claude.exe"), "");
        var entries = new[] { "", "   ", "C:\\nope\\does-not-exist", "\"" + _dir + "\"" };
        Assert.NotNull(AgentCliTools.Locate("claude", entries, new[] { ".exe" }));
    }

    [Fact]
    public void Posix_extensions_are_the_empty_one_only()
    {
        Assert.Equal(new[] { "" }, AgentCliTools.DefaultExtensions(isWindows: false).ToArray());
    }

    [Fact]
    public void Windows_extensions_include_an_extensionless_candidate()
    {
        var exts = AgentCliTools.DefaultExtensions(isWindows: true).ToList();
        var lower = exts.Select(e => e.ToLowerInvariant()).ToList();
        Assert.Contains("", exts);            // an extensionless file on PATH still runs
        Assert.Contains(".exe", lower);
        Assert.Contains(".cmd", lower);       // npm's shim
        // PATHEXT does not list .ps1, but the built-in definitions run inside PowerShell,
        // which resolves one — so a .ps1-only install must not read as missing.
        Assert.Contains(".ps1", lower);
    }

    // ── the install plan ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("Claude", "@anthropic-ai/claude-code")]
    [InlineData("Codex", "@openai/codex")]
    [InlineData("AgentOne", "@webnori/agent-one")]
    public void Windows_installs_through_npm_run_by_cmd_but_shown_as_npm(string name, string package)
    {
        // npm.cmd is a batch file: a launch without a shell cannot start it by bare name,
        // so cmd runs it — and the screen shows the command a person would type.
        var tool = AgentCliTools.All.Single(t => t.Name == name);
        var plan = AgentCliTools.PlanInstall(tool, isWindows: true);
        Assert.Equal("cmd.exe", plan.Exe);
        Assert.Equal($"/d /s /c \"npm install -g {package}\"", plan.Arguments);
        Assert.Equal($"npm install -g {package}", plan.CommandLine);
        Assert.Equal("npm", plan.Installer);
    }

    [Fact]
    public void Other_platforms_install_through_npm_directly()
    {
        var plan = AgentCliTools.PlanInstall(AgentCliTools.Claude, isWindows: false);
        Assert.Equal("npm", plan.Exe);
        Assert.Equal("install -g @anthropic-ai/claude-code", plan.Arguments);
        Assert.Equal("npm install -g @anthropic-ai/claude-code", plan.CommandLine);
        Assert.Equal("npm", plan.Installer);
    }

    [Fact]
    public void A_plan_that_cannot_run_names_the_missing_installer_and_the_manual_route()
    {
        // Whichever installer this machine lacks, the unusable plan must say which one it
        // was — "install failed" with an exit code is not something a person can act on.
        var plans = new[]
        {
            AgentCliTools.PlanInstall(AgentCliTools.Claude, isWindows: true),
            AgentCliTools.PlanInstall(AgentCliTools.Claude, isWindows: false),
        };

        foreach (var plan in plans)
        {
            if (plan.CanRun) continue;
            Assert.Contains(plan.Installer, plan.Problem!);   // "npm", not the cmd.exe wrapper
            Assert.Contains(AgentCliTools.Claude.DocsUrl, plan.Problem!);
        }
    }

    [Fact]
    public async Task Running_an_unusable_plan_reports_the_problem_and_starts_nothing()
    {
        var plan = new AgentCliInstallPlan("npm", "install -g X", Problem: "npm is not available.");
        var lines = new List<string>();

        var exit = await AgentCliTools.RunInstallAsync(plan, lines.Add);

        Assert.Equal(-1, exit);
        Assert.Equal(new[] { "npm is not available." }, lines);
    }

    [Fact]
    public async Task Running_a_plan_whose_installer_does_not_exist_fails_instead_of_throwing()
    {
        var plan = new AgentCliInstallPlan("agentzero-no-such-installer", "install");
        var lines = new List<string>();

        var exit = await AgentCliTools.RunInstallAsync(plan, lines.Add);

        Assert.Equal(-1, exit);
        Assert.Contains(lines, l => l.Contains("agentzero-no-such-installer"));
    }

    /// <summary>The sandboxed edition tells the person to install from Terminal: a tool installed from inside the sandbox is quarantined and cannot run.</summary>
    [Fact]
    public void OutsideAppInstructions_NameTheCommandAndTerminal()
    {
        var plan = AgentCliTools.PlanInstall(AgentCliTools.AgentOne, isWindows: false);
        var text = AgentCliTools.OutsideAppInstructions(AgentCliTools.AgentOne, plan);

        Assert.Contains("npm install -g @webnori/agent-one", text);
        Assert.Contains("Terminal", text);
        Assert.Contains("operation not permitted", text);
    }
}
