using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Scan;

[Trait("Category", "Scan")]
public sealed class ScanStageInfoTests
{
    [Fact]
    public async Task ScanCompletionInfoReportsCountsAndQuietSuppressesIt()
    {
        using var temp = new TempDirectory();
        temp.CreateTextFile("one.jpg", "fake");
        temp.CreateTextFile("two.JPEG", "fake");
        temp.CreateTextFile("sub/three.png", "fake");

        CliResult normal = await CliTestHost.RunAsync(["scan", "-p", temp.Root]);
        Assert.Equal(0, normal.ExitCode);
        Assert.Contains("[INFO] Scan complete: 3 matching file(s), 0 unreadable file(s), 0 unreadable directory(ies).", normal.StdOut, StringComparison.Ordinal);
        Assert.Contains("Format", normal.StdOut, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(normal);

        CliResult quiet = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--quiet"]);
        Assert.Equal(0, quiet.ExitCode);
        Assert.DoesNotContain("[INFO] Scan complete:", quiet.StdOut, StringComparison.Ordinal);
        Assert.Contains("Format", quiet.StdOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, quiet.StdErr);
    }
}
