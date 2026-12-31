using RanaImageTool.Models;

namespace RanaImageTool.Scanning;

public sealed record TraversedFile(string FullPath);

public sealed class TraversalResult
{
    public string RootPath { get; set; } = string.Empty;
    public string? RootError { get; set; }
    public List<TraversedFile> Files { get; } = [];
    public SkipCounts Skips { get; } = new();
    public List<string> HiddenFilePaths { get; } = [];
    public List<string> HiddenDirectoryPaths { get; } = [];
    public List<string> SymbolicLinkPaths { get; } = [];
    public List<string> UnreadableDirectories { get; } = [];
    public List<string> StaleTransactionDirectories { get; } = [];
}

public interface IFileTreeWalker
{
    Task<TraversalResult> WalkAsync(
        string rootPath,
        IReadOnlySet<string> extensions,
        bool includeHidden,
        CancellationToken cancellationToken);
}

public static class SupportedExtensions
{
    public static readonly IReadOnlySet<string> Webp = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".webp" };
    public static readonly IReadOnlySet<string> Convert = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg" };
    public static readonly IReadOnlySet<string> SetPpi = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png" };
    public static readonly IReadOnlySet<string> Scan = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };

    public static string DisplayFormat(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "JPEG",
        ".png" => "PNG",
        ".webp" => "WebP",
        _ => "Unknown",
    };
}
