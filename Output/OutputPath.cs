using System.Collections.Concurrent;

namespace RanaImageTool.Output;

internal enum EntryKind
{
    Missing,
    File,
    Directory,
    Link,
    Inaccessible,
}

/// <summary>Filesystem-aware path identity and entry classification used by planning and commit.</summary>
internal static class OutputPath
{
    private static readonly ConcurrentDictionary<string, bool> CaseSensitivity = new(StringComparer.Ordinal);

    public static string Normalize(string path) => Path.GetFullPath(path);

    public static EntryKind GetEntryKind(string path)
    {
        string full = Normalize(path);

        try
        {
            string? linkTarget = null;
            try
            {
                linkTarget = new FileInfo(full).LinkTarget;
            }
            catch (FileNotFoundException)
            {
                return EntryKind.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return EntryKind.Missing;
            }
            catch (UnauthorizedAccessException)
            {
                return EntryKind.Inaccessible;
            }
            catch (IOException)
            {
                // Fall through to the DirectoryInfo probe and attributes below.
            }

            if (linkTarget is not null)
                return EntryKind.Link;

            try
            {
                linkTarget = new DirectoryInfo(full).LinkTarget;
            }
            catch (FileNotFoundException)
            {
                return EntryKind.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return EntryKind.Missing;
            }
            catch (UnauthorizedAccessException)
            {
                return EntryKind.Inaccessible;
            }
            catch (IOException)
            {
                // Fall through to attributes.
            }

            if (linkTarget is not null)
                return EntryKind.Link;

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(full);
            }
            catch (FileNotFoundException)
            {
                return EntryKind.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return EntryKind.Missing;
            }
            catch (UnauthorizedAccessException)
            {
                return EntryKind.Inaccessible;
            }
            catch (IOException)
            {
                return EntryKind.Inaccessible;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return EntryKind.Link;
            if ((attributes & FileAttributes.Directory) != 0)
                return EntryKind.Directory;
            return EntryKind.File;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return EntryKind.Inaccessible;
        }
    }

    public static bool AreSamePath(string first, string second)
    {
        string a = Normalize(first);
        string b = Normalize(second);
        if (string.Equals(a, b, StringComparison.Ordinal))
            return true;

        string directoryA = Path.GetDirectoryName(a) ?? a;
        string directoryB = Path.GetDirectoryName(b) ?? b;
        if (IsCaseSensitive(directoryA) || IsCaseSensitive(directoryB))
            return false;

        // Only after probing the actual filesystem is a case-insensitive comparison used.
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsCaseSensitive(string directory)
    {
        string full = Normalize(directory);
        return CaseSensitivity.GetOrAdd(full, ProbeCaseSensitivity);
    }

    private static bool ProbeCaseSensitivity(string directory)
    {
        string? current = directory;
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
            current = Path.GetDirectoryName(current);
        if (string.IsNullOrEmpty(current))
            return DefaultCaseSensitive;

        var entries = new List<string>();
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(current))
            {
                entries.Add(entry);
                if (entries.Count >= 64)
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DefaultCaseSensitive;
        }

        foreach (string entry in entries)
        {
            string name = Path.GetFileName(entry);
            string? flipped = FlipCase(name);
            if (flipped is null || string.Equals(flipped, name, StringComparison.Ordinal))
                continue;

            if (entries.Any(e => string.Equals(Path.GetFileName(e), flipped, StringComparison.Ordinal)))
                continue;

            string candidate = Path.Combine(current, flipped);
            EntryKind kind = GetEntryKind(candidate);
            if (kind == EntryKind.Inaccessible)
                return DefaultCaseSensitive;
            return kind == EntryKind.Missing;
        }

        string leaf = Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string? flippedLeaf = FlipCase(leaf);
        string? parent = Path.GetDirectoryName(current);
        if (flippedLeaf is not null && parent is not null && !string.Equals(flippedLeaf, leaf, StringComparison.Ordinal))
        {
            string alternate = Path.Combine(parent, flippedLeaf);
            if (GetEntryKind(alternate) == EntryKind.Missing)
                return true;
            return DefaultCaseSensitive;
        }

        return DefaultCaseSensitive;
    }

    private static bool DefaultCaseSensitive => !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());

    private static string? FlipCase(string value)
    {
        var chars = value.ToCharArray();
        bool changed = false;
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (char.IsLower(c))
            {
                chars[i] = char.ToUpperInvariant(c);
                changed = true;
            }
            else if (char.IsUpper(c))
            {
                chars[i] = char.ToLowerInvariant(c);
                changed = true;
            }
        }

        return changed ? new string(chars) : null;
    }

    public sealed class FileSystemPathComparer : IEqualityComparer<string>
    {
        public static FileSystemPathComparer Instance { get; } = new();

        public bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
                return true;
            if (x is null || y is null)
                return false;
            return AreSamePath(x, y);
        }

        public int GetHashCode(string obj)
        {
            string normalized = Normalize(obj);
            string directory = Path.GetDirectoryName(normalized) ?? normalized;
            return IsCaseSensitive(directory)
                ? StringComparer.Ordinal.GetHashCode(normalized)
                : StringComparer.OrdinalIgnoreCase.GetHashCode(normalized);
        }
    }
}
