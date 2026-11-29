namespace Harness.Tools.Tests;

public class CliTests
{
    private static (int Code, Console3 Io) Run(params string[] args)
    {
        var io = new Console3();
        var code = Cli.Run(args, io.In, io.Out, io.Err);
        return (code, io);
    }

    [Fact]
    public void NoArguments_PrintsUsage_AndReturnsUsageCode()
    {
        var (code, io) = Run();

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("Usage:", io.Err.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Help_PrintsUsageToStdout_AndSucceeds(string flag)
    {
        var (code, io) = Run(flag);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Usage:", io.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("scaffold", io.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Help_ListsTheAtlassianCommands()
    {
        var (_, io) = Run("--help");

        Assert.Contains("atlassian check", io.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("atlassian-sync", io.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("xray-import", io.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("confluence-publish", io.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AtlassianWithoutCheck_IsAnUnknownCommand()
    {
        var (code, _) = Run("atlassian");

        Assert.Equal(ExitCodes.Usage, code);
    }

    [Fact]
    public void UnknownCommand_ReturnsUsageCode_AndNamesTheCommand()
    {
        var (code, io) = Run("frobnicate");

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("frobnicate", io.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Hook_IsRoutedToHookRunner_AndFailsOpen()
    {
        var io = Console3.WithInput("{}");

        var code = Cli.Run(["hook", "pre-shell"], io.In, io.Out, io.Err);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Equal(string.Empty, io.Out.ToString());
    }
}
