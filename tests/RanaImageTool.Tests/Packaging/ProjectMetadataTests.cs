using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Packaging;

public sealed class ProjectMetadataTests
{
    private static readonly string Root = PackagingTestSupport.FindRepoRoot();

    private static XDocument LoadXml(string relativePath)
        => XDocument.Load(Path.Combine(Root, relativePath));

    private static string Property(XDocument document, string name)
        => document.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim() ?? string.Empty;

    private static IReadOnlyDictionary<string, string> PackageReferences()
    {
        XDocument project = LoadXml("RanaImageTool.csproj");
        return project.Descendants()
            .Where(element => element.Name.LocalName == "PackageReference")
            .ToDictionary(
                element => element.Attribute("Include")?.Value ?? string.Empty,
                element => element.Attribute("Version")?.Value ?? string.Empty,
                StringComparer.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void Csproj_DeclaresExact502MetadataAndVersion()
    {
        XDocument project = LoadXml("RanaImageTool.csproj");
        Assert.Equal("net10.0", Property(project, "TargetFramework"));
        Assert.Equal("5.2.0", Property(project, "Version"));
        Assert.Equal("true", Property(project, "PackAsTool"));
        Assert.Equal("RanaImageTool", Property(project, "ToolCommandName"));
        Assert.Equal("RanaImageTool", Property(project, "PackageId"));
        Assert.Equal("hluica", Property(project, "Authors"));
        Assert.Equal(
            "A .NET CLI for batch image scanning, JPEG/WebP to PNG conversion, and PPI metadata editing.",
            Property(project, "Description"));
        Assert.Equal("https://github.com/hluica/RanaImageTool", Property(project, "PackageProjectUrl"));
        Assert.Equal("https://github.com/hluica/RanaImageTool.git", Property(project, "RepositoryUrl"));
        Assert.Equal("git", Property(project, "RepositoryType"));
        Assert.Equal("MIT", Property(project, "PackageLicenseExpression"));
        Assert.Equal("README.md", Property(project, "PackageReadmeFile"));
        Assert.Equal("image;convert;png;webp;jpeg;ppi;dpi;cli;dotnet-tool", Property(project, "PackageTags"));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName == "IncludeSourceRevisionInInformationalVersion");

        foreach (string file in new[] { "LICENSE", "README.md", "THIRD-PARTY-NOTICES.md" })
        {
            XElement item = project.Descendants()
                .Single(element => element.Name.LocalName == "None" && element.Attribute("Update")?.Value == file);
            Assert.Equal("true", item.Attribute("Pack")?.Value);
            Assert.Equal("\\", item.Attribute("PackagePath")?.Value);
        }
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void Csproj_UsesExactDirectDependencyVersions()
    {
        IReadOnlyDictionary<string, string> packages = PackageReferences();
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ExifLibNet"] = "2.1.4",
            ["Microsoft.Extensions.DependencyInjection"] = "11.0.1",
            ["Microsoft.IO.RecyclableMemoryStream"] = "4.0.1",
            ["SixLabors.ImageSharp"] = "4.1.4",
            ["Spectre.Console"] = "0.58.0",
            ["Spectre.Console.Cli"] = "0.58.0",
            ["System.IO.Hashing"] = "11.0.1",
        };
        Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.Ordinal), packages.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.DoesNotContain("3.1.12", File.ReadAllText(Path.Combine(Root, "RanaImageTool.csproj")), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void SdkAndRestoreConfigurationAreLockedAndMatchGuide()
    {
        using JsonDocument sdk = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "global.json")));
        JsonElement sdkElement = sdk.RootElement.GetProperty("sdk");
        Assert.Equal("10.0.404", sdkElement.GetProperty("version").GetString());
        Assert.Equal("disable", sdkElement.GetProperty("rollForward").GetString());
        Assert.False(sdkElement.GetProperty("allowPrerelease").GetBoolean());

        XDocument props = LoadXml("Directory.Build.props");
        Assert.Equal("true", Property(props, "RestorePackagesWithLockFile"));

        XDocument solution = LoadXml("RanaImageTool.slnx");
        string[] projects = solution.Descendants()
            .Where(element => element.Name.LocalName == "Project")
            .Select(element => element.Attribute("Path")?.Value ?? string.Empty)
            .ToArray();
        Assert.Contains("RanaImageTool.csproj", projects);
        Assert.Contains("tests/RanaImageTool.Tests/RanaImageTool.Tests.csproj", projects);

