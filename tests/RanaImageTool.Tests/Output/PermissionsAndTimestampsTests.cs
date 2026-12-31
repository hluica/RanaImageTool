using System.Diagnostics;
using System.Text;

using RanaImageTool.Models;
using RanaImageTool.Output;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Output")]
public sealed class PermissionsAndTimestampsTests
{
    [Fact]
    public async Task TransactionUsesPrivatePermissionsPreservesBackupModeAndDoesNotCopyTimestamps()
    {
        using var temp = new TempDirectory();
        string source = temp.CreateTextFile("a.jpg", "original source");
        string target = temp.PathOf("a.png");
        DateTime oldTime = new(2000, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, oldTime);
        if (!OperatingSystem.IsWindows())
            FsTestHelpers.SetUnixMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        var planner = new OutputPlanner();
        OutputPlan plan = planner.Plan([new PlanningInput(source, ".png", false)], [source], ConflictPolicy.Fail);
        Assert.False(plan.HasConflicts);
        OutputPlanEntry entry = Assert.Single(plan.Entries);

        UnixFileMode? backupMode = null;
        var observer = new CheckpointObserver((stage, path) =>
        {
            if (stage == "item.source-backup-delete.before" && path is not null && !OperatingSystem.IsWindows())
                backupMode = File.GetUnixFileMode(path);
        });

        DateTime operationStart = DateTime.UtcNow;
        await using IOutputTransaction transaction = new OutputTransaction(planner, observer);
        StageSlot slot = await transaction.CreateStageAsync(0, source, entry, CancellationToken.None);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(slot.StageFilePath));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(slot.TransactionDirectory));
        }
        else
        {
            Assert.NotEqual(0, (int)(File.GetAttributes(slot.TransactionDirectory) & FileAttributes.Hidden));
        }

        byte[] bytes = Encoding.UTF8.GetBytes("staged output");
        await slot.Stream.WriteAsync(bytes);
        await slot.Stream.FlushAsync();
        slot.Stream.Flush(flushToDisk: true);
        await slot.Stream.DisposeAsync();

        CommitResult result = await transaction.CommitAsync([slot], [source], ConflictPolicy.Fail);
        DateTime operationEnd = DateTime.UtcNow;

        Assert.Equal([target], result.CommittedPaths);
        Assert.False(result.EnvironmentFailure);
        Assert.Empty(result.FailedItems);
        Assert.Empty(result.CleanupFailures);
        Assert.False(File.Exists(source));
        Assert.Equal("staged output", File.ReadAllText(target));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(target));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead,
                backupMode);
        }
        else
        {
            string control = temp.CreateTextFile("acl-control.txt", "control");
            string[] expected = AclEntries(control);
            string[] actual = AclEntries(target);
            Assert.True(
                expected.Length > 0 && expected.SequenceEqual(actual, StringComparer.Ordinal),
                "Windows target ACL must match a file created directly in the target directory.\n" +
                "Control ACL:\n" + RunIcacls(control) + "\nTarget ACL:\n" + RunIcacls(target));
        }

        DateTime writeTime = File.GetLastWriteTimeUtc(target);
        Assert.NotEqual(oldTime, writeTime);
        Assert.InRange(writeTime, operationStart.AddSeconds(-1), operationEnd.AddSeconds(1));
    }

    [Theory]
    [InlineData("item.stage-move.before")]
    [InlineData("item.source-backup-delete.before")]
    public async Task RollbackRestoresSourcePermissions(string checkpoint)
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.CreateTextFile("a.png", "old target");
        if (!OperatingSystem.IsWindows())
            FsTestHelpers.SetUnixMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        string? aclBefore = OperatingSystem.IsWindows() ? RunIcacls(source) : null;
        bool fired = false;
        var gate = new object();
        var observer = new CheckpointObserver((stage, _) =>
        {
            lock (gate)
            {
                if (fired || stage != checkpoint) return;
                fired = true;
            }

            throw new IOException("Injected rollback failure");
        });

        CliResult result = await OutputTestSupport.RunAsync(
            ["convert", "-p", temp.Root, "--on-conflict", "overwrite"],
            observer);

        Assert.Equal(1, result.ExitCode);
        Assert.True(File.Exists(source));
        Assert.Equal("old target", File.ReadAllText(target));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead,
                File.GetUnixFileMode(source));
        }
        else
        {
            Assert.Equal(aclBefore, RunIcacls(source));
        }

        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    private static string[] AclEntries(string path)
    {
        string output = RunIcacls(path);
        var entries = new List<string>();
        foreach (string rawLine in output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith(path, StringComparison.OrdinalIgnoreCase))
                line = line[path.Length..].Trim();
            if (line.Length == 0)
                continue;
            entries.Add(line.Replace("(I)", string.Empty, StringComparison.OrdinalIgnoreCase));
        }

        entries.Sort(StringComparer.Ordinal);
        return entries.ToArray();
    }

    private static string RunIcacls(string path)
    {
        var start = new ProcessStartInfo("icacls.exe", $"\"{path}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not run icacls.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException("icacls failed: " + process.StandardError.ReadToEnd());
        return output;
    }
}
