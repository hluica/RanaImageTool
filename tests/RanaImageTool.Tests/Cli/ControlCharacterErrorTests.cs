using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class ControlCharacterErrorTests
{
    [Fact]
    public async Task UnknownCommandWithControlCharactersIsEscapedInStderr()
    {
        CliResult result = await CliTestHost.RunAsync(["bad\u0001cmd"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Contains("Unknown command", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("U+0001", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0001", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0001", result.StdOut, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task UnknownOptionWithControlCharactersIsEscapedInStderr()
    {
        CliResult result = await CliTestHost.RunAsync(["scan", "--bad\u0002opt"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Contains("Unknown option", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("U+0002", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0002", result.StdErr, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task RootPathErrorWithControlCharactersIsEscapedInStderr()
    {
        using var temp = new TempDirectory();
        string root = temp.PathOf("missing\u0003root");

        CliResult result = await CliTestHost.RunAsync(["scan", "-p", root]);

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("Format", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("U+0003", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("root path", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\u0003", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0003", result.StdOut, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task RootPathWithNulReturns1AndPrintsFailureDetail()
    {
        using var temp = new TempDirectory();
        string invalid = temp.Root + "\0trailing";

        CliResult scan = await CliTestHost.RunAsync(["scan", "-p", invalid]);
        Assert.Equal(1, scan.ExitCode);
        Assert.Contains("[ERROR]", scan.StdErr, StringComparison.Ordinal);
        Assert.Contains("Invalid root path", scan.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", scan.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Format", scan.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Total", scan.StdOut, StringComparison.Ordinal);

        CliResult convert = await CliTestHost.RunAsync(["convert", "-p", invalid]);
        Assert.Equal(1, convert.ExitCode);
        Assert.Contains("[ERROR]", convert.StdErr, StringComparison.Ordinal);
        Assert.Contains("Invalid root path", convert.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", convert.StdErr, StringComparison.Ordinal);
        Assert.Equal(string.Empty, convert.StdOut);
    }
}
