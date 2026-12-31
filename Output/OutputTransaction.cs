using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using RanaImageTool.Models;
using RanaImageTool.Services;

namespace RanaImageTool.Output;

public sealed class OutputTransactionFactory : IOutputTransactionFactory
{
    private readonly IOutputPlanner _planner;
    private readonly IOperationObserver _observer;

    public OutputTransactionFactory(IOutputPlanner planner)
        : this(planner, NullOperationObserver.Instance)
    {
    }

    public OutputTransactionFactory(IOutputPlanner planner, IOperationObserver observer)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
    }

    public IOutputTransaction Create() => new OutputTransaction(_planner, _observer);
}

public sealed class OutputTransaction : IOutputTransaction
{
    private const int ManifestVersion = 1;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly OutputPath.FileSystemPathComparer PathComparer = OutputPath.FileSystemPathComparer.Instance;

    private readonly IOutputPlanner _planner;
    private readonly IOperationObserver _observer;
    private readonly object _sync = new();
    private readonly Dictionary<string, TransactionDirectory> _directories = new(PathComparer);
    private readonly Dictionary<int, StageSlot> _slots = new();
    private bool _commitStarted;
    private bool _disposed;

    public OutputTransaction(IOutputPlanner planner)
        : this(planner, NullOperationObserver.Instance)
    {
    }

