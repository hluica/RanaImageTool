using System.Collections.Concurrent;
using System.Diagnostics;

using Microsoft.IO;

using RanaImageTool.Imaging;
using RanaImageTool.Models;
using RanaImageTool.Output;
using RanaImageTool.Scanning;

namespace RanaImageTool.Services;

public sealed class BatchProcessor(
    IImageProcessor imageProcessor,
    IOutputPlanner outputPlanner,
    IOutputTransactionFactory transactionFactory,
    IFileTreeWalker walker,
    IOperationObserver observer,
    IAppConsole console,
    RecyclableMemoryStreamManager streamManager)
{
    private const long ExtraBilledBytes = 4L * 1024 * 1024;
    private readonly IImageProcessor _imageProcessor = imageProcessor;
    private readonly IOutputPlanner _outputPlanner = outputPlanner;
    private readonly IOutputTransactionFactory _transactionFactory = transactionFactory;
    private readonly IFileTreeWalker _walker = walker;
    private readonly IOperationObserver _observer = observer;
    private readonly IAppConsole _console = console;
    private readonly RecyclableMemoryStreamManager _streamManager = streamManager;

    private sealed record PreparedCandidate(int Index, ImageHeader Header, OutputPlanEntry Plan, long BilledBytes);

    public async Task<BatchSummary> ExecuteAsync(BatchOptions options, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var summary = new BatchSummary
        {
            Kind = options.Kind,
            MemoryBudgetBytes = checked((long)options.MemoryBudgetMiB * 1024L * 1024L),
        };
        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        var budget = new MemoryBudget(summary.MemoryBudgetBytes);
        var failures = new ConcurrentBag<BatchFailure>();
        var envFailures = new ConcurrentBag<BatchFailure>();

        string root;
        try
        {
            root = Path.GetFullPath(options.RootPath.Length == 0 ? Directory.GetCurrentDirectory() : options.RootPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            summary.EnvironmentFailure = true;
            failures.Add(new BatchFailure(options.RootPath, null, $"Invalid root path: {ex.Message}", true, ex));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (!options.Quiet)
            _console.WriteOut($"[INFO] Scanning: {ConsoleText.DisplayPath(root)}");

        IReadOnlySet<string> extensions = options.Kind switch
        {
            CommandKind.Webp => SupportedExtensions.Webp,
            CommandKind.Convert => SupportedExtensions.Convert,
            CommandKind.SetPpi => SupportedExtensions.SetPpi,
            _ => SupportedExtensions.SetPpi,
        };

        TraversalResult traversal;
        try
        {
            traversal = await _walker.WalkAsync(root, extensions, options.IncludeHidden, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }
        catch (Exception ex)
        {
            summary.EnvironmentFailure = true;
            failures.Add(new BatchFailure(root, null, $"Failed to scan the root directory: {ex.Message}", true, ex));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        summary.Skips.Add(traversal.Skips);
        summary.StaleTransactionDirectories.AddRange(traversal.StaleTransactionDirectories);
        foreach (string directory in traversal.UnreadableDirectories)
            failures.Add(new BatchFailure(directory, null, "Directory is not readable.", false));

        if (!options.Quiet)
            _console.WriteOut($"[INFO] Scan complete: {traversal.Files.Count} file(s), {traversal.UnreadableDirectories.Count} unreadable directory(ies).");

        if (!options.Quiet
            && (traversal.Skips.HiddenFiles + traversal.Skips.HiddenDirectories + traversal.Skips.SymbolicLinks) > 0)
        {
            _console.WriteErr($"[WARNING] Skipped {traversal.Skips.HiddenFiles} hidden file(s), {traversal.Skips.HiddenDirectories} hidden directory(ies), and {traversal.Skips.SymbolicLinks} symbolic link(s)/junction(s).");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (traversal.RootError is not null)
        {
            summary.EnvironmentFailure = true;
            failures.Add(new BatchFailure(root, null, traversal.RootError, true));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (traversal.StaleTransactionDirectories.Count > 0)
        {
            summary.EnvironmentFailure = true;
            foreach (string directory in traversal.StaleTransactionDirectories)
                failures.Add(new BatchFailure(directory, null, "Leftover transaction directory requires manual recovery or removal before processing.", true));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        var files = traversal.Files
            .Select(file => Path.GetFullPath(file.FullPath))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        summary.CandidateCount = files.Count;
        var allSourcePaths = files.ToList();
        if (files.Count == 0)
        {
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        var validHeaders = new List<(int Index, ImageHeader Header, string SourcePath, string TargetExtension, bool AllowInPlace)>();
        var planningInputs = new List<PlanningInput>();

        for (int index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = files[index];
            if (options.Verbose)
                _console.WriteErr($"[VERBOSE] start: {ConsoleText.DisplayPath(source)}");

            ImageHeader header;
            try
            {
                _observer.Checkpoint("header", source);
                header = await _imageProcessor.ReadHeaderAsync(source, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                summary.Cancelled = true;
                FinalizeSummary(summary, failures, envFailures, budget, options);
                Report(summary, options, stopwatch.Elapsed);
                return summary;
            }
            catch (Exception ex)
            {
                failures.Add(new BatchFailure(source, null, $"Input could not be read: {ex.Message}", false, ex));
                continue;
            }

            if (!_imageProcessor.IsFormatAllowed(options.Kind, header.Format))
            {
                failures.Add(new BatchFailure(
                    source,
                    null,
                    $"Input content is {SupportedExtensions.DisplayFormat(ToExtension(header.Format))}, which is not allowed for this command.",
                    false));
                continue;
            }

            string targetExtension = _imageProcessor.ResolveTargetExtension(options.Kind, header.Format, Path.GetExtension(source));
            bool allowInPlace = options.Kind == CommandKind.SetPpi
                && string.Equals(Path.GetExtension(source), targetExtension, StringComparison.OrdinalIgnoreCase);
            validHeaders.Add((index, header, source, targetExtension, allowInPlace));
            planningInputs.Add(new PlanningInput(source, targetExtension, allowInPlace));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (validHeaders.Count == 0)
        {
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        OutputPlan plan;
        try
        {
            plan = _outputPlanner.Plan(planningInputs, allSourcePaths, options.ConflictPolicy);
        }
        catch (Exception ex)
        {
            summary.EnvironmentFailure = true;
            failures.Add(new BatchFailure(root, null, $"Failed to plan outputs: {ex.Message}", true, ex));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (plan.HasConflicts)
        {
            summary.EnvironmentFailure = true;
            foreach (ConflictInfo conflict in plan.Conflicts)
            {
                summary.Conflicts.Add(conflict);
                failures.Add(new BatchFailure(conflict.SourcePath, conflict.TargetPath, conflict.Reason, true));
            }

            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        var planBySource = new Dictionary<string, OutputPlanEntry>(StringComparer.Ordinal);
        foreach (OutputPlanEntry entry in plan.Entries)
            planBySource[entry.SourcePath] = entry;

        var prepared = new List<PreparedCandidate>();
        foreach (var valid in validHeaders)
        {
            if (!planBySource.TryGetValue(valid.SourcePath, out OutputPlanEntry? entry))
            {
                failures.Add(new BatchFailure(valid.SourcePath, null, "Output planner did not return a target for this input.", true));
                summary.EnvironmentFailure = true;
                continue;
            }

            long billed;
            try
            {
                billed = checked(valid.Header.FileLength + (32L * valid.Header.Width * valid.Header.Height) + ExtraBilledBytes);
            }
            catch (OverflowException)
            {
                failures.Add(new BatchFailure(valid.SourcePath, entry.TargetPath, "Image dimensions overflow the memory estimate.", false));
                continue;
            }

            prepared.Add(new PreparedCandidate(valid.Index, valid.Header, entry, billed));
        }

        if (!options.Quiet)
            _console.WriteOut($"[INFO] Inspected {files.Count} candidate(s): {prepared.Count} ready, {failures.Count} failed before processing.");

        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (prepared.Count == 0)
        {
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        var staged = new ConcurrentDictionary<int, StageSlot>();
        var workerCount = Math.Max(1, Environment.ProcessorCount - 1);
        await using IOutputTransaction transaction = _transactionFactory.Create();
        try
        {
            await Parallel.ForEachAsync(
                prepared,
                new ParallelOptions { MaxDegreeOfParallelism = workerCount, CancellationToken = cancellationToken },
                async (candidate, token) =>
                {
                    await ProcessCandidateAsync(candidate, options, budget, allSourcePaths, files, staged, failures, envFailures, transaction, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            CleanupResult abort = await transaction.AbortAsync().ConfigureAwait(false);
            foreach (string failure in abort.Failures)
                envFailures.Add(new BatchFailure(failure, null, "Failed to clean up staged outputs after cancellation.", true));
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }
        catch (Exception ex)
        {
            CleanupResult abort = await transaction.AbortAsync().ConfigureAwait(false);
            foreach (string failure in abort.Failures)
                envFailures.Add(new BatchFailure(failure, null, "Failed to clean up staged outputs after an unexpected processing error.", true));
            envFailures.Add(new BatchFailure(root, null, $"Unexpected processing failure: {ex.Message}", true, ex));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        if (!options.Quiet)
            _console.WriteOut($"[INFO] Processed: {staged.Count} staged, {failures.Count + envFailures.Count} failed.");

        if (cancellationToken.IsCancellationRequested)
        {
            CleanupResult abort = await transaction.AbortAsync().ConfigureAwait(false);
            foreach (string failure in abort.Failures)
                envFailures.Add(new BatchFailure(failure, null, "Failed to clean up staged outputs after cancellation.", true));
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        var successfulSlots = staged.Values.OrderBy(slot => slot.Index).ToList();
        if (successfulSlots.Count == 0)
        {
            CleanupResult abort = await transaction.AbortAsync().ConfigureAwait(false);
            foreach (string failure in abort.Failures)
                envFailures.Add(new BatchFailure(failure, null, "Failed to clean up staged outputs.", true));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        try
        {
            _observer.Checkpoint("before-commit", null);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            CleanupResult abort = await transaction.AbortAsync().ConfigureAwait(false);
            foreach (string failure in abort.Failures)
                envFailures.Add(new BatchFailure(failure, null, "Failed to clean up staged outputs after cancellation.", true));
            summary.Cancelled = true;
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        CommitResult commit;
        try
        {
            commit = await transaction.CommitAsync(successfulSlots, allSourcePaths, options.ConflictPolicy).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            summary.EnvironmentFailure = true;
            failures.Add(new BatchFailure(root, null, $"Commit failed: {ex.Message}", true, ex));
            FinalizeSummary(summary, failures, envFailures, budget, options);
            Report(summary, options, stopwatch.Elapsed);
            return summary;
        }

        foreach (OutputPlanEntry entry in commit.FinalEntries)
        {
            if (commit.CommittedPaths.Contains(entry.TargetPath, StringComparer.Ordinal))
                summary.CommittedPaths.Add(entry.TargetPath);
        }

        foreach (string path in commit.CommittedPaths)
        {
            if (!summary.CommittedPaths.Contains(path, StringComparer.Ordinal))
                summary.CommittedPaths.Add(path);
        }

        summary.CommittedCount = summary.CommittedPaths.Count;
        foreach (CommitFailure failure in commit.FailedItems)
        {
            failures.Add(new BatchFailure(failure.SourcePath, failure.TargetPath, failure.Reason, true, failure.Exception));
            summary.EnvironmentFailure = true;
        }

        foreach (ConflictInfo conflict in commit.Conflicts)
        {
            summary.Conflicts.Add(conflict);
            failures.Add(new BatchFailure(conflict.SourcePath, conflict.TargetPath, conflict.Reason, true));
            summary.EnvironmentFailure = true;
        }

        foreach (string cleanup in commit.CleanupFailures)
        {
            failures.Add(new BatchFailure(cleanup, null, "Transaction cleanup failed; manual recovery may be required.", true));
            summary.EnvironmentFailure = true;
        }

        if (commit.EnvironmentFailure || commit.CleanupFailures.Count > 0 || commit.FailedItems.Count > 0 || commit.Conflicts.Count > 0)
            summary.EnvironmentFailure = true;

        FinalizeSummary(summary, failures, envFailures, budget, options);
        Report(summary, options, stopwatch.Elapsed);
        return summary;
    }

    private async Task ProcessCandidateAsync(
        PreparedCandidate candidate,
        BatchOptions options,
        MemoryBudget budget,
        IReadOnlyList<string> allSourcePaths,
        IReadOnlyList<string> files,
        ConcurrentDictionary<int, StageSlot> staged,
        ConcurrentBag<BatchFailure> failures,
        ConcurrentBag<BatchFailure> envFailures,
        IOutputTransaction transaction,
        CancellationToken cancellationToken)
    {
        string source = candidate.Header.SourcePath;
        if (candidate.BilledBytes > budget.CapacityBytes)
        {
            failures.Add(new BatchFailure(
                source,
                candidate.Plan.TargetPath,
                $"Image memory estimate {candidate.BilledBytes} bytes exceeds memory budget {budget.CapacityBytes} bytes for {ConsoleText.DisplayPath(source)}.",
                false));
            return;
        }

        StageSlot? slot = null;
        FileStream? stageStream = null;
        try
        {
            using MemoryBudget.Lease lease = await budget.AcquireAsync(candidate.BilledBytes, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            _observer.Checkpoint("budget-acquired", source);

            if (candidate.Header.FileLength > int.MaxValue)
            {
                failures.Add(new BatchFailure(source, candidate.Plan.TargetPath, "Source file is too large for the in-memory reader.", false));
                return;
            }

            using RecyclableMemoryStream input = _streamManager.GetStream("input", (int)candidate.Header.FileLength);
            ValidatedImage validated;
            try
            {
                await using (var file = new FileStream(
                    source,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await file.CopyToAsync(input, cancellationToken).ConfigureAwait(false);
                }

                if (input.Length != candidate.Header.FileLength)
                    throw new ImageValidationException("Source file changed while it was being read.");
                _observer.Checkpoint("read", source);
                input.Position = 0;
                validated = await _imageProcessor.ValidateInputAsync(input, candidate.Header, options.Kind, cancellationToken).ConfigureAwait(false);
                _observer.Checkpoint("decode", source);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ImageValidationException ex)
            {
                failures.Add(new BatchFailure(source, candidate.Plan.TargetPath, ex.Message, false, ex));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new BatchFailure(source, candidate.Plan.TargetPath, $"Input could not be read: {ex.Message}", false, ex));
                return;
            }

            int targetPpi = options.Kind == CommandKind.SetPpi
                ? (options.FixedPpi ?? _imageProcessor.ComputeLinearPpi(validated))
                : 0;

            cancellationToken.ThrowIfCancellationRequested();
            _observer.Checkpoint("before-stage", source);
            try
            {
                slot = await transaction.CreateStageAsync(candidate.Index, source, candidate.Plan, cancellationToken).ConfigureAwait(false);
                stageStream = slot.Stream;
                input.Position = 0;
                try
                {
                    if (options.Kind == CommandKind.SetPpi)
                        await _imageProcessor.WriteSetPpiAsync(input, validated, targetPpi, stageStream, cancellationToken).ConfigureAwait(false);
                    else
                        await _imageProcessor.WriteConvertedPngAsync(input, validated, stageStream, cancellationToken).ConfigureAwait(false);
                }
                catch (ImageValidationException ex)
                {
                    failures.Add(new BatchFailure(source, candidate.Plan.TargetPath, ex.Message, false, ex));
                    return;
                }

                await stageStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stageStream.Flush(flushToDisk: true);
                await stageStream.DisposeAsync().ConfigureAwait(false);
                stageStream = null;
                _observer.Checkpoint("staged-file-flushed", source);

                ImageFormatKind expectedFormat = options.Kind == CommandKind.SetPpi
                    ? candidate.Header.Format
                    : ImageFormatKind.Png;
                await using (var verification = new FileStream(
                    slot.StageFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await _imageProcessor.ValidateOutputAsync(verification, expectedFormat, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                _observer.Checkpoint("staged", source);
                staged[candidate.Index] = slot;
                slot = null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                envFailures.Add(new BatchFailure(source, candidate.Plan.TargetPath, $"Output staging or validation failed: {ex.Message}", true, ex));
            }
        }
        finally
        {
            if (stageStream is not null)
            {
                try { await stageStream.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            if (slot is not null)
            {
                try
                {
                    await transaction.DiscardStageAsync(slot, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    envFailures.Add(new BatchFailure(source, candidate.Plan.TargetPath, $"Failed to discard a failed stage: {ex.Message}", true, ex));
                }
            }
        }
    }

    private static string ToExtension(ImageFormatKind format) => format switch
    {
        ImageFormatKind.Jpeg => ".jpg",
        ImageFormatKind.Png => ".png",
        _ => ".webp",
    };

    private static void FinalizeSummary(
        BatchSummary summary,
        ConcurrentBag<BatchFailure> failures,
        ConcurrentBag<BatchFailure> envFailures,
        MemoryBudget budget,
        BatchOptions options)
    {
        summary.PeakBilledBytes = budget.PeakBytes;
        if (!envFailures.IsEmpty)
            summary.EnvironmentFailure = true;
        var all = failures.Concat(envFailures)
            .OrderBy(failure => failure.SourcePath, StringComparer.Ordinal)
            .ThenBy(failure => failure.TargetPath ?? string.Empty, StringComparer.Ordinal)
            .ToList();
        summary.Failures.Clear();
        summary.Failures.AddRange(all);
    }

    private void Report(BatchSummary summary, BatchOptions options, TimeSpan elapsed)
    {
        bool verbose = options.Verbose && !options.Quiet;
        if (summary.Cancelled)
        {
            _console.WriteErr("[CANCELLED] Operation cancelled before commit; staged changes were discarded.");
            if (summary.Failures.Count > 0)
                WriteFailures(summary);
            return;
        }

        if (verbose)
        {
            foreach (string path in summary.CommittedPaths)
                _console.WriteErr($"[VERBOSE] ok: {ConsoleText.DisplayPath(path)}");
            foreach (BatchFailure failure in summary.Failures)
            {
                string target = failure.TargetPath is null ? string.Empty : $" -> {ConsoleText.DisplayPath(failure.TargetPath)}";
                _console.WriteErr($"[VERBOSE] failed: {ConsoleText.DisplayPath(failure.SourcePath)}{target}: {ConsoleText.DisplayPath(failure.Reason)}");
                if (failure.Exception is not null && ShouldPrintStack(failure.Exception))
                    _console.WriteErrRaw(failure.Exception.ToString() + Environment.NewLine);
            }
        }

        if (summary.ExitCode == 0 && summary.CommittedCount > 0)
        {
            if (!options.Quiet)
                _console.WriteOut($"[SUCCESS] Committed {summary.CommittedCount} file(s) in {elapsed.TotalSeconds:0.00}s.");
            return;
        }

        if (summary.ExitCode == 1 && summary.CommittedCount > 0)
        {
            bool hasCandidateFailure = summary.Failures.Any(failure => !failure.IsEnvironmentFailure);
            string prefix = hasCandidateFailure ? "[PARTIAL]" : "[ERROR]";
            _console.WriteErr($"{prefix} Committed {summary.CommittedCount} of {summary.CandidateCount} candidate(s); {summary.Failures.Count} failure(s).");
            foreach (string path in summary.CommittedPaths)
                _console.WriteErr($"{prefix} Committed: {ConsoleText.DisplayPath(path)}");
            WriteFailures(summary);
            return;
        }

        if (summary.ExitCode == 1)
        {
            _console.WriteErr($"[ERROR] Batch failed before any output could be committed; {summary.Failures.Count} failure(s).");
            WriteFailures(summary);
            return;
        }

        if (!options.Quiet)
            _console.WriteErr(summary.CandidateCount == 0
                ? "[WARNING] No matching files were found."
                : "[WARNING] No files were committed.");
        WriteFailures(summary);
    }

    private static bool ShouldPrintStack(Exception exception)
        => exception is not (ImageValidationException or IOException or UnauthorizedAccessException or MemoryBudgetExceededException or OperationCanceledException or ArgumentException);

    private void WriteFailures(BatchSummary summary)
    {
        foreach (ConflictInfo conflict in summary.Conflicts)
            _console.WriteErr($"[CONFLICT] {ConsoleText.DisplayPath(conflict.SourcePath)} -> {ConsoleText.DisplayPath(conflict.TargetPath)}: {ConsoleText.DisplayPath(conflict.Reason)}");

        foreach (BatchFailure failure in summary.Failures)
        {
            string target = failure.TargetPath is null ? string.Empty : $" -> {ConsoleText.DisplayPath(failure.TargetPath)}";
            _console.WriteErr($"[FAILED] {ConsoleText.DisplayPath(failure.SourcePath)}{target}: {ConsoleText.DisplayPath(failure.Reason)}");
        }
    }
}