using System.Security;

using RanaImageTool.Models;

namespace RanaImageTool.Scanning;

/// <summary>
/// Enumerates directory trees without following nested links. Hidden and System entries
/// are counted and skipped unless requested. Leftover transaction directories are always
/// detected, including inside hidden directories and directories with no matching files.
/// </summary>
public sealed class FileTreeWalker : IFileTreeWalker
{
    private const string TransactionPrefix = ".rana-image-tool-txn-";
    private const int MaximumRootLinkHops = 128;

    private static readonly EnumerationOptions ChildEnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    public async Task<TraversalResult> WalkAsync(
        string rootPath,
        IReadOnlySet<string> extensions,
        bool includeHidden,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();

        var result = new TraversalResult();
        var requested = rootPath;
        string? fullRoot = null;
        try
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                result.RootError = "The root path is empty.";
                return result;
            }

            fullRoot = NormalizePath(Path.GetFullPath(rootPath));
            result.RootPath = fullRoot;
        }
        catch (Exception ex) when (IsRecoverableException(ex))
        {
            result.RootPath = requested ?? string.Empty;
            result.RootError = "The root path is not valid: " + requested;
            return result;
        }

        if (!Directory.Exists(fullRoot))
        {
            result.RootError = "The root path does not exist or is not a directory: " + fullRoot;
            return result;
        }

        string resolvedRoot;
        try
        {
            resolvedRoot = ResolveRoot(fullRoot, out string? resolveError);
            if (resolveError is not null)
            {
                result.RootError = resolveError;
                result.RootPath = fullRoot;
                return result;
            }
        }
        catch (Exception ex) when (IsRecoverableException(ex))
        {
            result.RootError = "The root path could not be resolved: " + fullRoot;
            result.RootPath = fullRoot;
            return result;
        }

        result.RootPath = resolvedRoot;

        string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(resolvedRoot));
        if (rootName.StartsWith(TransactionPrefix, StringComparison.Ordinal))
        {
            result.StaleTransactionDirectories.Add(resolvedRoot);
            return result;
        }

        var normalizedExtensions = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
        var unreadable = new HashSet<string>(StringComparer.Ordinal);
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(resolvedRoot);

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory)
                    .EnumerateFileSystemInfos("*", ChildEnumerationOptions)
                    .ToList();
            }
            catch (Exception ex) when (IsRecoverableException(ex))
            {
                if (string.Equals(directory, resolvedRoot, StringComparison.Ordinal))
                {
                    result.RootError = "The root directory could not be read: " + directory;
                    result.UnreadableDirectories.Clear();
                    result.Files.Clear();
                    result.Skips.UnreadableDirectories = 0;
                    return result;
                }

                MarkUnreadable(result, unreadable, directory);
                continue;
            }

            var ordered = BuildOrderedEntries(entries, directory, result, unreadable);
            var childDirectories = new List<string>();

            foreach ((string fullPath, FileSystemInfo entry) in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try
                {
                    attributes = entry.Attributes;
                }
                catch (Exception ex) when (IsRecoverableException(ex))
                {
                    MarkUnreadable(result, unreadable, directory);
                    continue;
                }

                bool isLink = IsLink(entry, attributes);
                if (isLink)
                {
                    result.Skips.SymbolicLinks++;
                    result.SymbolicLinkPaths.Add(fullPath);
                    continue;
                }

                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (isDirectory && entry.Name.StartsWith(TransactionPrefix, StringComparison.Ordinal))
                {
                    AddUnique(result.StaleTransactionDirectories, fullPath);
                    continue;
                }

                if (!includeHidden && IsHidden(entry.Name, attributes))
                {
                    if (isDirectory)
                    {
                        result.Skips.HiddenDirectories++;
                        result.HiddenDirectoryPaths.Add(fullPath);
                        DetectStaleTransactionsOnly(
                            fullPath,
                            result,
                            unreadable,
                            cancellationToken);
                    }
                    else
                    {
                        result.Skips.HiddenFiles++;
                        result.HiddenFilePaths.Add(fullPath);
                    }

                    continue;
                }

                if (isDirectory)
                {
                    childDirectories.Add(fullPath);
                    continue;
                }

                string extension = Path.GetExtension(entry.Name);
                if (extension.Length > 0 && normalizedExtensions.Contains(extension))
                    result.Files.Add(new TraversedFile(fullPath));
            }

            // Push in reverse order so the first sorted child is investigated first.
            for (int i = childDirectories.Count - 1; i >= 0; i--)
                pendingDirectories.Push(childDirectories[i]);
        }

        result.Skips.UnreadableDirectories = result.UnreadableDirectories.Count;
        result.Files.Sort((left, right) => StringComparer.Ordinal.Compare(left.FullPath, right.FullPath));
        result.UnreadableDirectories.Sort(StringComparer.Ordinal);
        result.StaleTransactionDirectories.Sort(StringComparer.Ordinal);
        result.HiddenFilePaths.Sort(StringComparer.Ordinal);
        result.HiddenDirectoryPaths.Sort(StringComparer.Ordinal);
        result.SymbolicLinkPaths.Sort(StringComparer.Ordinal);
        return result;
    }

    private static bool IsCaseInsensitivePlatform => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    private static List<(string FullPath, FileSystemInfo Entry)> BuildOrderedEntries(
        List<FileSystemInfo> entries,
        string parentDirectory,
        TraversalResult result,
        HashSet<string> unreadable)
    {
        var ordered = new List<(string FullPath, FileSystemInfo Entry)>(entries.Count);
        foreach (FileSystemInfo entry in entries)
        {
            try
            {
                ordered.Add((NormalizePath(Path.GetFullPath(entry.FullName)), entry));
            }
            catch (Exception ex) when (IsRecoverableException(ex))
            {
                MarkUnreadable(result, unreadable, parentDirectory);
            }
        }

        ordered.Sort((left, right) => StringComparer.Ordinal.Compare(left.FullPath, right.FullPath));
        return ordered;
    }

    private static void DetectStaleTransactionsOnly(
        string startingDirectory,
        TraversalResult result,
        HashSet<string> unreadable,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(startingDirectory);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory)
                    .EnumerateFileSystemInfos("*", ChildEnumerationOptions)
                    .ToList();
            }
            catch (Exception ex) when (IsRecoverableException(ex))
            {
                MarkUnreadable(result, unreadable, directory);
                continue;
            }

            var ordered = BuildOrderedEntries(entries, directory, result, unreadable);
            var childDirectories = new List<string>();
            foreach ((string fullPath, FileSystemInfo entry) in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try
                {
                    attributes = entry.Attributes;
                }
                catch (Exception ex) when (IsRecoverableException(ex))
                {
                    MarkUnreadable(result, unreadable, directory);
                    continue;
                }

                if (IsLink(entry, attributes))
                    continue;

                if ((attributes & FileAttributes.Directory) == 0)
                    continue;

                if (entry.Name.StartsWith(TransactionPrefix, StringComparison.Ordinal))
                {
                    AddUnique(result.StaleTransactionDirectories, fullPath);
                    continue;
                }

                childDirectories.Add(fullPath);
            }

            for (int i = childDirectories.Count - 1; i >= 0; i--)
                pending.Push(childDirectories[i]);
        }
    }

    private static string ResolveRoot(string fullRoot, out string? error)
    {
        error = null;
        string current = fullRoot;
        var seen = new HashSet<string>(IsCaseInsensitivePlatform ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        for (int hop = 0; hop <= MaximumRootLinkHops; hop++)
        {
            if (!seen.Add(current))
            {
                error = "The root path contains a symbolic-link cycle: " + fullRoot;
                return current;
            }

            var info = new DirectoryInfo(current);
            string? target = null;
            try
            {
                target = info.LinkTarget;
                if (target is null && (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            }
            catch (Exception ex) when (IsRecoverableException(ex) || ex is PlatformNotSupportedException)
            {
                error = "The root link could not be resolved: " + current;
                return current;
            }

            if (target is null)
            {
                if (!Directory.Exists(current))
                {
                    error = "The root path does not resolve to an existing directory: " + fullRoot;
                    return current;
                }

                return NormalizePath(current);
            }

            string baseDirectory = Path.GetDirectoryName(current) ?? current;
            try
            {
                current = NormalizePath(Path.GetFullPath(target, baseDirectory));
            }
            catch (Exception ex) when (IsRecoverableException(ex))
            {
                error = "The root link target is not a valid path: " + fullRoot;
                return current;
            }
        }

        error = "The root path has too many link hops: " + fullRoot;
        return current;
    }

    private static bool IsLink(FileSystemInfo entry, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return true;

        // LinkTarget is checked as a second signal for platforms where the reparse
        // attribute alone is not set reliably for a broken link. If the link target
        // cannot be inspected, fail closed by treating the entry as a link.
        try
        {
            return entry.LinkTarget is not null;
        }
        catch (Exception ex) when (IsRecoverableException(ex) || ex is PlatformNotSupportedException)
        {
            return true;
        }
    }

    private static bool IsHidden(string name, FileAttributes attributes)
    {
        if ((attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
            return true;

        // Unix dot-prefixed names are the conventional Hidden representation.
        return !OperatingSystem.IsWindows() && name.StartsWith(".", StringComparison.Ordinal);
    }

    private static void MarkUnreadable(TraversalResult result, HashSet<string> unreadable, string directory)
    {
        if (unreadable.Add(directory))
            result.UnreadableDirectories.Add(directory);
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.Ordinal))
            list.Add(value);
    }

    private static string NormalizePath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        if (full.Length > root.Length)
            full = Path.TrimEndingDirectorySeparator(full);
        return full;
    }

    private static bool IsRecoverableException(Exception exception) =>
        exception is UnauthorizedAccessException
            or IOException
            or SecurityException
            or ArgumentException
            or NotSupportedException;
}
