#pragma warning disable CA1416 // Platform checks are explicit at every call site in these test helpers.
using System.Diagnostics;

namespace RanaImageTool.Tests.TestHelpers;

public static class FsTestHelpers
{
    public static bool IsUnix => !OperatingSystem.IsWindows();

    public static void SetUnixMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, mode);
    }

    public static void CreateHiddenFile(string path, string content = "hidden")
    {
        File.WriteAllText(path, content);
        if (OperatingSystem.IsWindows())
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
    }

    public static void CreateHiddenDirectory(string path)
    {
        _ = Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
    }

    public static void CreateDirectoryLink(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            string link = Path.GetFullPath(linkPath);
            string target = Path.GetFullPath(targetPath);
            if (Directory.Exists(target))
            {
                var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start mklink.");
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"Could not create junction: {process.StandardError.ReadToEnd()}");
            }
            else
            {
                _ = Directory.CreateSymbolicLink(linkPath, targetPath);
            }
        }
        else
        {
            _ = Directory.CreateSymbolicLink(linkPath, targetPath);
        }
    }

    public static bool TryCreateFileLink(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                _ = File.CreateSymbolicLink(linkPath, targetPath);
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                return false;
            }
        }

        _ = File.CreateSymbolicLink(linkPath, targetPath);
        return true;
    }

    public static void SetDirectoryUnreadable(string path, out Action restore)
    {
        if (OperatingSystem.IsWindows())
        {
            string user = Environment.UserName;
            RunIcacls($"\"{path}\" /deny \"{user}:(OI)(CI)(RX)\"");
            restore = () =>
            {
                try
                {
                    RunIcacls($"\"{path}\" /remove:d \"{user}\"");
                }
                catch { }
            };
            return;
        }

        var original = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        restore = () =>
        {
            try
            {
                File.SetUnixFileMode(path, original);
            }
            catch { }
        };
    }

    public static void SetFileUnreadable(string path, out Action restore)
    {
        if (OperatingSystem.IsWindows())
        {
            string user = Environment.UserName;
            RunIcacls($"\"{path}\" /deny \"{user}:(R)\"");
            restore = () =>
            {
                try
                {
                    RunIcacls($"\"{path}\" /remove:d \"{user}\"");
                }
                catch { }
            };
            return;
        }

        var original = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        restore = () =>
        {
            try
            {
                File.SetUnixFileMode(path, original);
            }
            catch { }
        };
    }

    public static void RunIcacls(string arguments)
    {
        var start = new ProcessStartInfo("icacls.exe", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start icacls.");
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"icacls failed ({process.ExitCode}): {process.StandardError.ReadToEnd()}");
    }
}
