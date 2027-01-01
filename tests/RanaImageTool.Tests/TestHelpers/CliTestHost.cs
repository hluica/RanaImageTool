using Microsoft.Extensions.DependencyInjection;

using RanaImageTool;
using RanaImageTool.Services;

using Xunit;

namespace RanaImageTool.Tests.TestHelpers;

public sealed record CliResult(int ExitCode, string StdOut, string StdErr);

public static class CliTestHost
{
    public static async Task<CliResult> RunAsync(
        string[] args,
        CancellationToken cancellationToken = default,
        Action<IServiceCollection>? configureServices = null,
        bool terminal = false,
        IProgressUi? progressUi = null)
    {
        var console = new TestConsole(terminal);
        int exitCode = await RanaImageApplication.RunAsync(args, console, cancellationToken, configureServices, progressUi);
        return new CliResult(exitCode, console.StdOut, console.StdErr);
    }

    public static void AssertNoAnsi(CliResult result)
    {
        Assert.DoesNotContain("\u001b", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", result.StdErr, StringComparison.Ordinal);
    }
}
