namespace RanaImageTool.Models;

public enum CommandKind
{
    Webp,
    Convert,
    SetPpi,
    Scan,
}

public sealed record BatchOptions(
    CommandKind Kind,
    string RootPath,
    int MemoryBudgetMiB,
    bool IncludeHidden,
    bool Verbose,
    bool Quiet,
    int? FixedPpi);

public sealed record ScanOptions(
    string RootPath,
    bool IncludeHidden,
    bool Verbose,
    bool Quiet);
