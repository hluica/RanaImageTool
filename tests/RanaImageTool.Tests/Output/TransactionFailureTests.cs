using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Output")]
public sealed class TransactionFailureTests
{
    private static CheckpointObserver ThrowingAt(string checkpoint)
    {
        var gate = new object();
        bool fired = false;
        return new CheckpointObserver((stage, _) =>
        {
            lock (gate)
            {
                if (fired || stage != checkpoint)
                    return;
                fired = true;
            }

            throw new IOException("Injected failure at " + checkpoint);
        });
    }

    [Fact]
    public async Task StagingFailureLeavesSourceUntouchedAndNoTransaction()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string before = OutputTestSupport.Snapshot(temp.Root);
        CheckpointObserver observer = ThrowingAt("stage.create.after");

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(temp.PathOf("a.png")));
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData("item.target-backup.after")]
    [InlineData("item.source-move.after")]
    [InlineData("item.stage-move.before")]
    [InlineData("item.source-backup-delete.before")]
    public async Task CommitFailuresRollBackSourceAndPreviousTarget(string checkpoint)
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.CreateTextFile("a.png", "old target");
        string before = OutputTestSupport.Snapshot(temp.Root);
        CheckpointObserver observer = ThrowingAt(checkpoint);

        CliResult result = await OutputTestSupport.RunAsync(
            ["convert", "-p", temp.Root, "--on-conflict", "overwrite"],
            observer);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(target));
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData("commit.recheck.before")]
    [InlineData("commit.started")]
    public async Task PreCommitFailureCleansStagedFilesWithoutChangingFinalPaths(string checkpoint)
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string before = OutputTestSupport.Snapshot(temp.Root);
        CheckpointObserver observer = ThrowingAt(checkpoint);

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(temp.PathOf("a.png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task TargetBackupCleanupFailureLeavesCommittedOutputAndTransaction()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.CreateTextFile("a.png", "old target");
        CheckpointObserver observer = ThrowingAt("item.target-backup-delete.before");

        CliResult result = await OutputTestSupport.RunAsync(
            ["convert", "-p", temp.Root, "--on-conflict", "overwrite"],
            observer);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("Committed: " + target, result.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(source));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(target)[..4]);
        List<string> transactions = OutputTestSupport.TransactionDirectories(temp.Root);
        string transaction = Assert.Single(transactions);
        Assert.True(File.Exists(Path.Combine(transaction, "manifest.json")));
        Assert.Contains("committed", File.ReadAllText(Path.Combine(transaction, "manifest.json")), StringComparison.Ordinal);
        Assert.NotEmpty(Directory.EnumerateFiles(transaction, "*.bak"));

        CliResult next = await OutputTestSupport.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
        Assert.Equal(1, next.ExitCode);
        Assert.Contains(transaction, next.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransactionDirectoryCleanupFailureIsReportedAndDetectedNextRun()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        CheckpointObserver observer = ThrowingAt("txn.cleanup.before");

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer);

        Assert.Equal(1, result.ExitCode);
        Assert.True(File.Exists(temp.PathOf("a.png")));
        Assert.False(File.Exists(source));
        List<string> transactions = OutputTestSupport.TransactionDirectories(temp.Root);
        string transaction = Assert.Single(transactions);
        Assert.True(File.Exists(Path.Combine(transaction, "manifest.json")));
        Assert.Contains("cleanup failed", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(transaction, result.StdErr, StringComparison.Ordinal);

        CliResult next = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);
        Assert.Equal(1, next.ExitCode);
        Assert.Contains(transaction, next.StdErr, StringComparison.Ordinal);
        Assert.True(File.Exists(temp.PathOf("a.png")));
    }

    [Fact]
    public async Task ManifestFailureAfterSourceDeletionDoesNotRollBackCommittedTarget()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        CheckpointObserver observer = ThrowingAt("item.committed-manifest.before");

        CliResult result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("Committed: " + temp.PathOf("a.png"), result.StdErr, StringComparison.Ordinal);
        Assert.True(File.Exists(temp.PathOf("a.png")));
        Assert.False(File.Exists(source));
        Assert.Contains("committed", result.StdErr, StringComparison.Ordinal);
        string transaction = Assert.Single(OutputTestSupport.TransactionDirectories(temp.Root));
        Assert.True(File.Exists(Path.Combine(transaction, "manifest.json")));
        Assert.False(File.Exists(Path.Combine(transaction, "source-0.bak")));
    }

    [Fact]
    public async Task LeftoverTransactionDirectoryBlocksBatchAndIsReportedByScan()
    {
        using var temp = new TempDirectory();
        string txn = temp.CreateDirectory(".rana-image-tool-txn-0123456789abcdef0123456789abcdef");
        File.WriteAllText(Path.Combine(txn, "manifest.json"), "{}");
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string before = OutputTestSupport.Snapshot(temp.Root);

        CliResult convert = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root]);
        Assert.Equal(1, convert.ExitCode);
        Assert.Contains(txn, convert.StdErr, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.False(File.Exists(temp.PathOf("a.png")));

        CliResult scan = await OutputTestSupport.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
        Assert.Equal(1, scan.ExitCode);
        Assert.Contains(txn, scan.StdErr, StringComparison.Ordinal);
        Assert.True(File.Exists(source));
    }
}
