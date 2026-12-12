using AgentZeroAvalonia;
using Xunit;

namespace AgentZeroAvalonia.Tests;

/// <summary>A Debug build's second instance: <c>--instance &lt;name&gt;</c> is taken out of the arguments and cleaned.</summary>
public class BuildFlavorTests
{
    [Fact]
    public void The_instance_is_taken_out_wherever_it_stands()
    {
        var (name, rest) = BuildFlavor.TakeInstance(["-cli", "--instance", "B", "cluster", "status"], null);
        Assert.Equal("b", name);
        Assert.Equal(["-cli", "cluster", "status"], rest);

        (name, rest) = BuildFlavor.TakeInstance(["--desktop", "t", "--instance=client-1"], null);
        Assert.Equal("client-1", name);
        Assert.Equal(["--desktop", "t"], rest);
    }

    [Fact]
    public void The_environment_names_it_when_the_arguments_do_not_and_the_name_is_cleaned()
    {
        Assert.Equal("srv", BuildFlavor.TakeInstance([], "srv").Instance);
        Assert.Equal("arg", BuildFlavor.TakeInstance(["--instance", "arg"], "env").Instance);
        Assert.Equal("ab", BuildFlavor.TakeInstance(["--instance", "a/\\b:"], null).Instance);
        Assert.Null(BuildFlavor.TakeInstance(["--instance", "  "], null).Instance);
        Assert.Null(BuildFlavor.TakeInstance(["cluster"], null).Instance);
        Assert.Equal(16, BuildFlavor.TakeInstance(["--instance", new string('x', 40)], null).Instance!.Length);
    }
}
