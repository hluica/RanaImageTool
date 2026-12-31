using RanaImageTool.Tests.Imaging;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class BatchSkipWarningTests
{
    [Fact]
    public async Task ConvertWarnsAboutSkippedHiddenAndLinkEntriesAndQuietSuppressesWarning()
    {
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(8, 8);
        using var normalFixture = new BatchSkipFixture(jpeg);
        using var quietFixture = new BatchSkipFixture(jpeg);

        CliResult normal = await CliTestHost.RunAsync(["convert", "-p", normalFixture.Temp.Root]);
        Assert.Equal(0, normal.ExitCode);
        Assert.Contains("[WARNING] Skipped 1 hidden file(s)", normal.StdErr, StringComparison.Ordinal);
        Assert.Contains("1 symbolic link(s)/junction(s)", normal.StdErr, StringComparison.Ordinal);
        Assert.Contains("[SUCCESS] Committed 1 file(s)", normal.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(normalFixture.Temp.PathOf("visible.png")));
        Assert.False(File.Exists(normalFixture.Temp.PathOf("visible.jpg")));
        CliTestHost.AssertNoAnsi(normal);

        CliResult quiet = await CliTestHost.RunAsync(["convert", "-p", quietFixture.Temp.Root, "--quiet"]);
        Assert.Equal(0, quiet.ExitCode);
        Assert.DoesNotContain("[WARNING]", quiet.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[INFO]", quiet.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", quiet.StdOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, quiet.StdErr);
        Assert.True(File.Exists(quietFixture.Temp.PathOf("visible.png")));
        Assert.False(File.Exists(quietFixture.Temp.PathOf("visible.jpg")));
        CliTestHost.AssertNoAnsi(quiet);
    }

    private sealed class BatchSkipFixture : IDisposable
    {
        private readonly string _external;

        public BatchSkipFixture(byte[] jpeg)
        {
            Temp = new TempDirectory();
            _external = Path.Combine(Path.GetTempPath(), "RanaImageTool.Tests", "external", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_external);
            File.WriteAllBytes(Temp.PathOf("visible.jpg"), jpeg);
            FsTestHelpers.CreateHiddenFile(Temp.PathOf(".hidden.jpg"), "hidden");
            FsTestHelpers.CreateDirectoryLink(Temp.PathOf("linked"), _external);
        }

        public TempDirectory Temp { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_external))
                    Directory.Delete(_external, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }

            Temp.Dispose();
        }
    }
}
