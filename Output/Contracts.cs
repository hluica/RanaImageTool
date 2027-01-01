using RanaImageTool.Models;

namespace RanaImageTool.Output;

public sealed record PlanningInput(string SourcePath, string TargetExtension, bool AllowInPlace);

public sealed record OutputPlanEntry(
    string SourcePath,
    string DesiredTargetPath,
    string TargetPath,
    bool IsInPlace);

public sealed record OutputPlan(IReadOnlyList<OutputPlanEntry> Entries, IReadOnlyList<ConflictInfo> Conflicts)
{
    public bool HasConflicts => Conflicts.Count > 0;
}

public interface IOutputPlanner
{
    OutputPlan Plan(IReadOnlyList<PlanningInput> inputs, IReadOnlyList<string> allSourcePaths);

    /// <summary>Re-evaluates only the successful staged entries immediately before the commit phase.</summary>
    OutputPlan RecheckForCommit(
        IReadOnlyList<OutputPlanEntry> entries,
        IReadOnlyList<string> allSourcePaths);
}

public sealed class StageSlot
{
    public int Index { get; init; }
    public string SourcePath { get; init; } = string.Empty;
    public OutputPlanEntry Plan { get; init; } = null!;
    public string TransactionDirectory { get; init; } = string.Empty;
    public string StageFilePath { get; init; } = string.Empty;
    public FileStream Stream { get; init; } = null!;
}

public sealed record CommitFailure(
    string SourcePath,
    string? TargetPath,
    string Reason,
    Exception? Exception = null);

/// <summary>Final per-item commit outcome; delivered once for every item that enters commit attempt.</summary>
public sealed record CommitItemResult(
    string SourcePath,
    string? TargetPath,
    bool Committed,
    string? Reason = null,
    Exception? Exception = null);

public sealed class CommitResult
{
    public List<OutputPlanEntry> FinalEntries { get; } = [];
    public List<string> CommittedPaths { get; } = [];
    public List<CommitFailure> FailedItems { get; } = [];
    public List<ConflictInfo> Conflicts { get; } = [];
    public List<string> CleanupFailures { get; } = [];
    public bool EnvironmentFailure { get; set; }
}

public sealed class CleanupResult
{
    public List<string> Failures { get; } = [];
    public bool Succeeded => Failures.Count == 0;
}

public interface IOutputTransaction : IAsyncDisposable
{
    Task<StageSlot> CreateStageAsync(int index, string sourcePath, OutputPlanEntry plan, CancellationToken cancellationToken);
    Task DiscardStageAsync(StageSlot slot, CancellationToken cancellationToken);
    Task<CommitResult> CommitAsync(
        IReadOnlyList<StageSlot> staged,
        IReadOnlyList<string> allSourcePaths,
        Action<CommitItemResult>? onItemCompleted = null);
    Task<CleanupResult> AbortAsync();
}

public interface IOutputTransactionFactory
{
    IOutputTransaction Create();
}
