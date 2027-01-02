using System.Text.RegularExpressions;

using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Scan;

[Trait("Category", "Scan")]
public sealed class ScanCommandTests
{
    [Fact]
    public async Task ScanCountsRecursivelyByExtensionOnlyIncludingUppercaseAndFakeContent()
    {
        using var temp = new TempDirectory();
        _ = temp.CreateTextFile("a.jpg", "not a jpeg");
        _ = temp.CreateTextFile("b.JPEG", "also not a jpeg");
        _ = temp.CreateTextFile("fake.jpg", new string('x', 64));
        _ = temp.CreateTextFile("sub/c.png", "not a png");
        _ = temp.CreateTextFile("sub/deeper/d.PNG", "not a png");
        _ = temp.CreateTextFile("e.webp", "not a webp");
        _ = temp.CreateTextFile("ignored.txt", "ignored");
        _ = temp.CreateTextFile("image.gif", "ignored");
        string before = Snapshot(temp.Root);

        var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal((3, 0), ReadRow(result.StdOut, "JPEG"));
        Assert.Equal((2, 0), ReadRow(result.StdOut, "PNG"));
        Assert.Equal((1, 0), ReadRow(result.StdOut, "WebP"));
        Assert.Equal((6, 0), ReadRow(result.StdOut, "Total"));
        Assert.Contains("Hidden files: 0", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Hidden directories: 0", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Symbolic links/junctions: 0", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Unreadable directories: 0", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(temp.Root));
        Assert.Empty(Directory.EnumerateDirectories(temp.Root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task HiddenEntriesAreSkippedByDefaultAndIncludedOnRequest()
    {
        using var temp = new TempDirectory();
        _ = temp.CreateTextFile("visible.jpg", "fake");
        string hiddenFile = temp.PathOf(".hidden.jpg");
        FsTestHelpers.CreateHiddenFile(hiddenFile, "fake");
        string hiddenDirectory = temp.PathOf(".hidden-dir");
        FsTestHelpers.CreateHiddenDirectory(hiddenDirectory);
        File.WriteAllText(Path.Combine(hiddenDirectory, "inside.png"), "fake");

        var defaultResult = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
        Assert.Equal(0, defaultResult.ExitCode);
        Assert.Equal((1, 0), ReadRow(defaultResult.StdOut, "JPEG"));
        Assert.Equal((0, 0), ReadRow(defaultResult.StdOut, "PNG"));
        Assert.Contains("Hidden files: 1", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("Hidden directories: 1", defaultResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("[WARNING]", defaultResult.StdErr, StringComparison.Ordinal);
        Assert.Contains(hiddenFile, defaultResult.StdErr, StringComparison.Ordinal);
        Assert.Contains(hiddenDirectory, defaultResult.StdErr, StringComparison.Ordinal);

        var included = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--include-hidden"]);
        Assert.Equal(0, included.ExitCode);
        Assert.Equal((2, 0), ReadRow(included.StdOut, "JPEG"));
        Assert.Equal((1, 0), ReadRow(included.StdOut, "PNG"));
        Assert.Contains("Hidden files: 0", included.StdOut, StringComparison.Ordinal);
        Assert.Contains("Hidden directories: 0", included.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[WARNING]", included.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NestedLinksAreSkippedAndNeverTraversed()
    {
        using var temp = new TempDirectory();
        _ = temp.CreateTextFile("real.jpg", "fake");
        string external = Path.Combine(Path.GetDirectoryName(temp.Root)!, $"external-{Guid.NewGuid():N}");
        _ = Directory.CreateDirectory(external);
        try
        {
            string outside = Path.Combine(external, "outside.jpg");
            File.WriteAllText(outside, "outside");
            string directoryLink = temp.PathOf("link-to-outside");
            FsTestHelpers.CreateDirectoryLink(directoryLink, external);
            string loop = temp.PathOf("loop-to-self");
            FsTestHelpers.CreateDirectoryLink(loop, temp.Root);
            bool createdFileLink = FsTestHelpers.TryCreateFileLink(temp.PathOf("linked.jpg"), temp.PathOf("real.jpg"));
            int expectedLinks = 2 + (createdFileLink ? 1 : 0);

            var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal((1, 0), ReadRow(result.StdOut, "JPEG"));
            Assert.Contains($"Symbolic links/junctions: {expectedLinks}", result.StdOut, StringComparison.Ordinal);
            Assert.Contains(loop, result.StdErr, StringComparison.Ordinal);
            Assert.Contains(directoryLink, result.StdErr, StringComparison.Ordinal);
            Assert.False(result.StdOut.Contains(outside, StringComparison.Ordinal));
            if (createdFileLink)
                Assert.Contains(temp.PathOf("linked.jpg"), result.StdErr, StringComparison.Ordinal);
            Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
            Assert.Equal("outside", File.ReadAllText(outside));
        }
        finally
        {
            try
            {
                Directory.Delete(external, recursive: true);
            }
            catch { }
        }
    }

    [Fact]
    public async Task RootItselfMayBeALink()
    {
        using var temp = new TempDirectory();
        string actual = temp.CreateDirectory("actual");
        _ = temp.CreateTextFile("actual/inside.jpg", "fake");
        string rootLink = temp.PathOf("root-link");
        FsTestHelpers.CreateDirectoryLink(rootLink, actual);

        var result = await CliTestHost.RunAsync(["scan", "-p", rootLink]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal((1, 0), ReadRow(result.StdOut, "JPEG"));
        Assert.Contains("[INFO]", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableFileIsCountedAndReportedAsUnreadable()
    {
        using var temp = new TempDirectory();
        string path = temp.CreateTextFile("blocked.jpg", "secret");
        FsTestHelpers.SetFileUnreadable(path, out var restore);
        try
        {
            var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
            Assert.Equal(1, result.ExitCode);
            Assert.Equal((1, 1), ReadRow(result.StdOut, "JPEG"));
            Assert.Equal((1, 1), ReadRow(result.StdOut, "Total"));
            Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
            Assert.Contains(path, result.StdErr, StringComparison.Ordinal);
            Assert.Contains("unreadable file", result.StdErr, StringComparison.OrdinalIgnoreCase);

            var quiet = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--quiet"]);
            Assert.Equal(1, quiet.ExitCode);
            Assert.Equal((1, 1), ReadRow(quiet.StdOut, "JPEG"));
            Assert.Contains("[ERROR]", quiet.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            restore();
        }
    }

    [Fact]
    public async Task UnreadableDirectoryIsReportedWithoutInventingCounts()
    {
        using var temp = new TempDirectory();
        string directory = temp.CreateDirectory("blocked-dir");
        File.WriteAllText(Path.Combine(directory, "nested.jpg"), "fake");
        FsTestHelpers.SetDirectoryUnreadable(directory, out var restore);
        try
        {
            var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
            Assert.Equal(1, result.ExitCode);
            Assert.Equal((0, 0), ReadRow(result.StdOut, "JPEG"));
            Assert.Contains("Unreadable directories: 1", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
            Assert.Contains(directory, result.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            restore();
        }
    }

    [Fact]
    public async Task UnreadableRootReturns1WithoutTable()
    {
        using var temp = new TempDirectory();
        string directory = temp.CreateDirectory("blocked-root");
        File.WriteAllText(Path.Combine(directory, "nested.jpg"), "fake");
        FsTestHelpers.SetDirectoryUnreadable(directory, out var restore);
        try
        {
            var result = await CliTestHost.RunAsync(["scan", "-p", directory]);
            Assert.Equal(1, result.ExitCode);
            Assert.DoesNotContain("Format", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("Total", result.StdOut, StringComparison.Ordinal);
            Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            restore();
        }
    }

    [Fact]
    public async Task LeftoverTransactionDirectoryMakesScanIncomplete()
    {
        using var temp = new TempDirectory();
        _ = temp.CreateTextFile("normal.jpg", "fake");
        string transaction = temp.CreateDirectory("nested/.rana-image-tool-txn-0123456789abcdef0123456789abcdef");
        File.WriteAllText(Path.Combine(transaction, "staged.jpg"), "fake");

        var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal((1, 0), ReadRow(result.StdOut, "JPEG"));
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("leftover transaction", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(transaction, result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeftoverTransactionInsideHiddenDirectoryIsStillDetected()
    {
        using var temp = new TempDirectory();
        string hidden = temp.PathOf(".hidden");
        FsTestHelpers.CreateHiddenDirectory(hidden);
        string transaction = Path.Combine(hidden, ".rana-image-tool-txn-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        _ = Directory.CreateDirectory(transaction);

        var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal((0, 0), ReadRow(result.StdOut, "JPEG"));
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains(transaction, result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransactionDirectoryAsRootIsReportedIncomplete()
    {
        using var temp = new TempDirectory();
        string transaction = temp.CreateDirectory(".rana-image-tool-txn-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var result = await CliTestHost.RunAsync(["scan", "-p", transaction, "--verbose"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains(transaction, result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task QuietKeepsTableAndErrorButSuppressesWarnings()
    {
        using var temp = new TempDirectory();
        string hidden = temp.PathOf(".hidden.jpg");
        FsTestHelpers.CreateHiddenFile(hidden, "fake");
        File.WriteAllText(temp.PathOf("visible.jpg"), "fake");

        var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--quiet"]);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal((1, 0), ReadRow(result.StdOut, "JPEG"));
        Assert.Contains("Hidden files: 1", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[INFO]", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerboseListsEverySkippedAndUnreadablePath()
    {
        using var temp = new TempDirectory();
        string hiddenFile = temp.PathOf(".hidden.jpg");
        FsTestHelpers.CreateHiddenFile(hiddenFile, "fake");
        string link = temp.PathOf("link-to-external");
        string targetDirectory = temp.CreateDirectory("target-directory");
        FsTestHelpers.CreateDirectoryLink(link, targetDirectory);

        var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(hiddenFile, result.StdErr, StringComparison.Ordinal);
        Assert.Contains(link, result.StdErr, StringComparison.Ordinal);
        Assert.Contains("skipped hidden file", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("skipped symbolic link", result.StdErr, StringComparison.Ordinal);
    }

    private static (int Count, int Unreadable) ReadRow(string stdout, string label)
    {
        var match = Regex.Match(stdout, $@"(?m)^{Regex.Escape(label)}\s+(\d+)\s+(\d+)\s*$");
        Assert.True(match.Success, $"Row '{label}' was not found in output:\n{stdout}");
        return (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value));
    }

    private static string Snapshot(string root)
    {
        var entries = new List<string>();
        foreach (string entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, entry);
            entries.Add(File.Exists(entry) ? $"{relative}|{Convert.ToHexString(File.ReadAllBytes(entry))}" : $"{relative}|dir");
        }

        return string.Join("\n", entries);
    }
}
