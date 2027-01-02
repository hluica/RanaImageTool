#pragma warning disable CA1416 // Platform checks are explicit at every call site in these test helpers.
namespace RanaImageTool.Tests.TestHelpers;

public sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "RanaImageTool.Tests", Guid.NewGuid().ToString("N"));
        Root = Path.GetFullPath(root);
        _ = Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    public string CreateDirectory(string relativePath)
    {
        string path = PathOf(relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        _ = Directory.CreateDirectory(path);
        return path;
    }

    public string CreateTextFile(string relativePath, string content = "not an image")
    {
        string path = PathOf(relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                RestoreUnixPermissions(Root);
            }

            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch
        {
            // Best-effort cleanup must not hide the test result.
        }
    }

    private static void RestoreUnixPermissions(string root)
    {
        try
        {
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch { }
        foreach (string entry in Directory.EnumerateFileSystemEntries(root))
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entry);
            }
            catch
            {
                continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                continue;
            if ((attributes & FileAttributes.Directory) != 0)
            {
                try
                {
                    File.SetUnixFileMode(entry, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
                catch { }
                RestoreUnixPermissions(entry);
            }
            else
            {
                try
                {
                    File.SetUnixFileMode(entry, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch { }
            }
        }
    }
}
