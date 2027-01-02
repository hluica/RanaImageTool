using System.Diagnostics;
using System.Text;

using RanaImageTool;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Output")]
public sealed class CancellationTests
{
    [Fact]
    public async Task PreCanceledBatchTokenReturns130WithoutTouchingFiles()
    {
        using var temp = new TempDirectory();
        _ = temp.CreateTextFile("a.jpg", "source");
        string before = OutputTestSupport.Snapshot(temp.Root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], null, cts.Token);

        Assert.Equal(130, result.ExitCode);
        Assert.Contains("[CANCELLED]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.Equal(string.Empty, result.StdOut);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData("header")]
    [InlineData("read")]
    [InlineData("decode")]
    [InlineData("before-stage")]
    [InlineData("staged")]
    [InlineData("before-commit")]
    public async Task CancellationBeforeCommitRollsBackStagedOutputsAndReturns130(string checkpoint)
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string before = OutputTestSupport.Snapshot(temp.Root);
        using var cts = new CancellationTokenSource();
        bool fired = false;
        object gate = new();
        var observer = new CheckpointObserver((stage, _) =>
        {
            lock (gate)
            {
                if (fired || stage != checkpoint)
                    return;
                fired = true;
            }

            cts.Cancel();
        });

        var result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer, cts.Token);

        Assert.Equal(130, result.ExitCode);
        Assert.Contains("[CANCELLED]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(temp.PathOf("a.png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData("commit.started")]
    [InlineData("item.stage-move.after")]
    public async Task CancellationAfterCommitStartsDoesNotReturn130OrRollBack(string checkpoint)
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
        string target = temp.PathOf("a.png");
        using var cts = new CancellationTokenSource();
        bool fired = false;
        object gate = new();
        var observer = new CheckpointObserver((stage, _) =>
        {
            lock (gate)
            {
                if (fired || stage != checkpoint)
                    return;
                fired = true;
            }

            cts.Cancel();
        });

        var result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root], observer, cts.Token);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.False(File.Exists(source));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(target)[..4]);
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task UnixRealSigintBeforeCommitReturns130AndLeavesNoOutput()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        for (int i = 0; i < 24; i++)
            _ = OutputTestSupport.CreateJpeg(temp.PathOf($"image-{i:00}.jpg"), 2000, 2000, (byte)i);

        string toolAssembly = typeof(RanaImageApplication).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(toolAssembly);
        start.ArgumentList.Add("convert");
        start.ArgumentList.Add("-p");
        start.ArgumentList.Add(temp.Root);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start tool process.");
        using var inspected = new ManualResetEventSlim(false);
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { } line && line.Contains("Inspected", StringComparison.Ordinal))
                inspected.Set();
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            Assert.True(inspected.Wait(30_000), "Tool did not reach the processing stage.");
            Assert.False(process.HasExited, "Batch exited before SIGINT could be sent; increase fixture workload.");
            using var kill = Process.Start("/bin/kill", ["-INT", process.Id.ToString()]);
            Assert.NotNull(kill);
            _ = kill.WaitForExit(5_000);

            using var timeout = new CancellationTokenSource(30_000);
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(130, process.ExitCode);
            Assert.False(File.Exists(temp.PathOf("image-00.png")));
            Assert.True(File.Exists(temp.PathOf("image-00.jpg")));
            OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
    }

    [Fact]
    public async Task SigkillDuringStagingLeavesResidualTransactionDetectedByNextRun()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        for (int i = 0; i < 24; i++)
            _ = OutputTestSupport.CreateJpeg(temp.PathOf($"image-{i:00}.jpg"), 2000, 2000, (byte)i);

        string toolAssembly = typeof(RanaImageApplication).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(toolAssembly);
        start.ArgumentList.Add("convert");
        start.ArgumentList.Add("-p");
        start.ArgumentList.Add(temp.Root);
        start.ArgumentList.Add("--quiet");

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start tool process.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        string? txn = null;
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline && !process.HasExited)
            {
                txn = OutputTestSupport.TransactionDirectories(temp.Root).FirstOrDefault();
                if (txn is not null)
                    break;
                await Task.Delay(5);
            }

            Assert.NotNull(txn);
            process.Kill(entireProcessTree: true);
            using var timeout = new CancellationTokenSource(15_000);
            await process.WaitForExitAsync(timeout.Token);
            Assert.NotEmpty(OutputTestSupport.TransactionDirectories(temp.Root));

            var next = await OutputTestSupport.RunAsync(["scan", "-p", temp.Root, "--verbose"]);
            Assert.Equal(1, next.ExitCode);
            Assert.Contains("leftover transaction", next.StdErr, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(txn!, next.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
    }
}
