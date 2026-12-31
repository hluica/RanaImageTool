using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Packaging;

public sealed class PackageArtifactTests(PackedPackageFixture package) : IClassFixture<PackedPackageFixture>
{
    private static readonly string Root = PackagingTestSupport.FindRepoRoot();
    private readonly PackedPackageFixture _package = package;

    private static string ChildValue(XElement parent, string name)
        => parent.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim() ?? string.Empty;

    [Fact]
    [Trait("Category", "Packaging")]
    public void PackageContainsRequiredFilesToolAssetsAndNoForbiddenRepositoryFiles()
    {
        IReadOnlyList<string> names = PackagingTestSupport.ReadZipEntryNames(_package.PackagePath);
        var set = names.ToHashSet(StringComparer.Ordinal);
        foreach (string required in new[]
        {
            "LICENSE", "README.md", "THIRD-PARTY-NOTICES.md",
            "tools/net10.0/any/DotnetToolSettings.xml",
            "tools/net10.0/any/RanaImageTool.deps.json",
            "tools/net10.0/any/RanaImageTool.dll",
        })
        {
            Assert.Contains(required, set);
            Assert.True(new FileInfo(_package.PackagePath).Length > 0);
        }

        foreach (string name in names)
        {
            Assert.DoesNotContain("sixlabors.lic", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".docs-local", name, StringComparison.Ordinal);
            Assert.DoesNotContain("RanaImageTool.Tests", name, StringComparison.Ordinal);
            Assert.False(name.StartsWith("tests/", StringComparison.Ordinal));
        }

        foreach (string required in new[] { "LICENSE", "README.md", "THIRD-PARTY-NOTICES.md" })
        {
            using ZipArchive archive = ZipFile.OpenRead(_package.PackagePath);
            ZipArchiveEntry entry = archive.GetEntry(required)!;
            Assert.True(entry.Length > 0, $"Package entry must not be empty: {required}");
        }
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task NuspecMatchesMetadataAndRepositoryCommit()
    {
        string head = await PackagingTestSupport.GitHeadAsync(Root);
        Assert.Matches(@"^[0-9a-f]{40}$", head);
        string nuspec = PackagingTestSupport.ReadZipText(_package.PackagePath, "RanaImageTool.nuspec");
        XDocument document = XDocument.Parse(nuspec);
        XElement metadata = document.Root!.Elements().Single(element => element.Name.LocalName == "metadata");
        Assert.Equal("RanaImageTool", ChildValue(metadata, "id"));
        Assert.Equal("5.0.0", ChildValue(metadata, "version"));
        Assert.Equal("hluica", ChildValue(metadata, "authors"));
        Assert.Equal(
            "A .NET CLI for batch image scanning, JPEG/WebP to PNG conversion, and PPI metadata editing.",
            ChildValue(metadata, "description"));
        Assert.Equal("https://github.com/hluica/RanaImageTool", ChildValue(metadata, "projectUrl"));
        Assert.Equal("README.md", ChildValue(metadata, "readme"));

        XElement license = metadata.Elements().Single(element => element.Name.LocalName == "license");
        Assert.Equal("MIT", license.Value.Trim());
        Assert.Equal("expression", license.Attribute("type")?.Value);

        XElement repository = metadata.Elements().Single(element => element.Name.LocalName == "repository");
        Assert.Equal("git", repository.Attribute("type")?.Value);
        Assert.Equal("https://github.com/hluica/RanaImageTool.git", repository.Attribute("url")?.Value);
        Assert.Equal(head, repository.Attribute("commit")?.Value);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void DepsJsonContainsExactTargetDependencyVersions()
    {
        string depsText = PackagingTestSupport.ReadZipText(_package.PackagePath, "tools/net10.0/any/RanaImageTool.deps.json");
        using JsonDocument deps = JsonDocument.Parse(depsText);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string section in new[] { "targets", "libraries" })
        {
            if (!deps.RootElement.TryGetProperty(section, out JsonElement values))
                continue;
            foreach (JsonProperty target in values.EnumerateObject())
            {
                foreach (JsonProperty library in target.Value.EnumerateObject())
                {
                    if (library.Name.Contains('/', StringComparison.Ordinal))
                        keys.Add(library.Name);
                }
            }
        }

        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ExifLibNet"] = "2.1.4",
            ["Microsoft.Extensions.DependencyInjection"] = "11.0.1",
            ["Microsoft.Extensions.DependencyInjection.Abstractions"] = "11.0.1",
            ["Microsoft.IO.RecyclableMemoryStream"] = "4.0.1",
            ["SixLabors.ImageSharp"] = "4.1.4",
            ["Spectre.Console"] = "0.58.0",
            ["Spectre.Console.Cli"] = "0.58.0",
            ["Spectre.Console.Ansi"] = "0.58.0",
            ["System.IO.Hashing"] = "11.0.1",
        };
        foreach (var pair in expected)
            Assert.Contains($"{pair.Key}/{pair.Value}", keys);

        Assert.DoesNotContain(keys, key => key.StartsWith("SixLabors.ImageSharp/3.", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task VerifyNupkgScriptAcceptsRealPackageAndRejectsWrongIdentity()
    {
        if (OperatingSystem.IsWindows())
            return;

        string script = Path.Combine(Root, "scripts", "verify-nupkg.sh");
        string head = await PackagingTestSupport.GitHeadAsync(Root);
        ProcessResult accepted = await PackagingTestSupport.BashAsync(Root, script, _package.PackagePath, "5.0.0", head);
        Assert.True(accepted.ExitCode == 0, $"verify-nupkg.sh should accept the packed artifact.\n{accepted.StdOut}\n{accepted.StdErr}");
        Assert.Contains("verified: id=RanaImageTool version=5.0.0", accepted.StdOut, StringComparison.Ordinal);

        ProcessResult wrongVersion = await PackagingTestSupport.BashAsync(Root, script, _package.PackagePath, "5.0.1", head);
        Assert.NotEqual(0, wrongVersion.ExitCode);
        Assert.Contains("version", wrongVersion.StdErr, StringComparison.OrdinalIgnoreCase);

        ProcessResult wrongCommit = await PackagingTestSupport.BashAsync(Root, script, _package.PackagePath, "5.0.0", new string('0', 40));
        Assert.NotEqual(0, wrongCommit.ExitCode);
        Assert.Contains("commit", wrongCommit.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task VerifyNupkgScriptRejectsMissingRootFileOrLicenseLeak()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        string script = Path.Combine(Root, "scripts", "verify-nupkg.sh");
        string head = await PackagingTestSupport.GitHeadAsync(Root);

        string missingReadme = Path.Combine(temp.Root, "missing-readme.nupkg");
        File.Copy(_package.PackagePath, missingReadme);
        using (ZipArchive archive = ZipFile.Open(missingReadme, ZipArchiveMode.Update))
            archive.GetEntry("README.md")!.Delete();
        ProcessResult missingResult = await PackagingTestSupport.BashAsync(Root, script, missingReadme, "5.0.0", head);
        Assert.NotEqual(0, missingResult.ExitCode);
        Assert.Contains("README.md", missingResult.StdErr, StringComparison.Ordinal);

        string leakedLicense = Path.Combine(temp.Root, "leaked-license.nupkg");
        File.Copy(_package.PackagePath, leakedLicense);
        using (ZipArchive archive = ZipFile.Open(leakedLicense, ZipArchiveMode.Update))
        {
            ZipArchiveEntry entry = archive.CreateEntry("sixlabors.lic");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("secret-key-must-not-ship");
        }

        ProcessResult leakedResult = await PackagingTestSupport.BashAsync(Root, script, leakedLicense, "5.0.0", head);
        Assert.NotEqual(0, leakedResult.ExitCode);
        Assert.Contains("sixlabors.lic", leakedResult.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void DotnetToolSettingsIdentifiesTheToolCommand()
    {
        string settings = PackagingTestSupport.ReadZipText(_package.PackagePath, "tools/net10.0/any/DotnetToolSettings.xml");
        XDocument document = XDocument.Parse(settings);
        Assert.Equal("DotNetCliTool", document.Root?.Name.LocalName);
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "Command"
            && element.Attribute("Name")?.Value == "RanaImageTool");
    }
}
