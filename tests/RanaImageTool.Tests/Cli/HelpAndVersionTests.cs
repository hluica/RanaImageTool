using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class HelpAndVersionTests
{
    [Fact]
    public async Task RootHelpDescribesCommandsAndExitCodes()
    {
        CliResult result = await CliTestHost.RunAsync(["--help"]);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Contains("RanaImageTool 5.0.1", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("webp", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("convert", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("setppi", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("scan", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--help", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--version", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Exit codes", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Windows", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Linux", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("macOS", result.StdOut, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(result);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("h")]
    public async Task HelpAliasesReturnZero(string value)
    {
        string[] args = value == "h" ? [] : [value];
        CliResult result = await CliTestHost.RunAsync(args);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("RanaImageTool 5.0.1", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("webp")]
    [InlineData("convert")]
    [InlineData("setppi")]
    [InlineData("scan")]
    public async Task CommandHelpListsDefaultsRangesAndExcludesRemovedOptions(string command)
    {
        CliResult result = await CliTestHost.RunAsync([command, "--help"]);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Contains($"RanaImageTool {command}", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Usage:", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--path", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--include-hidden", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--verbose", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--quiet", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--help", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--jobs", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--dry-run", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--follow-symlinks", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--overwrite", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--allow-empty", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--keep-original", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--delete-originals", result.StdOut, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(result);

        if (command == "scan")
        {
            Assert.DoesNotContain("--on-conflict", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("--memory-budget", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("--val", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("--linear", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("extension only", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("Unreadable", result.StdOut, StringComparison.Ordinal);
        }
        else
        {
            if (command == "setppi")
            {
                Assert.DoesNotContain("--on-conflict", result.StdOut, StringComparison.Ordinal);
                Assert.DoesNotContain("fail (default)", result.StdOut, StringComparison.Ordinal);
                Assert.DoesNotContain("overwrite", result.StdOut, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("--on-conflict", result.StdOut, StringComparison.Ordinal);
                Assert.Contains("fail (default)", result.StdOut, StringComparison.Ordinal);
                Assert.Contains("rename", result.StdOut, StringComparison.Ordinal);
                Assert.Contains("overwrite", result.StdOut, StringComparison.Ordinal);
            }

            Assert.Contains("--memory-budget", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("64-16384", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("1024", result.StdOut, StringComparison.Ordinal);
        }

        if (command == "setppi")
        {
            Assert.Contains("--val", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("--linear", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("1 to 65535", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("144", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("display width", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("pHYs", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("JFIF", result.StdOut, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("--val", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("--linear", result.StdOut, StringComparison.Ordinal);
        }

        if (command is "webp" or "convert")
        {
            Assert.Contains("static", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("Orientation", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("72 PPI", result.StdOut, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public async Task VersionFormsReturnZeroAndStartWith500(string option)
    {
        CliResult result = await CliTestHost.RunAsync([option]);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Matches(@"^5\.0\.1(\+[0-9a-f]{40})?\r?\n?$", result.StdOut);
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task VersionIsNotAcceptedAsACommandOption()
    {
        CliResult result = await CliTestHost.RunAsync(["scan", "-v"]);
        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
    }
}
