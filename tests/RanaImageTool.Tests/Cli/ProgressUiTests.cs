using System.Text;
using System.Text.RegularExpressions;

using Microsoft.Extensions.DependencyInjection;

using RanaImageTool.Models;
using RanaImageTool.Output;
using RanaImageTool.Scanning;
using RanaImageTool.Services;
using RanaImageTool.Tests.Output;
using RanaImageTool.Tests.TestHelpers;

using Spectre.Console;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class ProgressUiTests
{
    private static readonly Regex ElapsedTime = new(@"in \d+\.\d{2}s\.", RegexOptions.CultureInvariant);

    [Fact]
    public async Task BatchRunsFourStagesAndCountsFailures()
    {
        using var temp = new TempDirectory();
        _ = OutputTestSupport.CreateJpeg(temp.PathOf("good1.jpg"));
        _ = OutputTestSupport.CreateJpeg(temp.PathOf("good2.jpg"));
        _ = temp.CreateTextFile("bad.jpg", "not an image");
        var progress = new RecordingProgressUi();

        var result = await CliTestHost.RunAsync(["convert", "-p", temp.Root], progressUi: progress);

        Assert.Equal(1, result.ExitCode);
        Assert.Collection(
            progress.Stages,
            stage =>
            {
                Assert.Equal("Scanning", stage.Description);
                Assert.Null(stage.Total);
                Assert.Equal(0, stage.Advances);
            },
            stage =>
            {
                Assert.Equal("Inspecting", stage.Description);
                Assert.Equal(3, stage.Total);
                Assert.Equal(3, stage.Advances);
            },
            stage =>
            {
                Assert.Equal("Processing", stage.Description);
                Assert.Equal(2, stage.Total);
                Assert.Equal(2, stage.Advances);
            },
            stage =>
            {
                Assert.Equal("Committing", stage.Description);
                Assert.Equal(2, stage.Total);
                Assert.Equal(2, stage.Advances);
            });
        Assert.All(progress.Stages, stage => Assert.True(stage.Completed));
    }

    [Fact]
    public async Task ScanRunsWalkSpinnerAndReadabilityProgress()
    {
        using var temp = new TempDirectory();
        _ = temp.CreateTextFile("a.jpg", "readable");
        _ = temp.CreateTextFile("b.png", "readable");
        var progress = new RecordingProgressUi();

        var result = await CliTestHost.RunAsync(["scan", "-p", temp.Root], progressUi: progress);

        Assert.Equal(0, result.ExitCode);
        Assert.Collection(
            progress.Stages,
            stage =>
            {
                Assert.Equal("Scanning", stage.Description);
                Assert.Null(stage.Total);
                Assert.Equal(0, stage.Advances);
            },
            stage =>
            {
                Assert.Equal("Checking files", stage.Description);
                Assert.Equal(2, stage.Total);
                Assert.Equal(2, stage.Advances);
            });
        Assert.All(progress.Stages, stage => Assert.True(stage.Completed));
    }

    [Fact]
    public async Task QuietAndVerboseDisableProgressForEveryCommand()
    {
        foreach (string command in new[] { "webp", "convert", "setppi", "scan" })
        {
            using var temp = new TempDirectory();
            _ = temp.CreateTextFile(command == "webp" ? "a.webp" : "a.jpg", "not an image");
            foreach (string option in new[] { "--quiet", "--verbose" })
            {
                var progress = new RecordingProgressUi();
                _ = await CliTestHost.RunAsync([command, "-p", temp.Root, option], progressUi: progress);
                Assert.Empty(progress.Stages);
            }
        }
    }

    [Fact]
    public void CapabilityFactoryRequiresTerminalAndColor()
    {
        using var writer = new StringWriter();

        var defaultConsole = ConsoleOutputFactory.Create(writer, useColor: true);
        var interactiveConsole = ConsoleOutputFactory.Create(writer, useColor: true, interactive: true);

        Assert.False(defaultConsole.Profile.Capabilities.Interactive);
        Assert.True(interactiveConsole.Profile.Capabilities.Interactive);
        Assert.False(ProgressUiFactory.CreateForStdout(writer, isTerminal: false, useColor: true, 80).IsEnabled);
        Assert.False(ProgressUiFactory.CreateForStdout(writer, isTerminal: true, useColor: false, 80).IsEnabled);
        Assert.True(ProgressUiFactory.CreateForStdout(writer, isTerminal: true, useColor: true, 80).IsEnabled);
    }

    [Fact]
    public async Task NonInteractiveOrNoColorProgressWritesNothing()
    {
        using var noColorWriter = new StringWriter();
        var noColorUi = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(noColorWriter, useColor: false, 80));
        Assert.False(noColorUi.IsEnabled);
        int noColorResult = await noColorUi.RunAsync("Inspecting", 2, handle =>
        {
            handle.Advance();
            return Task.FromResult(5);
        });
        Assert.Equal(5, noColorResult);
        Assert.Equal(string.Empty, noColorWriter.ToString());

        using var nonInteractiveWriter = new StringWriter();
        var nonInteractiveUi = new SpectreProgressUi(ConsoleOutputFactory.Create(nonInteractiveWriter, useColor: true));
        Assert.False(nonInteractiveUi.IsEnabled);
        int nonInteractiveResult = await nonInteractiveUi.RunAsync("Inspecting", 2, handle =>
        {
            handle.Advance();
            return Task.FromResult(6);
        });
        Assert.Equal(6, nonInteractiveResult);
        Assert.Equal(string.Empty, nonInteractiveWriter.ToString());
    }

    [Fact]
    public async Task SpectreProgressRendersStandardColorsAndRestoresCursor()
    {
        using var writer = new StringWriter();
        var ui = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(writer, useColor: true, 80));

        int result = await ui.RunAsync("Inspecting", 2, async handle =>
        {
            handle.Advance();
            await Task.Delay(220);
            handle.Advance();
            return 7;
        });

        string raw = writer.ToString();
        Assert.Equal(7, result);
        Assert.Contains("Inspecting", raw, StringComparison.Ordinal);
        Assert.Contains("\u001b[", raw, StringComparison.Ordinal);
        Assert.Contains("\u001b[?25l", raw, StringComparison.Ordinal);
        Assert.EndsWith("\u001b[?25h", raw.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;5;", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;2;", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IndeterminateStageShowsNoFakePercentage()
    {
        using var writer = new StringWriter();
        var ui = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(writer, useColor: true, 80));

        int result = await ui.RunAsync("Scanning", null, async _ =>
        {
            await Task.Delay(220);
            return 9;
        });

        string raw = writer.ToString();
        Assert.Equal(9, result);
        Assert.Contains("Scanning", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("%", raw, StringComparison.Ordinal);
        Assert.EndsWith("\u001b[?25h", raw.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IncompleteStageDoesNotShowFakeCompletion()
    {
        using var writer = new StringWriter();
        var ui = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(writer, useColor: true, 80));

        bool result = await ui.RunAsync("Committing", 2, async _ =>
        {
            await Task.Delay(180);
            return true;
        });

        Assert.True(result);
        Assert.DoesNotContain("100%", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpectreProgressPropagatesCancellationAfterCleaningUp()
    {
        using var writer = new StringWriter();
        var ui = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(writer, useColor: true, 80));

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => ui.RunAsync<int>("Processing", 2, async handle =>
        {
            handle.Advance();
            await Task.Delay(160);
            throw new OperationCanceledException();
        }));

        string raw = writer.ToString();
        Assert.Contains("Processing", raw, StringComparison.Ordinal);
        Assert.Contains("\u001b[?25l", raw, StringComparison.Ordinal);
        Assert.EndsWith("\u001b[?25h", raw.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerboseEventsAreRealtimeAndNotDuplicated()
    {
        using var temp = new TempDirectory();
        string good1 = OutputTestSupport.CreateJpeg(temp.PathOf("good1.jpg"));
        string good2 = OutputTestSupport.CreateJpeg(temp.PathOf("good2.jpg"));
        string badHeader = temp.CreateTextFile("bad-header.jpg", "not an image");
        string badDecode = temp.PathOf("bad-decode.jpg");
        OutputTestSupport.WriteCraftedJpeg(badDecode, 16, 16);
        var console = new TestConsole();
        var progress = new RecordingProgressUi();

        int exitCode = await RanaImageTool.RanaImageApplication.RunAsync(
            ["convert", "-p", temp.Root, "--verbose"],
            console,
            progressUi: progress);

        Assert.Equal(1, exitCode);
        Assert.Empty(progress.Stages);
        var events = console.Events;
        int EventIndex(string stream, Func<string, bool> predicate) =>
            events.ToList().FindIndex(item => item.Stream == stream && predicate(item.Text));
        int inspected = EventIndex("out", text => text.StartsWith("[INFO] Inspected", StringComparison.Ordinal));
        int processed = EventIndex("out", text => text.StartsWith("[INFO] Processed", StringComparison.Ordinal));
        int partial = EventIndex("err", text => text.StartsWith("[PARTIAL]", StringComparison.Ordinal));

        Assert.True(inspected >= 0 && processed > inspected && partial > processed);
        Assert.DoesNotContain(events, item => item.Text.StartsWith($"{badHeader}: start", StringComparison.Ordinal));
        int headerFailed = EventIndex("err", text => text.StartsWith($"{badHeader}: failed:", StringComparison.Ordinal));
        Assert.InRange(headerFailed, 0, inspected - 1);
        Assert.True(EventIndex("err", text => text.StartsWith($"{badDecode} -> ", StringComparison.Ordinal) && text.Contains(": failed:", StringComparison.Ordinal)) < processed);
        Assert.True(EventIndex("err", text => text == $"{badDecode}: start") > inspected);
        Assert.True(EventIndex("err", text => text == $"{badDecode}: start") < EventIndex("err", text => text.StartsWith($"{badDecode} -> ", StringComparison.Ordinal) && text.Contains(": failed:", StringComparison.Ordinal)));

        foreach (string good in new[] { good1, good2 })
        {
            int start = EventIndex("err", text => text == $"{good}: start");
            string target = Path.ChangeExtension(good, ".png");
            int ok = EventIndex("err", text => text == $"{target}: ok");
            Assert.InRange(start, inspected + 1, processed - 1);
            Assert.InRange(ok, processed + 1, partial - 1);
            Assert.Equal(1, events.Count(item => item.Text == $"{good}: start"));
            Assert.Equal(1, events.Count(item => item.Text == $"{target}: ok"));
        }

        Assert.Equal(1, events.Count(item => item.Text.StartsWith($"{badHeader}: failed:", StringComparison.Ordinal)));
        Assert.Equal(1, events.Count(item => item.Text.StartsWith($"{badDecode} -> ", StringComparison.Ordinal) && item.Text.Contains(": failed:", StringComparison.Ordinal)));
        Assert.Contains($"[ERROR] {badHeader}: Input could not be read", console.StdErr, StringComparison.Ordinal);
        Assert.Contains($"[ERROR] {badDecode} -> ", console.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnabledFakeProgressDoesNotChangeStableOutput()
    {
        using var withProgressDir = new TempDirectory();
        using var withoutProgressDir = new TempDirectory();
        foreach (var temp in new[] { withProgressDir, withoutProgressDir })
        {
            _ = OutputTestSupport.CreateJpeg(temp.PathOf("a.jpg"));
            _ = OutputTestSupport.CreateJpeg(temp.PathOf("b.jpg"));
            _ = temp.CreateTextFile("bad.jpg", "not an image");
        }

        var progress = new RecordingProgressUi();
        var withProgress = await CliTestHost.RunAsync(["convert", "-p", withProgressDir.Root], progressUi: progress);
        var withoutProgress = await CliTestHost.RunAsync(["convert", "-p", withoutProgressDir.Root]);

        Assert.NotEmpty(progress.Stages);
        Assert.Equal(withoutProgress.ExitCode, withProgress.ExitCode);
        Assert.Equal(
            Normalize(withoutProgress.StdOut, withoutProgressDir.Root),
            Normalize(withProgress.StdOut, withProgressDir.Root));
        Assert.Equal(
            Normalize(withoutProgress.StdErr, withoutProgressDir.Root),
            Normalize(withProgress.StdErr, withProgressDir.Root));
    }

    [Fact]
    public async Task TransactionCommitCallbackRunsOncePerItemAndIsolationKeepsCommit()
    {
        using var temp = new TempDirectory();
        string source1 = temp.CreateTextFile("a.jpg", "source a");
        string source2 = temp.CreateTextFile("b.jpg", "source b");
        var planner = new OutputPlanner();
        var plan = planner.Plan(
            [new PlanningInput(source1, ".png", false), new PlanningInput(source2, ".png", false)],
            [source1, source2]);
        Assert.False(plan.HasConflicts);
        await using IOutputTransaction transaction = new OutputTransaction(planner);
        var slot1 = await StageAsync(transaction, source1, plan.Entries.Single(entry => entry.SourcePath == source1), 0, "output a");
        var slot2 = await StageAsync(transaction, source2, plan.Entries.Single(entry => entry.SourcePath == source2), 1, "output b");
        var callbacks = new List<CommitItemResult>();

        var result = await transaction.CommitAsync([slot1, slot2], [source1, source2], item =>
        {
            lock (callbacks)
                callbacks.Add(item);
            throw new InvalidOperationException("callback must not affect the transaction");
        });

        Assert.Equal(2, callbacks.Count);
        Assert.All(callbacks, item => Assert.True(item.Committed));
        Assert.Equal(2, result.CommittedPaths.Count);
        Assert.Empty(result.FailedItems);
        Assert.False(result.EnvironmentFailure);
        Assert.Equal("output a", File.ReadAllText(temp.PathOf("a.png")));
        Assert.Equal("output b", File.ReadAllText(temp.PathOf("b.png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task TransactionCommitCallbackReportsRolledBackItems()
    {
        using var temp = new TempDirectory();
        string source1 = temp.CreateTextFile("a.jpg", "source a");
        string source2 = temp.CreateTextFile("b.jpg", "source b");
        var planner = new OutputPlanner();
        var plan = planner.Plan(
            [new PlanningInput(source1, ".png", false), new PlanningInput(source2, ".png", false)],
            [source1, source2]);
        var observer = new CheckpointObserver((stage, _) =>
        {
            if (stage == "item.stage-move.before")
                throw new IOException("injected commit failure");
        });
        await using IOutputTransaction transaction = new OutputTransaction(planner, observer);
        var slot1 = await StageAsync(transaction, source1, plan.Entries.Single(entry => entry.SourcePath == source1), 0, "output a");
        var slot2 = await StageAsync(transaction, source2, plan.Entries.Single(entry => entry.SourcePath == source2), 1, "output b");
        var callbacks = new List<CommitItemResult>();

        var result = await transaction.CommitAsync([slot1, slot2], [source1, source2], item =>
        {
            lock (callbacks)
                callbacks.Add(item);
        });

        Assert.Equal(2, callbacks.Count);
        Assert.All(callbacks, item => Assert.False(item.Committed));
        Assert.All(callbacks, item => Assert.NotNull(item.Reason));
        Assert.Equal(2, result.FailedItems.Count);
        Assert.True(File.Exists(source1));
        Assert.True(File.Exists(source2));
        Assert.False(File.Exists(temp.PathOf("a.png")));
        Assert.False(File.Exists(temp.PathOf("b.png")));
        OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
    }

    [Fact]
    public async Task RealProgressOverlaysStableScanLogsAndTable()
    {
        using var temp = new TempDirectory();
        using var writer = new StringWriter();
        var console = new AppConsole(
            ConsoleOutputFactory.Create(writer, useColor: true, interactive: true),
            ConsoleOutputFactory.Create(writer, useColor: false),
            outputIsTerminal: true,
            outputUsesColor: true,
            errorUsesColor: false);
        var progressUi = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(writer, useColor: true, 80));
        var walker = new DelayingWalker(new FileTreeWalker(), 180);

        int exitCode = await RanaImageTool.RanaImageApplication.RunAsync(
            ["scan", "-p", temp.Root],
            console,
            configureServices: services => services.AddSingleton<IFileTreeWalker>(walker),
            progressUi: progressUi);

        string raw = writer.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("Scanning", raw, StringComparison.Ordinal);
        Assert.Contains("\u001b[?25l", raw, StringComparison.Ordinal);
        string stable = StripAnsi(raw);
        int scanStart = stable.IndexOf("[INFO] Scanning:", StringComparison.Ordinal);
        int scanComplete = stable.IndexOf("[INFO] Scan complete: 0 matching file(s)", StringComparison.Ordinal);
        int table = stable.IndexOf("Format", scanComplete, StringComparison.Ordinal);
        Assert.True(scanStart >= 0 && scanComplete > scanStart && table > scanComplete);
        Assert.DoesNotContain("\u001b[38;5;", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;2;", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RealProgressCleansUpBeforeCancellationMessage()
    {
        using var temp = new TempDirectory();
        using var writer = new StringWriter();
        var console = new AppConsole(
            ConsoleOutputFactory.Create(writer, useColor: true, interactive: true),
            ConsoleOutputFactory.Create(writer, useColor: false),
            outputIsTerminal: true,
            outputUsesColor: true,
            errorUsesColor: false);
        var progressUi = new SpectreProgressUi(ConsoleOutputFactory.CreateProgress(writer, useColor: true, 80));
        var walker = new DelayingWalker(new FileTreeWalker(), 400);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));

        int exitCode = await RanaImageTool.RanaImageApplication.RunAsync(
            ["scan", "-p", temp.Root],
            console,
            cancellation.Token,
            services => services.AddSingleton<IFileTreeWalker>(walker),
            progressUi);

        string raw = writer.ToString();
        int cancelled = raw.IndexOf("[CANCELLED] Operation cancelled.", StringComparison.Ordinal);
        int cursorRestored = raw.LastIndexOf("\u001b[?25h", StringComparison.Ordinal);
        Assert.Equal(130, exitCode);
        Assert.True(cancelled >= 0);
        Assert.InRange(cursorRestored, 0, cancelled - 1);
        Assert.Equal(-1, raw.IndexOf("\u001b[?25l", cancelled, StringComparison.Ordinal));
    }

    private static async Task<StageSlot> StageAsync(
        IOutputTransaction transaction,
        string source,
        OutputPlanEntry entry,
        int index,
        string content)
    {
        var slot = await transaction.CreateStageAsync(index, source, entry, CancellationToken.None);
        await slot.Stream.WriteAsync(Encoding.UTF8.GetBytes(content));
        await slot.Stream.FlushAsync();
        slot.Stream.Flush(flushToDisk: true);
        await slot.Stream.DisposeAsync();
        return slot;
    }

    private static string Normalize(string text, string root)
    {
        string normalized = text.Replace(root, "<root>", StringComparison.Ordinal);
        return ElapsedTime.Replace(normalized, "in <time>s.");
    }

    private static string StripAnsi(string text)
        => Regex.Replace(text, "\\x1B\\[[0-?]*[ -/]*[@-~]", string.Empty, RegexOptions.CultureInvariant);

    private sealed class DelayingWalker(IFileTreeWalker inner, int delayMilliseconds) : IFileTreeWalker
    {
        public async Task<TraversalResult> WalkAsync(
            string rootPath,
            IReadOnlySet<string> extensions,
            bool includeHidden,
            CancellationToken cancellationToken)
        {
            await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
            return await inner.WalkAsync(rootPath, extensions, includeHidden, cancellationToken).ConfigureAwait(false);
        }
    }
}
