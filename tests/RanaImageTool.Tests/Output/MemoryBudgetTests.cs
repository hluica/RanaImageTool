using Microsoft.Extensions.DependencyInjection;
using Microsoft.IO;

using RanaImageTool.Imaging;
using RanaImageTool.Models;
using RanaImageTool.Output;
using RanaImageTool.Scanning;
using RanaImageTool.Services;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Memory")]
public sealed class MemoryBudgetTests
{
    private static async Task<BatchSummary> RunProcessorAsync(
        BatchOptions options,
        IOperationObserver? observer = null,
        TestConsole? console = null,
        CancellationToken cancellationToken = default)
    {
        console ??= new TestConsole();
        var services = new ServiceCollection();
        _ = services.AddSingleton(console);
        _ = services.AddSingleton<IAppConsole>(console);
        _ = services.AddSingleton<IProgressUi>(NullProgressUi.Instance);
        _ = services.AddSingleton<IOperationObserver>(observer ?? NullOperationObserver.Instance);
        _ = services.AddSingleton(_ => new RecyclableMemoryStreamManager(new RecyclableMemoryStreamManager.Options
        {
            BlockSize = 131072,
            LargeBufferMultiple = 1048576,
            MaximumBufferSize = 134217728,
            MaximumSmallPoolFreeBytes = 67108864L,
            MaximumLargePoolFreeBytes = 134217728L,
            GenerateCallStacks = false,
        }));
        _ = services.AddSingleton<IImageProcessor, ImageProcessor>();
        _ = services.AddSingleton<IFileTreeWalker, FileTreeWalker>();
        _ = services.AddSingleton<IOutputPlanner, OutputPlanner>();
        _ = services.AddSingleton<IOutputTransactionFactory, OutputTransactionFactory>();
        _ = services.AddSingleton<BatchProcessor>();
        using var provider = services.BuildServiceProvider();
        return await provider.GetRequiredService<BatchProcessor>().ExecuteAsync(options, cancellationToken);
    }

    private static BatchOptions ConvertOptions(string root, int budgetMiB) => new(
        CommandKind.Convert,
        root,
        budgetMiB,
        false,
        false,
        false,
        null);

    [Fact]
    public async Task SingleImageOverBudgetFailsBeforeFullReadOrAllocation()
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("large.jpg"), 2000, 2000);
        string before = OutputTestSupport.Snapshot(temp.Root);

        var summary = await RunProcessorAsync(ConvertOptions(temp.Root, 64));

        Assert.Equal(1, summary.CandidateCount);
        Assert.Equal(0, summary.CommittedCount);
        var failure = Assert.Single(summary.Failures);
        Assert.Contains("memory estimate", failure.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("budget", failure.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(source, failure.Reason, StringComparison.Ordinal);
        Assert.Equal(0, summary.ExitCode);
        Assert.Equal(0, summary.PeakBilledBytes);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.False(File.Exists(temp.PathOf("large.png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData(50000, 50000)]
    [InlineData(65535, 65535)]
    public async Task HugeHeaderDimensionsFailFromEstimateWithoutPixelAllocation(int width, int height)
    {
        using var temp = new TempDirectory();
        string source = temp.PathOf("huge.jpg");
        OutputTestSupport.WriteCraftedJpeg(source, width, height);
        string before = OutputTestSupport.Snapshot(temp.Root);

        var summary = await RunProcessorAsync(ConvertOptions(temp.Root, 64));

        Assert.Equal(1, summary.CandidateCount);
        Assert.Equal(0, summary.CommittedCount);
        var failure = Assert.Single(summary.Failures);
        Assert.Contains("memory estimate", failure.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, summary.ExitCode);
        Assert.Equal(0, summary.PeakBilledBytes);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(1024)]
    [InlineData(16384)]
    public async Task BudgetBoundaryValuesAreAccepted(int budgetMiB)
    {
        using var temp = new TempDirectory();
        _ = OutputTestSupport.CreateJpeg(temp.PathOf("small.jpg"), 16, 16);

        var result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--memory-budget", budgetMiB.ToString()]);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(temp.PathOf("small.png")));
        Assert.False(File.Exists(temp.PathOf("small.jpg")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Theory]
    [InlineData("63")]
    [InlineData("0")]
    [InlineData("16385")]
    [InlineData("abc")]
    public async Task InvalidBudgetValueExits2WithoutTouchingFiles(string value)
    {
        using var temp = new TempDirectory();
        string source = OutputTestSupport.CreateJpeg(temp.PathOf("small.jpg"), 16, 16);
        string before = OutputTestSupport.Snapshot(temp.Root);

        var result = await OutputTestSupport.RunAsync(["convert", "-p", temp.Root, "--memory-budget", value]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(before, OutputTestSupport.Snapshot(temp.Root));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task PeakActiveLeaseBytesNeverExceedBudget()
    {
        using var temp = new TempDirectory();
        for (int i = 0; i < 8; i++)
            _ = OutputTestSupport.CreateJpeg(temp.PathOf($"image-{i}.jpg"), 1000, 1000, (byte)i);

        var summary = await RunProcessorAsync(ConvertOptions(temp.Root, 96));

        Assert.Equal(8, summary.CandidateCount);
        Assert.Equal(8, summary.CommittedCount);
        Assert.Equal(0, summary.ExitCode);
        Assert.Equal(96L * 1024 * 1024, summary.MemoryBudgetBytes);
        Assert.InRange(summary.PeakBilledBytes, 1, summary.MemoryBudgetBytes);
        Assert.True(summary.PeakBilledBytes >= 32L * 1000 * 1000);
        Assert.Empty(OutputTestSupport.TransactionDirectories(temp.Root));
    }

    [Fact]
    public async Task MemoryBudgetLeaseWaitsUntilCapacityIsReleased()
    {
        var budget = new MemoryBudget(1000);
        var first = await budget.AcquireAsync(600, CancellationToken.None);
        var waiting = budget.AcquireAsync(600, CancellationToken.None).AsTask();
        try
        {
            await Task.Delay(100);
            Assert.False(waiting.IsCompleted);
            Assert.Equal(600, budget.UsedBytes);
            first.Dispose();
            var second = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                Assert.Equal(600, budget.UsedBytes);
                Assert.True(budget.PeakBytes <= 600);
            }
            finally
            {
                second.Dispose();
            }

            Assert.Equal(0, budget.UsedBytes);
        }
        finally
        {
            first.Dispose();
            if (waiting.IsCompletedSuccessfully)
            {
                var completed = await waiting;
                completed.Dispose();
            }
        }
    }

    [Fact]
    public async Task ManyFailedCandidatesAreAggregatedWithoutOutputsOrTransactions()
    {
        using var temp = new TempDirectory();
        for (int i = 0; i < 120; i++)
            _ = temp.CreateTextFile($"bad-{i:000}.jpg", "not a jpeg");

        var summary = await RunProcessorAsync(ConvertOptions(temp.Root, 1024));

        Assert.Equal(120, summary.CandidateCount);
        Assert.Equal(0, summary.CommittedCount);
        Assert.Equal(120, summary.Failures.Count);
        Assert.Equal(0, summary.ExitCode);
        Assert.Equal(0, summary.PeakBilledBytes);
        Assert.Empty(Directory.EnumerateFiles(temp.Root, "*.png"));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }
}
