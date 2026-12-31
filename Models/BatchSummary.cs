namespace RanaImageTool.Models;

public enum ImageFormatKind
{
    Jpeg,
    Png,
    WebP,
}

public sealed class SkipCounts
{
    public int HiddenFiles { get; set; }
    public int HiddenDirectories { get; set; }
    public int SymbolicLinks { get; set; }
    public int UnreadableDirectories { get; set; }

    public void Add(SkipCounts other)
    {
        HiddenFiles += other.HiddenFiles;
        HiddenDirectories += other.HiddenDirectories;
        SymbolicLinks += other.SymbolicLinks;
        UnreadableDirectories += other.UnreadableDirectories;
    }
}

public sealed record BatchFailure(
    string SourcePath,
    string? TargetPath,
    string Reason,
    bool IsEnvironmentFailure = false,
    Exception? Exception = null);

public sealed record ConflictInfo(
    string SourcePath,
    string TargetPath,
    string Reason);

public sealed class BatchSummary
{
    public CommandKind Kind { get; init; }
    public int CandidateCount { get; set; }
    public int CommittedCount { get; set; }
    public List<string> CommittedPaths { get; } = [];
    public List<BatchFailure> Failures { get; } = [];
    public SkipCounts Skips { get; } = new();
    public List<ConflictInfo> Conflicts { get; } = [];
    public List<string> StaleTransactionDirectories { get; } = [];
    public bool Cancelled { get; set; }
    public bool EnvironmentFailure { get; set; }
    public bool HadStaleTransactions => StaleTransactionDirectories.Count > 0;
    public long PeakBilledBytes { get; set; }
    public long MemoryBudgetBytes { get; set; }

    public int ExitCode
    {
        get
        {
            if (Cancelled)
                return 130;
            if (EnvironmentFailure)
                return 1;
            if (CommittedCount > 0 && Failures.Count > 0)
                return 1;
            return 0;
        }
    }
}

public sealed class ScanSummary
{
    public int JpegCount { get; set; }
    public int PngCount { get; set; }
    public int WebPCount { get; set; }
    public int JpegUnreadable { get; set; }
    public int PngUnreadable { get; set; }
    public int WebPUnreadable { get; set; }
    public int TotalCount => checked(JpegCount + PngCount + WebPCount);
    public int TotalUnreadable => checked(JpegUnreadable + PngUnreadable + WebPUnreadable);
    public List<string> UnreadableFiles { get; } = [];
    public List<string> UnreadableDirectories { get; } = [];
    public List<string> StaleTransactionDirectories { get; } = [];
    public SkipCounts Skips { get; } = new();
    public bool EnvironmentFailure { get; set; }
    public bool Cancelled { get; set; }
    public string? RootError { get; set; }

    public int ExitCode => Cancelled ? 130 : RootError is not null || EnvironmentFailure || TotalUnreadable > 0 || UnreadableDirectories.Count > 0 || StaleTransactionDirectories.Count > 0 ? 1 : 0;
}
