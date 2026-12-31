using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Output")]
public sealed class ConflictPolicyTests
{
    [Fact]
    public async Task DefaultFailRefusesExistingTargetWithZeroWrites()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.CreateTextFile("a.png", "old target");
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("[CONFLICT]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(target));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task RenameCreatesUniqueNameAndKeepsExistingTarget()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string existing = temp.CreateTextFile("a.png", "old target");

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "rename"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.False(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(existing));
        string renamed = temp.PathOf("a (1).png");
        Assert.True(File.Exists(renamed));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(renamed)[..4]);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task OverwriteReplacesExistingTargetThroughTransaction()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.CreateTextFile("a.png", "old target");

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "overwrite"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.False(File.Exists(source));
        Assert.NotEqual("old target", File.ReadAllText(target));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(target)[..4]);
        Assert.Empty(Directory.EnumerateFiles(temp.Root, "*.tmp_*"));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task BatchSameTargetFailsAndRenameProducesDeterministicUniqueNames()
    {
        using var temp = new TempDirectory();
        string first = OutputTestSupport.CreateJpeg(temp.PathOf("same.jpg"), r: 1);
        string second = OutputTestSupport.CreateJpeg(temp.PathOf("same.jpeg"), r: 2);
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult fail = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);
        Assert.Equal(1, fail.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);

        CliResult overwrite = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "overwrite"]);
        Assert.Equal(1, overwrite.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);

        CliResult rename = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "rename"]);
        Assert.Equal(0, rename.ExitCode);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.True(File.Exists(temp.PathOf("same.png")));
        Assert.True(File.Exists(temp.PathOf("same (1).png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
        string expectedNames = string.Join("|", Directory.EnumerateFiles(temp.Root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));

        for (int iteration = 0; iteration < 10; iteration++)
        {
            using var fresh = new TempDirectory();
            OutputTestSupport.CreateJpeg(fresh.PathOf("same.jpg"));
            OutputTestSupport.CreateJpeg(fresh.PathOf("same.jpeg"));
            CliResult repeated = await OutputTestSupport.RunAsync(["convert", "-p", fresh.Root, "--on-conflict", "rename"]);
            Assert.Equal(0, repeated.ExitCode);
            string names = string.Join("|", Directory.EnumerateFiles(fresh.Root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            Assert.Equal(expectedNames, names);
        }
    }

    [Fact]
    public async Task DirectoryTargetIsNotRemoved()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string directory = temp.PathOf("a.png");
        Directory.CreateDirectory(directory);
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult fail = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);
        Assert.Equal(1, fail.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));

        CliResult overwrite = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "overwrite"]);
        Assert.Equal(1, overwrite.ExitCode);
        Assert.True(Directory.Exists(directory));
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));

        CliResult rename = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "rename"]);
        Assert.Equal(0, rename.ExitCode);
        Assert.True(Directory.Exists(directory));
        Assert.True(File.Exists(temp.PathOf("a (1).png")));
        Assert.False(File.Exists(source));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task SetPpiSourceTargetCrossFailsAndConflictOptionIsRejected()
    {
        using var temp = new TempDirectory();
        string pngSource = OutputTestSupport.CreatePng(temp.PathOf("a.jpg"));
        string jpegSource = OutputTestSupport.CreateJpeg(temp.PathOf("a.png"));
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult fail = await OutputTestSupport.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);
        Assert.Equal(1, fail.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.Contains("source path", fail.StdErr, StringComparison.OrdinalIgnoreCase);

        CliResult overwrite = await OutputTestSupport.RunAsync(["setppi", "-p", temp.Root, "--val", "300", "--on-conflict", "overwrite"]);
        Assert.Equal(2, overwrite.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.Contains("--on-conflict", overwrite.StdErr, StringComparison.Ordinal);

        CliResult rename = await OutputTestSupport.RunAsync(["setppi", "-p", temp.Root, "--val", "300", "--on-conflict", "rename"]);
        Assert.Equal(2, rename.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(pngSource));
        Assert.True(File.Exists(jpegSource));
        Assert.Contains("--on-conflict", rename.StdErr, StringComparison.Ordinal);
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
        Assert.Contains("[CONFLICT]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(existing));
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

    [Fact]
    public async Task OverwriteReplacesLinkEntryWithoutWritingThroughIt()
    {
        using var temp = new TempDirectory();
        string real = temp.CreateTextFile("real.png", "outside target");
        string link = temp.PathOf("a.png");
        if (!FsTestHelpers.TryCreateFileLink(link, real))
            return;
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--on-conflict", "overwrite"]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(source));
        Assert.Equal("outside target", File.ReadAllText(real));
        Assert.True(File.Exists(link));
        Assert.False((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(link)[..4]);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }
}
