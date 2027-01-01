using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class CliBehaviorTests
{
    private static readonly string[][] InvalidInvocations =
    [
        ["scan", "--bogus"],
        ["scan", "-p"],
        ["scan", "--path"],
        ["setppi", "--vall", "300"],
        ["setppi", "--val", "abc"],
        ["setppi", "--val", "0"],
        ["setppi", "--val", "-1"],
        ["setppi", "--val", "65536"],
        ["setppi", "--val="],
        ["setppi", "--linear", "--val"],
        ["setppi", "--linear", "--val", "300"],
        ["scan", "--verbose", "--quiet"],
        ["SCAN"],
        ["scan", "--Path"],
        ["convert", "--on-conflict", "Fail"],
        ["convert", "--on-conflict=rename"],
        ["webp", "--on-conflict", "fail"],
        ["convert", "--memory-budget", "63"],
        ["convert", "--memory-budget", "16385"],
        ["scan", "--on-conflict", "fail"],
        ["scan", "--memory-budget", "1024"],
        ["setppi", "--on-conflict", "fail"],
        ["setppi", "--on-conflict=overwrite"],
        ["convert", "--overwrite"],
        ["trans"],
        ["webp", "extra"],
        ["--jobs", "4"],
        ["--dry-run"],
        ["scan", "--follow-symlinks"],
        ["convert", "--val", "300"],
        ["webp", "--linear"],
    ];

    [Fact]
    public async Task UsageErrorsReturn2WithoutTouchingTheFileSystem()
    {
        using var temp = new TempDirectory();
        temp.CreateTextFile("existing.jpg", "source");
        string before = Snapshot(temp.Root);

        foreach (string[] invalid in InvalidInvocations)
        {
            string[] args = invalid.Concat(["-p", temp.Root]).ToArray();
            CliResult result = await CliTestHost.RunAsync(args);

            Assert.Equal(2, result.ExitCode);
            Assert.Equal(string.Empty, result.StdOut);
            Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
            Assert.Equal(1, NonEmptyLineCount(result.StdErr));
            Assert.DoesNotContain("Exception", result.StdErr, StringComparison.Ordinal);
            Assert.DoesNotContain(" at ", result.StdErr, StringComparison.Ordinal);
            CliTestHost.AssertNoAnsi(result);
            Assert.Equal(before, Snapshot(temp.Root));
            Assert.Empty(Directory.EnumerateDirectories(temp.Root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task MissingRootOrFileRootReturns1WithErrorOnly()
    {
        using var temp = new TempDirectory();
        string notDirectory = temp.CreateTextFile("file.jpg", "not a directory");
        string missing = temp.PathOf("missing");

        foreach (string root in new[] { missing, notDirectory })
        {
            CliResult result = await CliTestHost.RunAsync(["scan", "-p", root]);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
            Assert.DoesNotContain("Format", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("Total", result.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", result.StdErr, StringComparison.Ordinal);
            CliTestHost.AssertNoAnsi(result);
        }
    }

    [Fact]
    public async Task EmptyScanPrintsZeroTableAndWarning()
    {
        using var temp = new TempDirectory();
        CliResult result = await CliTestHost.RunAsync(["scan", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Format", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Count", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Unreadable", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("JPEG", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PNG", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("WebP", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Total", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[ERROR]", result.StdErr, StringComparison.Ordinal);
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task QuietSuppressesInfoAndWarningButKeepsScanTable()
    {
        using var temp = new TempDirectory();
        CliResult result = await CliTestHost.RunAsync(["scan", "-p", temp.Root, "--quiet"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Format", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[INFO]", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.StdErr);
        CliTestHost.AssertNoAnsi(result);
    }

    [Fact]
    public async Task QuietDoesNotSuppressRootErrors()
    {
        using var temp = new TempDirectory();
        CliResult result = await CliTestHost.RunAsync(["scan", "--quiet", "-p", temp.PathOf("missing")]);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultPathUsesTheCurrentWorkingDirectory()
    {
        using var temp = new TempDirectory();
        temp.CreateTextFile("current.jpg", "fake");
        string originalDirectory = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(temp.Root);
            CliResult result = await CliTestHost.RunAsync(["scan", "--quiet"]);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("JPEG", result.StdOut, StringComparison.Ordinal);
            Assert.Matches(@"JPEG\s+1\s+0", result.StdOut);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalDirectory);
        }
    }

    [Fact]
    public async Task NonTerminalOutputContainsNoAnsiControlSequences()
    {
        using var temp = new TempDirectory();
        temp.CreateTextFile("image.jpg", "fake");
        CliResult scan = await CliTestHost.RunAsync(["scan", "-p", temp.Root], terminal: false);
        CliTestHost.AssertNoAnsi(scan);

        CliResult help = await CliTestHost.RunAsync(["--help"], terminal: false);
        CliTestHost.AssertNoAnsi(help);
    }

    [Fact]
    public void DisplayPathEscapesControlCharactersAndKeepsOrdinaryUnicode()
    {
        string displayed = RanaImageTool.Services.ConsoleText.DisplayPath("a\nb\u0001图片");
        Assert.Equal("aU+000AbU+0001图片", displayed);
        Assert.DoesNotContain("\n", displayed, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0001", displayed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScanEscapesControlCharactersInDisplayedRootPath()
    {
        using var temp = new TempDirectory();
        string name = OperatingSystem.IsWindows() ? "safe-root-name" : "root\u0001name";
        string root = Path.Combine(temp.Root, name);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "x.jpg"), "fake");

        CliResult result = await CliTestHost.RunAsync(["scan", "-p", root]);
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("\u0001", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0001", result.StdErr, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains("U+0001", result.StdOut, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PreCanceledTokenReturns130WithoutTouchingFiles()
    {
        using var temp = new TempDirectory();
        temp.CreateTextFile("image.jpg", "fake");
        string before = Snapshot(temp.Root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        CliResult result = await CliTestHost.RunAsync(["scan", "-p", temp.Root], cts.Token);
        Assert.Equal(130, result.ExitCode);
        Assert.Contains("[CANCELLED]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(before, Snapshot(temp.Root));
    }

    private static int NonEmptyLineCount(string text)
        => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Snapshot(string root)
    {
        var entries = new List<string>();
        foreach (string entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, entry);
            if (File.Exists(entry))
                entries.Add($"{relative}|{Convert.ToHexString(File.ReadAllBytes(entry))}");
            else
                entries.Add($"{relative}|dir");
        }

        return string.Join("\n", entries);
    }
}
