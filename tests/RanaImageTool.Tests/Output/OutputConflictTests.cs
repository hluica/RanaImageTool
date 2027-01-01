using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Output")]
public sealed class OutputConflictTests
{
    [Fact]
    public async Task ExistingTargetFailsBeforeAnyWriteAndIsNotRenamed()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.CreateTextFile("a.png", "old target");
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(target));
        Assert.False(File.Exists(temp.PathOf("a (1).png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task BatchTargetsThatCollideFailBeforeAnyWrite()
    {
        using var temp = new TempDirectory();
        string first = OutputTestSupport.CreateJpeg(temp.PathOf("same.jpg"), r: 1);
        string second = OutputTestSupport.CreateJpeg(temp.PathOf("same.jpeg"), r: 2);
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.False(File.Exists(temp.PathOf("same.png")));
        Assert.False(File.Exists(temp.PathOf("same (1).png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task DirectoryTargetIsReportedAndPreserved()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string directory = temp.PathOf("a.png");
        Directory.CreateDirectory(directory);
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("existing directory", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(directory));
        Assert.True(File.Exists(source));
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.False(File.Exists(temp.PathOf("a (1).png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task CommitRecheckFailsWhenTargetAppearsAfterStaging()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.PathOf("a.png");
        bool fired = false;
        var observer = new CheckpointObserver((stage, _) =>
        {
            if (!fired && stage == "commit.recheck.before")
            {
                fired = true;
                File.WriteAllText(target, "appeared during staging");
            }
        });

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer);

        Assert.True(fired);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(source));
        Assert.Equal("appeared during staging", File.ReadAllText(target));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task ExistingLinkTargetFailsWithoutWritingThroughIt()
    {
        using var temp = new TempDirectory();
        string real = temp.CreateTextFile("real.png", "outside target");
        string link = temp.PathOf("a.png");
        if (!FsTestHelpers.TryCreateFileLink(link, real))
            return;
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(link));
        Assert.Equal("outside target", File.ReadAllText(real));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task SetPpiSourceTargetCrossFailsBeforeAnyWrite()
    {
        using var temp = new TempDirectory();
        string pngSource = OutputTestSupport.CreatePng(temp.PathOf("a.jpg"));
        string jpegSource = OutputTestSupport.CreateJpeg(temp.PathOf("a.png"));
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("source path", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(pngSource));
        Assert.True(File.Exists(jpegSource));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task SetPpiMismatchedExtensionTargetAlreadyExistsFailsWithZeroWrites()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreatePng(temp.PathOf("a.jpg"));
        string existing = temp.CreateTextFile("a.png", "old target");
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(existing));
        Assert.False(File.Exists(temp.PathOf("a (1).png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task SetPpiInPlaceIsNotAConflictAndPreservesExtension()
    {
        using var temp = new TempDirectory();
        string jpg = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string jpeg = OutputTestSupport.CreateJpeg(temp.PathOf("b.jpeg"));

        CliResult first = await OutputTestSupport.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(0, first.ExitCode);
        Assert.True(File.Exists(jpg));
        Assert.True(File.Exists(jpeg));
        Assert.False(File.Exists(temp.PathOf("a.jpeg")));
        Assert.False(File.Exists(temp.PathOf("a (1).jpg")));
        Assert.False(File.Exists(temp.PathOf("b.jpg")));
        Assert.False(File.Exists(temp.PathOf("b (1).jpeg")));
        string[] names = Directory.EnumerateFiles(temp.Root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray()!;
        Assert.Equal(new[] { "a.jpg", "b.jpeg" }, names);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }
}