    public OutputTransaction(IOutputPlanner planner, IOperationObserver observer)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
    }

    public Task<StageSlot> CreateStageAsync(
        int index,
        string sourcePath,
        OutputPlanEntry plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string source = OutputPath.Normalize(sourcePath);
        string target = OutputPath.Normalize(plan.TargetPath);
        string sourceDirectory = Path.GetDirectoryName(source)
            ?? throw new InvalidOperationException("The source path has no parent directory.");
        string targetDirectory = Path.GetDirectoryName(target)
            ?? throw new InvalidOperationException("The target path has no parent directory.");
        if (!OutputPath.AreSamePath(sourceDirectory, targetDirectory))
            throw new InvalidOperationException("Output must remain in the source file's directory.");

        lock (_sync)
        {
            ThrowIfDisposed();
            if (_commitStarted)
                throw new InvalidOperationException("Cannot create a stage after the commit phase has started.");
            if (_slots.ContainsKey(index))
                throw new InvalidOperationException("A stage with the same index already exists.");

            cancellationToken.ThrowIfCancellationRequested();
            _observer.Checkpoint("stage.create.before", source);
            cancellationToken.ThrowIfCancellationRequested();

            TransactionDirectory directory = GetOrCreateDirectoryLocked(targetDirectory, cancellationToken);
            string stageFile = "stage-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bin";
            string stagePath = Path.Combine(directory.DirectoryPath, stageFile);
            string sourceBackupFile = "source-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bak";
            string targetBackupFile = "target-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bak";
            FileStream? stream = null;
            TransactionItem? item = null;
            bool added = false;

            try
            {
                _observer.Checkpoint("stage.create.file-before", stagePath);
                cancellationToken.ThrowIfCancellationRequested();
                stream = CreatePrivateStageFile(stagePath);
                _observer.Checkpoint("stage.create.file-after", stagePath);
                cancellationToken.ThrowIfCancellationRequested();

                item = new TransactionItem
                {
                    Index = index,
                    SourcePath = source,
                    DesiredTargetPath = OutputPath.Normalize(plan.DesiredTargetPath),
                    TargetPath = target,
                    StageFile = stageFile,
                    SourceBackupFile = sourceBackupFile,
                    TargetBackupFile = targetBackupFile,
                    State = TransactionState.Staged,
                    IsInPlace = plan.IsInPlace,
                    Directory = directory,
                };
                directory.Items.Add(index, item);
                _slots[index] = new StageSlot
                {
                    Index = index,
                    SourcePath = source,
                    Plan = plan,
                    TransactionDirectory = directory.DirectoryPath,
                    StageFilePath = stagePath,
                    Stream = stream,
                };
                added = true;

                WriteManifestLocked(directory);
                _observer.Checkpoint("stage.create.after", stagePath);
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(_slots[index]);
            }
            catch
            {
                if (stream is not null)
                {
                    try { stream.Dispose(); } catch { }
                }

                if (item is not null)
                    directory.Items.Remove(index);
                if (added)
                    _slots.Remove(index);
                TryDeleteRegularFile(stagePath);

                if (directory.Items.Count == 0)
                    TryDeleteEmptyTransactionDirectory(directory);
                else
                {
                    try { WriteManifestLocked(directory); } catch { }
                }

                if (directory.Items.Count == 0 && !Directory.Exists(directory.DirectoryPath))
                    _directories.Remove(directory.TargetDirectory);
                throw;
            }
        }
    }

    public Task DiscardStageAsync(StageSlot slot, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_commitStarted)
                throw new InvalidOperationException("Cannot discard a stage after the commit phase has started.");
            if (!_slots.TryGetValue(slot.Index, out StageSlot? tracked) || !ReferenceEquals(tracked, slot))
                throw new InvalidOperationException("The stage is not owned by this transaction.");

            try { slot.Stream?.Dispose(); } catch { }
            _observer.Checkpoint("stage.discard.before", slot.StageFilePath);

            TransactionDirectory? directory = _directories.Values.FirstOrDefault(d =>
                string.Equals(d.DirectoryPath, slot.TransactionDirectory, StringComparison.Ordinal));
            if (directory is null || !directory.Items.ContainsKey(slot.Index))
                throw new InvalidOperationException("The stage manifest entry was not found.");

            DeleteRegularFileOrThrow(slot.StageFilePath);
            directory.Items.Remove(slot.Index);
            _slots.Remove(slot.Index);

            if (directory.Items.Count == 0)
            {
                DeleteTransactionDirectoryLocked(directory);
                _directories.Remove(directory.TargetDirectory);
            }
            else
            {
                WriteManifestLocked(directory);
            }
        }

        return Task.CompletedTask;
    }

    public Task<CommitResult> CommitAsync(
        IReadOnlyList<StageSlot> staged,
        IReadOnlyList<string> allSourcePaths,
        ConflictPolicy policy)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_commitStarted)
                throw new InvalidOperationException("The commit phase has already started.");
            _commitStarted = true;

            var result = new CommitResult();
            try
            {
                CloseStageStreams(staged);

                try
                {
                    _observer.Checkpoint("commit.recheck.before", null);
                }
                catch (Exception ex)
                {
                    return Task.FromResult(CompletePreCommitFailureLocked(result, "Commit pre-check failed", ex));
                }

                List<string> sourcePaths = allSourcePaths
                    .Select(OutputPath.Normalize)
                    .Concat(staged.Select(slot => OutputPath.Normalize(slot.SourcePath)))
                    .Distinct(PathComparer)
                    .ToList();

                OutputPlan rechecked;
                List<CommitRecord> records;
                try
                {
                    if (staged.Select(slot => slot.Index).Distinct().Count() != staged.Count ||
                        _slots.Keys.Any(index => staged.All(slot => slot.Index != index)))
                        throw new InvalidOperationException("Not all staged outputs were supplied to commit.");

                    var entries = staged
                        .OrderBy(slot => OutputPath.Normalize(slot.SourcePath), StringComparer.Ordinal)
                        .Select(slot => slot.Plan)
                        .ToList();
                    rechecked = _planner.RecheckForCommit(entries, sourcePaths, policy);
                    if (rechecked.HasConflicts)
                    {
                        result.Conflicts.AddRange(rechecked.Conflicts);
                        result.EnvironmentFailure = true;
                        try { _observer.Checkpoint("commit.recheck.conflict", null); } catch { }
                        CleanupStagedLocked(result.CleanupFailures);
                        return Task.FromResult(result);
                    }

                    if (rechecked.Entries.Count != staged.Count)
                        throw new InvalidOperationException("The commit re-check returned an unexpected entry count.");

                    records = BuildCommitRecordsLocked(staged, rechecked, policy);
                    foreach (TransactionDirectory directory in records.Select(record => record.Item.Directory).Distinct())
                        WriteManifestLocked(directory);
                }
                catch (Exception ex)
                {
                    return Task.FromResult(CompletePreCommitFailureLocked(result, "Commit re-check failed", ex));
                }

                try
                {
                    _observer.Checkpoint("commit.started", null);
                }
                catch (Exception ex)
                {
                    return Task.FromResult(CompletePreCommitFailureLocked(result, "Commit could not start", ex));
                }

                bool stop = false;
                foreach (CommitRecord record in records)
                {
                    if (stop)
                    {
                        result.FailedItems.Add(new CommitFailure(
                            record.Item.SourcePath,
                            record.Entry.TargetPath,
                            "Commit was stopped because an earlier item could not be rolled back safely."));
                        continue;
                    }

                    try
                    {
                        CommitItemLocked(record, policy, result, ref stop);
                    }
                    catch (Exception ex)
                    {
                        // CommitItemLocked handles its own rollback and cleanup. This is a last-resort guard.
                        result.EnvironmentFailure = true;
                        result.FailedItems.Add(new CommitFailure(
                            record.Item.SourcePath,
                            record.Entry.TargetPath,
                            "Unexpected commit failure: " + ex.Message,
                            ex));
                        record.Item.Directory.CleanupFailed = true;
                        stop = true;
                    }
                }

                CleanupFinalDirectoriesLocked(result);
                return Task.FromResult(result);
            }
            finally
            {
                _commitStarted = true;
            }
        }
    }

    public Task<CleanupResult> AbortAsync()
    {
        var result = new CleanupResult();
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_commitStarted)
            {
                result.Failures.Add("Abort is unavailable after the commit phase has started.");
                return Task.FromResult(result);
            }

            try { _observer.Checkpoint("abort.before", null); } catch { }
            CleanupStagedLocked(result.Failures);
        }

        return Task.FromResult(result);
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            _disposed = true;
            foreach (StageSlot slot in _slots.Values)
            {
                try { slot.Stream?.Dispose(); } catch { }
            }
        }

        return ValueTask.CompletedTask;
    }

    private TransactionDirectory GetOrCreateDirectoryLocked(
        string targetDirectory,
        CancellationToken cancellationToken)
    {
        if (_directories.TryGetValue(targetDirectory, out TransactionDirectory? existing))
            return existing;

        if (!Directory.Exists(targetDirectory))
            throw new DirectoryNotFoundException("The target directory does not exist: " + targetDirectory);

        string transactionDirectory = string.Empty;
        bool created = false;
        try
        {
            _observer.Checkpoint("txn.create.before", targetDirectory);
            cancellationToken.ThrowIfCancellationRequested();

            for (int attempt = 0; attempt < 16; attempt++)
            {
                string name = ".rana-image-tool-txn-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                string candidate = Path.Combine(targetDirectory, name);
                if (OutputPath.GetEntryKind(candidate) != EntryKind.Missing)
                    continue;
                Directory.CreateDirectory(candidate);
                transactionDirectory = candidate;
                created = true;
                break;
            }

            if (!created)
                throw new IOException("Could not allocate a transaction directory.");

            ApplyTransactionDirectoryProtection(transactionDirectory);
            var directory = new TransactionDirectory
            {
                TargetDirectory = OutputPath.Normalize(targetDirectory),
                DirectoryPath = transactionDirectory,
                ManifestPath = Path.Combine(transactionDirectory, "manifest.json"),
                TransactionId = Path.GetFileName(transactionDirectory),
            };
            _observer.Checkpoint("txn.create.after", transactionDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            _directories.Add(directory.TargetDirectory, directory);
            return directory;
        }
        catch
        {
            if (created && !string.IsNullOrEmpty(transactionDirectory))
                TryDeleteEmptyDirectory(transactionDirectory);
            throw;
        }
    }

    private List<CommitRecord> BuildCommitRecordsLocked(
        IReadOnlyList<StageSlot> staged,
        OutputPlan rechecked,
        ConflictPolicy policy)
    {
        var entriesBySource = new Dictionary<string, OutputPlanEntry>(PathComparer);
        foreach (OutputPlanEntry entry in rechecked.Entries)
        {
            if (!entriesBySource.TryAdd(entry.SourcePath, entry))
                throw new InvalidOperationException("The commit re-check returned duplicate source entries.");
        }

        var records = new List<CommitRecord>(staged.Count);
        foreach (StageSlot slot in staged)
        {
            string source = OutputPath.Normalize(slot.SourcePath);
            if (!entriesBySource.TryGetValue(source, out OutputPlanEntry? entry))
                throw new InvalidOperationException("The commit re-check did not return an entry for a staged source.");

            TransactionDirectory? directory = _directories.Values.FirstOrDefault(d =>
                string.Equals(d.DirectoryPath, slot.TransactionDirectory, StringComparison.Ordinal));
            if (directory is null || !directory.Items.TryGetValue(slot.Index, out TransactionItem? item))
                throw new InvalidOperationException("The staged entry was not found in the transaction manifest.");

            item.DesiredTargetPath = entry.DesiredTargetPath;
            item.TargetPath = entry.TargetPath;
            item.IsInPlace = entry.IsInPlace;
            if (item.State != TransactionState.Staged)
                throw new InvalidOperationException("Only staged items may enter commit.");

            records.Add(new CommitRecord(slot, item, entry, directory));
        }

        return records
            .OrderBy(record => record.Item.SourcePath, StringComparer.Ordinal)
            .ToList();
    }

    private void CommitItemLocked(
        CommitRecord record,
        ConflictPolicy policy,
        CommitResult result,
        ref bool stop)
    {
        StageSlot slot = record.Slot;
        TransactionItem item = record.Item;
        TransactionDirectory directory = record.Item.Directory;
        OutputPlanEntry entry = record.Entry;
        string source = item.SourcePath;
        string target = entry.TargetPath;
        string sourceBackupPath = Path.Combine(directory.DirectoryPath, item.SourceBackupFile);
        string targetBackupPath = Path.Combine(directory.DirectoryPath, item.TargetBackupFile!);
        string stagePath = slot.StageFilePath;
        bool inPlace = OutputPath.AreSamePath(source, target);
        bool targetBackedUp = false;
        bool stageMoved = false;
        bool sourceBackupGone = false;

        try
        {
            EntryKind targetKind = OutputPath.GetEntryKind(target);
            if (!inPlace && targetKind != EntryKind.Missing)
            {
                if (targetKind == EntryKind.Directory)
                    throw new IOException("The target path is an existing directory.");
                if (targetKind == EntryKind.Inaccessible)
                    throw new IOException("The existing target path cannot be inspected safely.");
                if (policy != ConflictPolicy.Overwrite)
                    throw new IOException("The target path appeared after the commit pre-check.");

                _observer.Checkpoint("item.target-backup.before", target);
                MoveEntry(target, targetBackupPath);
                targetBackedUp = true;
                _observer.Checkpoint("item.target-backup.after", target);
            }

            if (OutputPath.GetEntryKind(source) != EntryKind.File)
                throw new IOException("The source file is missing or is no longer a regular file.");

            _observer.Checkpoint("item.source-move.before", source);
            MoveEntry(source, sourceBackupPath);
            _observer.Checkpoint("item.source-move.after", source);

            if (OutputPath.GetEntryKind(target) != EntryKind.Missing)
                throw new IOException("The final target path appeared before the staged output could be placed.");

            _observer.Checkpoint("item.stage-move.before", target);
            File.Move(stagePath, target, overwrite: false);
            stageMoved = true;
            _observer.Checkpoint("item.stage-move.after", target);

            _observer.Checkpoint("item.committing-manifest.before", directory.ManifestPath);
            item.State = TransactionState.Committing;
            WriteManifestLocked(directory);
            _observer.Checkpoint("item.committing-manifest.after", directory.ManifestPath);

            Exception? deleteException = null;
            _observer.Checkpoint("item.source-backup-delete.before", sourceBackupPath);
            try
            {
                File.Delete(sourceBackupPath);
            }
            catch (Exception ex)
            {
                deleteException = ex;
            }

            if (OutputPath.GetEntryKind(sourceBackupPath) != EntryKind.Missing)
            {
                throw new SourceBackupDeleteException(
                    deleteException ?? new IOException("The source backup file could not be deleted."));
            }

            if (deleteException is not null)
            {
                // The backup is gone, so the source deletion is complete; cleanup/record errors are not rolled back.
                sourceBackupGone = true;
                throw new CommittedCleanupException(
                    "Source backup was deleted but deletion reported an error: " + deleteException.Message,
                    deleteException);
            }

            sourceBackupGone = true;
            _observer.Checkpoint("item.source-backup-delete.after", target);
        }
        catch (Exception ex)
        {
            if (sourceBackupGone)
            {
                result.FinalEntries.Add(entry);
                result.CommittedPaths.Add(target);
                result.EnvironmentFailure = true;
                directory.CleanupFailed = true;
                result.CleanupFailures.Add(
                    "Output '" + target + "' was committed (source backup removed) but manifest/cleanup failed: " +
                    ex.Message + " (transaction: " + directory.DirectoryPath + ")");
                return;
            }

            bool rollbackSucceeded = TryRollbackItemLocked(
                item,
                directory,
                target,
                sourceBackupPath,
                targetBackupPath,
                targetBackedUp,
                stageMoved,
                stagePath,
                out Exception? rollbackException);

            result.EnvironmentFailure = true;
            result.FailedItems.Add(new CommitFailure(
                source,
                target,
                "Commit failed and was rolled back: " + ex.Message,
                ex));

            if (!rollbackSucceeded)
            {
                stop = true;
                directory.CleanupFailed = true;
                result.CleanupFailures.Add(
                    "Rollback failed for '" + target + "': " + (rollbackException?.Message ?? "unknown error") +
                    " (transaction: " + directory.DirectoryPath + ")");
                return;
            }

            bool recordedFailure = TryRecordFailedStateLocked(item, directory, out Exception? manifestException);
            if (!recordedFailure)
            {
                stop = true;
                directory.CleanupFailed = true;
                result.CleanupFailures.Add(
                    "Rollback completed for '" + target + "' but the failed state could not be persisted: " +
                    (manifestException?.Message ?? "unknown error") +
                    " (transaction: " + directory.DirectoryPath + ")");
                return;
            }

            if (!TryCleanupRolledBackItemLocked(item, directory, stagePath, sourceBackupPath, targetBackupPath, out Exception? cleanupException))
            {
                stop = true;
                directory.CleanupFailed = true;
                result.CleanupFailures.Add(
                    "Rollback completed for '" + target + "' but cleanup failed: " +
                    (cleanupException?.Message ?? "unknown error") +
                    " (transaction: " + directory.DirectoryPath + ")");
            }

            return;
        }

        // From this point the source backup is gone and the new target is permanently committed.
        result.FinalEntries.Add(entry);
        result.CommittedPaths.Add(target);

        try
        {
            _observer.Checkpoint("item.committed-manifest.before", directory.ManifestPath);
            item.State = TransactionState.Committed;
            WriteManifestLocked(directory);
            _observer.Checkpoint("item.committed-manifest.after", directory.ManifestPath);

            if (targetBackedUp && OutputPath.GetEntryKind(targetBackupPath) != EntryKind.Missing)
            {
                _observer.Checkpoint("item.target-backup-delete.before", targetBackupPath);
                DeleteEntry(targetBackupPath);
                _observer.Checkpoint("item.target-backup-delete.after", targetBackupPath);
            }
        }
        catch (Exception ex)
        {
            result.EnvironmentFailure = true;
            directory.CleanupFailed = true;
            result.CleanupFailures.Add(
                "Output '" + target + "' was committed but manifest/backup cleanup failed: " + ex.Message +
                " (transaction: " + directory.DirectoryPath + ")");
        }
    }

    private bool TryRollbackItemLocked(
        TransactionItem item,
        TransactionDirectory directory,
        string target,
        string sourceBackupPath,
        string targetBackupPath,
        bool targetBackedUp,
        bool stageMoved,
        string stagePath,
        out Exception? failure)
    {
        failure = null;
        try
        {
            _observer.Checkpoint("item.rollback.before", target);

            if (stageMoved && OutputPath.GetEntryKind(target) != EntryKind.Missing)
            {
                DeleteRegularFileOrThrow(target);
            }

            if (OutputPath.GetEntryKind(sourceBackupPath) != EntryKind.Missing)
            {
                if (OutputPath.GetEntryKind(item.SourcePath) != EntryKind.Missing)
                    throw new IOException("The source path is occupied; refusing to overwrite it during rollback.");
                MoveEntry(sourceBackupPath, item.SourcePath);
            }

            if (targetBackedUp && OutputPath.GetEntryKind(targetBackupPath) != EntryKind.Missing)
            {
                if (OutputPath.GetEntryKind(target) != EntryKind.Missing)
                    throw new IOException("The target path is occupied; refusing to overwrite it during rollback.");
                MoveEntry(targetBackupPath, target);
            }

            return true;
        }
        catch (Exception ex)
        {
            failure = ex;
            return false;
        }
    }

    private bool TryRecordFailedStateLocked(
        TransactionItem item,
        TransactionDirectory directory,
        out Exception? failure)
    {
        failure = null;
        try
        {
            item.State = TransactionState.Failed;
            WriteManifestLocked(directory);
            return true;
        }
        catch (Exception ex)
        {
            failure = ex;
            return false;
        }
    }

    private bool TryCleanupRolledBackItemLocked(
        TransactionItem item,
        TransactionDirectory directory,
        string stagePath,
        string sourceBackupPath,
        string targetBackupPath,
        out Exception? failure)
    {
        failure = null;
        try
        {
            DeleteFileIfExists(stagePath);
            DeleteFileIfExists(sourceBackupPath);
            DeleteFileIfExists(targetBackupPath);
            return true;
        }
        catch (Exception ex)
        {
            failure = ex;
            return false;
        }
    }

    private CommitResult CompletePreCommitFailureLocked(
        CommitResult result,
        string context,
        Exception exception)
    {
        result.EnvironmentFailure = true;
        result.CleanupFailures.Add(context + ": " + exception.Message);
        CleanupStagedLocked(result.CleanupFailures);
        return result;
    }

    private void CleanupStagedLocked(List<string> failures)
    {
        foreach (StageSlot slot in _slots.Values.ToList())
        {
            try { slot.Stream?.Dispose(); } catch { }
        }

        foreach (TransactionDirectory directory in _directories.Values.ToList())
        {
            bool safe = directory.Items.Values.All(item =>
                (item.State == TransactionState.Staged || item.State == TransactionState.Failed) &&
                OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.SourceBackupFile)) == EntryKind.Missing &&
                OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.TargetBackupFile!)) == EntryKind.Missing);

            if (!safe)
            {
                failures.Add("Transaction directory requires manual recovery: " + directory.DirectoryPath);
                directory.CleanupFailed = true;
                continue;
            }

            bool cleaned = true;
            foreach (int index in directory.Items.Keys.ToList())
            {
                string stage = Path.Combine(directory.DirectoryPath, directory.Items[index].StageFile);
                try
                {
                    DeleteFileIfExists(stage);
                    directory.Items.Remove(index);
                    _slots.Remove(index);
                }
                catch (Exception ex)
                {
                    failures.Add("Could not delete staged file '" + stage + "': " + ex.Message);
                    directory.CleanupFailed = true;
                    cleaned = false;
                    break;
                }
            }

            if (!cleaned)
                continue;

            LookupDirectoryCleanup(delegate
            {
                _observer.Checkpoint("txn.cleanup.before", directory.DirectoryPath);
                DeleteTransactionDirectoryLocked(directory);
            }, directory, failures);

            if (!directory.CleanupFailed)
                _directories.Remove(directory.TargetDirectory);
        }
    }

    private void CleanupFinalDirectoriesLocked(CommitResult result)
    {
        foreach (TransactionDirectory directory in _directories.Values.ToList())
        {
            if (directory.CleanupFailed)
                continue;
            if (directory.Items.Count == 0)
            {
                LookupDirectoryCleanup(delegate
                {
                    _observer.Checkpoint("txn.cleanup.before", directory.DirectoryPath);
                    DeleteTransactionDirectoryLocked(directory);
                }, directory, result.CleanupFailures);
                if (!directory.CleanupFailed)
                    _directories.Remove(directory.TargetDirectory);
                continue;
            }

            if (directory.Items.Values.Any(item => item.State != TransactionState.Committed && item.State != TransactionState.Failed))
                continue;

            bool hasFiles = false;
            foreach (TransactionItem item in directory.Items.Values)
            {
                if (OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.StageFile)) != EntryKind.Missing ||
                    OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.SourceBackupFile)) != EntryKind.Missing ||
                    OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.TargetBackupFile!)) != EntryKind.Missing)
                {
                    hasFiles = true;
                    break;
                }
            }

            if (hasFiles)
            {
                directory.CleanupFailed = true;
                result.CleanupFailures.Add("Transaction files remain and require manual recovery: " + directory.DirectoryPath);
                continue;
            }

            LookupDirectoryCleanup(delegate
            {
                _observer.Checkpoint("txn.cleanup.before", directory.DirectoryPath);
                DeleteTransactionDirectoryLocked(directory);
            }, directory, result.CleanupFailures);

            if (!directory.CleanupFailed)
                _directories.Remove(directory.TargetDirectory);
        }

        if (result.CleanupFailures.Count > 0)
            result.EnvironmentFailure = true;
    }

    private static void LookupDirectoryCleanup(
        Action action,
        TransactionDirectory directory,
        List<string> failures)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            directory.CleanupFailed = true;
            failures.Add("Could not clean transaction directory '" + directory.DirectoryPath + "': " + ex.Message);
        }
    }

    private void DeleteTransactionDirectoryLocked(TransactionDirectory directory)
    {
        if (File.Exists(directory.ManifestPath))
            File.Delete(directory.ManifestPath);
        string temp = directory.ManifestPath + ".next";
        if (File.Exists(temp))
            File.Delete(temp);
        foreach (TransactionItem item in directory.Items.Values)
        {
            if (OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.StageFile)) != EntryKind.Missing ||
                OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.SourceBackupFile)) != EntryKind.Missing ||
                OutputPath.GetEntryKind(Path.Combine(directory.DirectoryPath, item.TargetBackupFile!)) != EntryKind.Missing)
            {
                throw new IOException("Transaction files remain in " + directory.DirectoryPath);
            }
        }

        Directory.Delete(directory.DirectoryPath, recursive: false);
    }

    private void WriteManifestLocked(TransactionDirectory directory)
    {
        var document = new ManifestDocument
        {
            Version = ManifestVersion,
            TransactionId = directory.TransactionId,
            Items = directory.Items.Values.ToList(),
        };
        string tempPath = directory.ManifestPath + ".next";
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, document, ManifestJsonOptions);
                stream.Flush(true);
            }

            File.Move(tempPath, directory.ManifestPath, overwrite: true);
        }
        catch
        {
            TryDeleteRegularFile(tempPath);
            throw;
        }
    }

    private static FileStream CreatePrivateStageFile(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 4096,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var stream = new FileStream(path, options);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        return stream;
    }

    private static void ApplyTransactionDirectoryProtection(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            FileAttributes attributes = File.GetAttributes(directory);
            File.SetAttributes(directory, attributes | FileAttributes.Hidden);
        }
        else
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void MoveEntry(string source, string destination)
    {
        EntryKind kind = OutputPath.GetEntryKind(source);
        if (kind == EntryKind.Missing)
            throw new FileNotFoundException("The entry to move does not exist.", source);
        if (kind == EntryKind.Directory)
            throw new IOException("A directory cannot be moved as a file backup: " + source);

        if (kind == EntryKind.Link && Directory.Exists(source))
            Directory.Move(source, destination);
        else
            File.Move(source, destination, overwrite: false);
    }

    private static void DeleteEntry(string path)
    {
        EntryKind kind = OutputPath.GetEntryKind(path);
        if (kind == EntryKind.Missing)
            return;
        if (kind == EntryKind.Directory)
            throw new IOException("Refusing to delete a directory as a file backup: " + path);
        if (kind == EntryKind.Link && OperatingSystem.IsWindows() && Directory.Exists(path))
            Directory.Delete(path, recursive: false);
        else
            File.Delete(path);
    }

    private static void DeleteRegularFileOrThrow(string path)
    {
        EntryKind kind = OutputPath.GetEntryKind(path);
        if (kind == EntryKind.Missing)
            return;
        if (kind != EntryKind.File)
            throw new IOException("Expected a regular file for staged/target cleanup: " + path);
        File.Delete(path);
        if (OutputPath.GetEntryKind(path) != EntryKind.Missing)
            throw new IOException("The file could not be deleted: " + path);
    }

    private static void DeleteFileIfExists(string path)
    {
        if (OutputPath.GetEntryKind(path) != EntryKind.Missing)
            File.Delete(path);
    }

    private static void TryDeleteRegularFile(string path)
    {
        try
        {
            if (OutputPath.GetEntryKind(path) == EntryKind.File)
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static void TryDeleteEmptyTransactionDirectory(TransactionDirectory directory)
    {
        try
        {
            if (File.Exists(directory.ManifestPath))
                File.Delete(directory.ManifestPath);
            if (Directory.Exists(directory.DirectoryPath))
                Directory.Delete(directory.DirectoryPath, recursive: false);
        }
        catch
        {
        }
    }

    private static void TryDeleteEmptyDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: false);
        }
        catch
        {
        }
    }

    private static void CloseStageStreams(IReadOnlyList<StageSlot> staged)
    {
        foreach (StageSlot slot in staged)
        {
            try { slot.Stream?.Dispose(); } catch { }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(OutputTransaction));
    }

    private sealed record CommitRecord(
        StageSlot Slot,
        TransactionItem Item,
        OutputPlanEntry Entry,
        TransactionDirectory Directory);

    private static class TransactionState
    {
        public const string Staged = "staged";
        public const string Committing = "committing";
        public const string Committed = "committed";
        public const string Failed = "failed";
    }

    private sealed class ManifestDocument
    {
        public int Version { get; set; }
        public string TransactionId { get; set; } = string.Empty;
        public List<TransactionItem> Items { get; set; } = [];
    }

    private sealed class TransactionDirectory
    {
        public string TargetDirectory { get; set; } = string.Empty;
        public string DirectoryPath { get; set; } = string.Empty;
        public string ManifestPath { get; set; } = string.Empty;
        public string TransactionId { get; set; } = string.Empty;
        public SortedDictionary<int, TransactionItem> Items { get; } = new();
        [JsonIgnore]
        public bool CleanupFailed { get; set; }
    }

    private sealed class TransactionItem
    {
        public int Index { get; set; }
        public string SourcePath { get; set; } = string.Empty;
        public string DesiredTargetPath { get; set; } = string.Empty;
        public string TargetPath { get; set; } = string.Empty;
        public string StageFile { get; set; } = string.Empty;
        public string SourceBackupFile { get; set; } = string.Empty;
        public string TargetBackupFile { get; set; } = string.Empty;
        public string State { get; set; } = TransactionState.Staged;
        public bool IsInPlace { get; set; }
        [JsonIgnore]
        public TransactionDirectory Directory { get; set; } = null!;
    }

    private sealed class SourceBackupDeleteException(Exception inner)
        : IOException("The source backup could not be deleted: " + inner.Message, inner);

    private sealed class CommittedCleanupException(string message, Exception inner)
        : IOException(message, inner);
}