        string mainLock = Path.Combine(Root, "packages.lock.json");
        string testLock = Path.Combine(Root, "tests", "RanaImageTool.Tests", "packages.lock.json");
        Assert.True(File.Exists(mainLock));
        Assert.True(File.Exists(testLock));

        var mainPackages = PackagingTestSupport.ReadLockPackages(mainLock).ToDictionary(item => item.Package, item => item.Version, StringComparer.Ordinal);
        foreach (var item in PackageReferences())
            Assert.Equal(item.Value, mainPackages[item.Key]);
        Assert.Equal("4.1.4", mainPackages["SixLabors.ImageSharp"]);
        Assert.Equal("0.58.0", mainPackages["Spectre.Console.Ansi"]);

        var testPackages = PackagingTestSupport.ReadLockPackages(testLock).ToDictionary(item => item.Package, item => item.Version, StringComparer.Ordinal);
        Assert.Equal("18.13.0", testPackages["Microsoft.NET.Test.Sdk"]);
        Assert.Equal("2.9.3", testPackages["xunit"]);
        Assert.Equal("4.0.2", testPackages["xunit.runner.visualstudio"]);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task IgnoreRulesExcludeLocalArtifactsButKeepShippingFiles()
    {
        string gitignore = File.ReadAllText(Path.Combine(Root, ".gitignore"));
        Assert.Contains(".docs-local/", gitignore, StringComparison.Ordinal);
        Assert.Contains(".DS_Store", gitignore, StringComparison.Ordinal);
        Assert.Contains("nupkg/", gitignore, StringComparison.Ordinal);

        foreach (string ignored in new[] { ".docs-local/review.md", ".DS_Store", "nupkg/RanaImageTool.5.2.0.nupkg" })
        {
            ProcessResult result = await PackagingTestSupport.GitAsync(Root, "check-ignore", "--no-index", "-q", ignored);
            Assert.True(result.ExitCode == 0, $"Expected to be ignored by .gitignore: {ignored}");
        }

        foreach (string kept in new[] { "LICENSE", "README.md", "THIRD-PARTY-NOTICES.md", "packages.lock.json", "tests/RanaImageTool.Tests/packages.lock.json", "sixlabors.lic" })
        {
            ProcessResult result = await PackagingTestSupport.GitAsync(Root, "check-ignore", "--no-index", "-q", kept);
            Assert.True(result.ExitCode != 0, $"Must not be ignored by .gitignore: {kept}");
        }

        Assert.Contains("*.sh text eol=lf", File.ReadAllText(Path.Combine(Root, ".gitattributes")), StringComparison.Ordinal);

        ProcessResult trackedLicense = await PackagingTestSupport.GitAsync(Root, "ls-files", "--error-unmatch", "sixlabors.lic");
        Assert.True(trackedLicense.ExitCode == 0, $"sixlabors.lic must be tracked in Git: {trackedLicense.StdErr}");

        ProcessResult trackedMacFiles = await PackagingTestSupport.GitAsync(Root, "ls-files", "--", ".DS_Store", "tests/.DS_Store", "tests/RanaImageTool.Tests/.DS_Store", ".github/.DS_Store");
        Assert.True(trackedMacFiles.ExitCode == 0);
        Assert.Equal(string.Empty, trackedMacFiles.StdOut.Trim());
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task ReadmeMatchesHelpOptionsAndCurrentContract()
    {
        string readme = File.ReadAllText(Path.Combine(Root, "README.md"));
        Assert.Contains("RanaImageTool", readme, StringComparison.Ordinal);
        Assert.Contains("Windows 与 Linux", readme, StringComparison.Ordinal);
        Assert.Contains("macOS", readme, StringComparison.Ordinal);
        Assert.Contains("72 PPI", readme, StringComparison.Ordinal);
        Assert.Contains("`-v` 只表示版本", readme, StringComparison.Ordinal);
        Assert.Contains("匹配扩展名保留", readme, StringComparison.Ordinal);
        Assert.Contains("### 进度显示", readme, StringComparison.Ordinal);
        Assert.Contains("AutoClear(true)", readme, StringComparison.Ordinal);
        Assert.Contains("不能对包含动态进度的原始流做 ANSI 剥离后与纯文本输出逐字比较", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("trans", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RanaImageTool trans", readme, StringComparison.OrdinalIgnoreCase);

        string[] unsupported =
        {
            "--jobs", "--dry-run", "--follow-symlinks", "--allow-empty",
            "--keep-original", "--delete-originals", "--overwrite", "--background",
        };
        foreach (string option in unsupported)
            Assert.DoesNotContain(option, readme, StringComparison.Ordinal);

        foreach (string required in new[]
        {
            "--memory-budget", "--include-hidden", "--verbose", "--quiet",
            "--val", "--linear", "--path", "--help", "--version",
            "64–16384", "1024", "130", "既有目标", "零写入",
        })
        {
            Assert.Contains(required, readme, StringComparison.Ordinal);
        }

        string[] commands = { "webp", "convert", "setppi", "scan" };
        var helpOptions = new HashSet<string>(StringComparer.Ordinal);
        CliResult rootHelp = await CliTestHost.RunAsync(new[] { "--help" });
        Assert.Equal(0, rootHelp.ExitCode);
        foreach (Match match in Regex.Matches(rootHelp.StdOut, @"--[a-z][a-z-]*"))
            helpOptions.Add(match.Value);

        foreach (string command in commands)
        {
            CliResult help = await CliTestHost.RunAsync(new[] { command, "--help" });
            Assert.Equal(0, help.ExitCode);
            Assert.Contains(command, help.StdOut, StringComparison.Ordinal);
            Assert.Contains("Usage:", help.StdOut, StringComparison.Ordinal);
            foreach (Match match in Regex.Matches(help.StdOut, @"--[a-z][a-z-]*"))
                helpOptions.Add(match.Value);
            Assert.Contains($"RanaImageTool {command}", help.StdOut, StringComparison.Ordinal);
        }

        foreach (string option in helpOptions)
            Assert.Contains(option, readme, StringComparison.Ordinal);

        CliResult convertHelp = await CliTestHost.RunAsync(new[] { "convert", "--help" });
        Assert.Contains("Existing targets", convertHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("never renamed or overwritten", convertHelp.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("--on-conflict", convertHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("64-16384", convertHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("Default: 1024", convertHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("Cannot combine with --quiet", convertHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("no progress", convertHelp.StdOut, StringComparison.Ordinal);

        CliResult ppiHelp = await CliTestHost.RunAsync(new[] { "setppi", "--help" });
        Assert.Contains("1 to 65535", ppiHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("Omitting the value uses 144", ppiHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("Default when --val is omitted", ppiHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("Cannot be combined with --val", ppiHelp.StdOut, StringComparison.Ordinal);

        CliResult scanHelp = await CliTestHost.RunAsync(new[] { "scan", "--help" });
        Assert.Contains("extension only", scanHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("Count includes unreadable files", scanHelp.StdOut, StringComparison.Ordinal);
        Assert.Contains("List skipped/unreadable paths", scanHelp.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void ThirdPartyNoticesCoverEveryLockedMainAndTestPackage()
    {
        var expected = new HashSet<(string, string)>();
        foreach (string lockFile in new[]
        {
            Path.Combine(Root, "packages.lock.json"),
            Path.Combine(Root, "tests", "RanaImageTool.Tests", "packages.lock.json"),
        })
        {
            foreach (var package in PackagingTestSupport.ReadLockPackages(lockFile))
                expected.Add((package.Package, package.Version));
        }

        var notices = PackagingTestSupport.ReadThirdPartyRows(Root).ToHashSet();
        foreach (var package in expected.OrderBy(item => item.Item1, StringComparer.Ordinal).ThenBy(item => item.Item2, StringComparer.Ordinal))
            Assert.Contains(package, notices);

        string text = File.ReadAllText(Path.Combine(Root, "THIRD-PARTY-NOTICES.md"));
        Assert.Contains("sixlabors.lic", text, StringComparison.Ordinal);
        Assert.Contains("Six Labors", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void ReadmeDirectDependenciesMirrorTheProject()
    {
        string readme = File.ReadAllText(Path.Combine(Root, "README.md"));
        foreach (var package in PackageReferences())
        {
            Assert.Contains($"| {package.Key} | {package.Value} |", readme, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task InformationalVersionIncludesRequiredCommitHash()
    {
        ProcessResult head = await PackagingTestSupport.GitAsync(Root, "rev-parse", "HEAD");
        Assert.Equal(0, head.ExitCode);
        string commit = head.StdOut.Trim();
        string version = RanaImageTool.RanaImageApplication.GetVersion();
        Assert.Matches(@"^5\.2\.0\+[0-9a-f]{40}$", version);
        Assert.EndsWith("+" + commit, version, StringComparison.Ordinal);
    }
}
