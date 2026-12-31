using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RanaImageTool.Tests.Packaging;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public static class PackagingTestSupport
{
    public static string FindRepoRoot()
    {
        string? configured = Environment.GetEnvironmentVariable("RANA_TEST_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
            return Path.GetFullPath(configured);

        var starts = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (string start in starts)
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "RanaImageTool.slnx"))
                    && File.Exists(Path.Combine(directory.FullName, "RanaImageTool.csproj")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root could not be located from the test output directory.");
    }

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string?>? environment = null,
        int timeoutMilliseconds = 180_000)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        if (environment is not null)
        {
            foreach (var item in environment)
                start.Environment[item.Key] = item.Value;
        }

        using var process = new Process { StartInfo = start };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start '{fileName}'.");

        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeoutMilliseconds);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"Process '{fileName}' did not exit within {timeoutMilliseconds} ms.");
        }

        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }

    public static Task<ProcessResult> GitAsync(string repoRoot, params string[] arguments)
        => RunAsync("git", arguments, repoRoot, new Dictionary<string, string?>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
        });

    public static Task<ProcessResult> BashAsync(string repoRoot, params string[] arguments)
        => RunAsync("bash", arguments, repoRoot);

    public static async Task<string> GitHeadAsync(string repoRoot)
    {
        ProcessResult result = await GitAsync(repoRoot, "rev-parse", "HEAD");
        Assert.True(result.ExitCode == 0, $"git rev-parse HEAD failed: {result.StdErr}");
        return result.StdOut.Trim();
    }

    public static string ReadZipText(string packagePath, string entryName)
    {
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        ZipArchiveEntry entry = archive.GetEntry(entryName)
            ?? throw new InvalidOperationException($"Package entry '{entryName}' was not found.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static IReadOnlyList<string> ReadZipEntryNames(string packagePath)
    {
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        return archive.Entries.Select(entry => entry.FullName).ToList();
    }

    public static IEnumerable<string> EnumerateFiles(string root, string pattern = "*")
        => Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal);

    public static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n");

    public static IReadOnlyList<(string Package, string Version)> ReadLockPackages(string lockFilePath)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(lockFilePath));
        var result = new List<(string, string)>();
        if (!document.RootElement.TryGetProperty("dependencies", out JsonElement dependencies))
            return result;

        foreach (JsonProperty framework in dependencies.EnumerateObject())
        {
            foreach (JsonProperty package in framework.Value.EnumerateObject())
            {
                string? resolved = package.Value.TryGetProperty("resolved", out JsonElement resolvedElement)
                    ? resolvedElement.GetString()
                    : null;
                if (!string.IsNullOrEmpty(resolved))
                    result.Add((package.Name, resolved));
            }
        }

        return result;
    }

    public static IReadOnlyList<(string Id, string Version)> ReadThirdPartyRows(string repoRoot)
    {
        string text = File.ReadAllText(Path.Combine(repoRoot, "THIRD-PARTY-NOTICES.md"));
        var rows = new List<(string, string)>();
        var regex = new Regex(@"^\|\s*([A-Za-z0-9_.-]+)\s*\|\s*([0-9]+(?:\.[0-9]+)+)\s*\|", RegexOptions.Multiline);
        foreach (Match match in regex.Matches(text))
            rows.Add((match.Groups[1].Value, match.Groups[2].Value));
        return rows;
    }

    public static bool IsUnixExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return true;
        UnixFileMode mode = File.GetUnixFileMode(path);
        return (mode & UnixFileMode.UserExecute) != 0;
    }

    public static ProcessResult RunBashWithFakeDotnet(string workDirectory, string scriptPath, bool vulnerable)
    {
        string binDirectory = Path.Combine(workDirectory, "bin");
        Directory.CreateDirectory(binDirectory);
        string fakeDotnet = Path.Combine(binDirectory, "dotnet");
        string report = vulnerable
            ? "{\"projects\":[{\"frameworks\":[{\"topLevelPackages\":[{\"id\":\"Fake.Package\",\"resolvedVersion\":\"1.2.3\",\"vulnerabilities\":[{\"severity\":\"High\",\"advisoryurl\":\"https://example.invalid/advisory\"}]}]}]}]}"
            : "{\"projects\":[]}";
        File.WriteAllText(fakeDotnet, $"#!/usr/bin/env bash\ncat <<'JSON'\n{report}\nJSON\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(fakeDotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        string path = binDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = path,
            ["FAKE_VULNERABLE"] = vulnerable ? "1" : "0",
        };
        ProcessResult result = Task.Run(() => RunAsync("bash", new[] { scriptPath }, workDirectory, environment)).GetAwaiter().GetResult();
        return result;
    }
}
