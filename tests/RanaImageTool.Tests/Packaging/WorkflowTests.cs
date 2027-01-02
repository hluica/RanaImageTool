using System.Text;
using System.Text.RegularExpressions;

namespace RanaImageTool.Tests.Packaging;

public sealed class WorkflowTests
{
    private static readonly string Root = PackagingTestSupport.FindRepoRoot();

    private static string Read(string relativePath)
        => PackagingTestSupport.NormalizeNewlines(File.ReadAllText(Path.Combine(Root, relativePath)));

    private static readonly IReadOnlyDictionary<string, string> PinnedActions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["actions/checkout"] = "3d3c42e5aac5ba805825da76410c181273ba90b1",
        ["actions/setup-dotnet"] = "0f4a354dd5547a28c70b7853dbd95d5b67886e73",
        ["actions/upload-artifact"] = "cf430e030ddbb5b0abf93d22962f4752f3646cd9",
        ["actions/download-artifact"] = "9000827ccba6bdab643e8b6fd33ac0654aef8333",
        ["softprops/action-gh-release"] = "4b16ca36ffa01f3b44351ceb81325d21f48602d5",
    };

    [Fact]
    [Trait("Category", "Packaging")]
    public void WorkflowActionsArePinnedToTheRequiredFullShas()
    {
        string combined = Read(".github/workflows/ci.yml") + "\n" + Read(".github/workflows/release.yml");
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(combined, @"uses:\s*([^\s#]+)"))
        {
            string reference = match.Groups[1].Value;
            int at = reference.LastIndexOf('@');
            Assert.True(at > 0, $"Action reference is missing a pinned SHA: {reference}");
            string action = reference[..at];
            string sha = reference[(at + 1)..];
            Assert.Matches(@"^[0-9a-f]{40}$", sha);
            Assert.True(PinnedActions.TryGetValue(action, out string? expected), $"Unexpected action '{action}'.");
            Assert.Equal(expected, sha);
            _ = used.Add(action);
        }

        Assert.Equal(PinnedActions.Keys.OrderBy(key => key, StringComparer.Ordinal), used.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void CiWorkflowRunsWindowsLinuxAndPerformanceWithRequiredCommands()
    {
        string ci = Read(".github/workflows/ci.yml");
        Assert.Contains("name: CI", ci, StringComparison.Ordinal);
        Assert.Matches(@"on:\s*\n\s*push:\s*\n\s*pull_request:", ci);
        Assert.Contains("permissions:\n  contents: read", ci, StringComparison.Ordinal);
        Assert.Contains("name: Test (${{ matrix.os }})", ci, StringComparison.Ordinal);
        Assert.Contains("windows-latest", ci, StringComparison.Ordinal);
        Assert.Contains("ubuntu-latest", ci, StringComparison.Ordinal);
        Assert.DoesNotContain("macos", ci, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("name: Linux Performance", ci, StringComparison.Ordinal);
        Assert.Contains("dotnet restore RanaImageTool.slnx --locked-mode", ci, StringComparison.Ordinal);
        Assert.Contains("dotnet build RanaImageTool.slnx -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true", ci, StringComparison.Ordinal);
        Assert.Contains("if: runner.os == 'Linux'", ci, StringComparison.Ordinal);
        Assert.Contains("shell: bash", ci, StringComparison.Ordinal);
        Assert.Contains("bash scripts/check-vulnerabilities.sh", ci, StringComparison.Ordinal);
        Assert.Contains("filter \"Category!=Performance\"", ci, StringComparison.Ordinal);
        Assert.Contains("sudo apt-get update && sudo apt-get install -y time", ci, StringComparison.Ordinal);
        Assert.Contains("filter \"Category=Performance\"", ci, StringComparison.Ordinal);
        Assert.Contains("persist-credentials: false", ci, StringComparison.Ordinal);
        Assert.Equal(CountOccurrences(ci, "actions/checkout@"), CountOccurrences(ci, "persist-credentials: false"));
        Assert.Equal(CountOccurrences(ci, "actions/checkout@"), CountOccurrences(ci, "global-json-file: global.json"));
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void CiAndReleaseWorkflowsVerifyFormattingOnLinuxBeforeBuild()
    {
        string expectedStep =
            "      - name: Verify formatting\n" +
            "        if: runner.os == 'Linux'\n" +
            "        run: dotnet format RanaImageTool.slnx --no-restore --verify-no-changes --verbosity diagnostic\n";

        foreach (string path in new[] { ".github/workflows/ci.yml", ".github/workflows/release.yml" })
        {
            string workflow = Read(path);
            Assert.Equal(1, CountOccurrences(workflow, "name: Verify formatting"));
            Assert.Contains(expectedStep, workflow, StringComparison.Ordinal);

            string testJob = JobSection(workflow, "test");
            int restore = testJob.IndexOf("dotnet restore RanaImageTool.slnx --locked-mode", StringComparison.Ordinal);
            int format = testJob.IndexOf(expectedStep, StringComparison.Ordinal);
            int build = testJob.IndexOf("dotnet build RanaImageTool.slnx -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true", StringComparison.Ordinal);
            Assert.True(restore >= 0 && format > restore && build > format, $"Formatting check must run after restore and before build in {path}.");
        }

        string readme = Read("README.md");
        Assert.Contains("dotnet format RanaImageTool.slnx --no-restore --verify-no-changes", readme, StringComparison.Ordinal);
        Assert.Contains("校验代码格式", readme, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void ReleaseWorkflowIsTagOnlyWithSshSignatureAndNoNugetPublishing()
    {
        string release = Read(".github/workflows/release.yml");
        Assert.Contains("name: Release", release, StringComparison.Ordinal);
        Assert.Matches(@"on:\s*\n\s*push:\s*\n\s*tags:\s*\n\s*-\s*'v\*'", release);
        Assert.DoesNotContain("workflow_dispatch", release, StringComparison.Ordinal);
        Assert.DoesNotContain("pull_request", release, StringComparison.Ordinal);
        Assert.DoesNotContain("branches:", release, StringComparison.Ordinal);
        Assert.DoesNotContain("nuget push", release, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dotnet nuget", release, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permissions:\n  contents: read", release, StringComparison.Ordinal);
        Assert.Contains("name: Test (${{ matrix.os }})", release, StringComparison.Ordinal);
        Assert.Contains("name: Linux Performance", release, StringComparison.Ordinal);
        Assert.Contains("name: Package and verify", release, StringComparison.Ordinal);
        Assert.Contains("name: Create GitHub Release", release, StringComparison.Ordinal);
        Assert.Contains("windows-latest", release, StringComparison.Ordinal);
        Assert.Contains("ubuntu-latest", release, StringComparison.Ordinal);
        Assert.DoesNotContain("macos", release, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CountOccurrences(release, "actions/checkout@"), CountOccurrences(release, "persist-credentials: false"));

        string package = JobSection(release, "package");
        string publish = JobSection(release, "release");
        Assert.Contains("needs: [test, performance]", package, StringComparison.Ordinal);
        Assert.Contains("contents: read", package, StringComparison.Ordinal);
        Assert.Contains("fetch-depth: 0", package, StringComparison.Ordinal);
        Assert.Contains("bash scripts/verify-release-tag.sh \"$GITHUB_REF_NAME\"", package, StringComparison.Ordinal);
        Assert.Contains("bash scripts/check-sixlabors-license.sh sixlabors.lic", package, StringComparison.Ordinal);
        Assert.Contains("GITHUB_TOKEN: ${{ github.token }}", package, StringComparison.Ordinal);
        Assert.Contains("https://api.github.com/repos/$GITHUB_REPOSITORY/git/tags/$tag_sha", package, StringComparison.Ordinal);
        Assert.Contains("verification.get(\"verified\") is not True", package, StringComparison.Ordinal);
        Assert.Contains("verification.get(\"reason\") != \"valid\"", package, StringComparison.Ordinal);
        Assert.DoesNotContain("allowed_signers", release, StringComparison.Ordinal);
        Assert.DoesNotContain("release-signing-key", release, StringComparison.Ordinal);
        Assert.DoesNotContain("gpg.format", release, StringComparison.Ordinal);
        Assert.DoesNotContain("git verify-tag", release, StringComparison.Ordinal);
        Assert.DoesNotContain("gpg --import", release, StringComparison.Ordinal);
        Assert.DoesNotContain("gpg --batch --import", release, StringComparison.Ordinal);
        Assert.DoesNotContain("release-signing-key.asc", release, StringComparison.Ordinal);
        Assert.Contains("dotnet restore RanaImageTool.slnx --locked-mode", package, StringComparison.Ordinal);
        Assert.Contains("dotnet pack RanaImageTool.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true", package, StringComparison.Ordinal);
        Assert.Contains("bash scripts/verify-nupkg.sh nupkg/RanaImageTool.5.2.2.nupkg 5.2.2 \"$GITHUB_SHA\"", package, StringComparison.Ordinal);
        Assert.Contains("sha256sum RanaImageTool.5.2.2.nupkg", package, StringComparison.Ordinal);
        Assert.Contains("sha256sum -c RanaImageTool.5.2.2.nupkg.sha256", package, StringComparison.Ordinal);
        Assert.Contains("actions/upload-artifact@cf430e030ddbb5b0abf93d22962f4752f3646cd9", package, StringComparison.Ordinal);

        int verifyTag = package.IndexOf("scripts/verify-release-tag.sh", StringComparison.Ordinal);
        int license = package.IndexOf("scripts/check-sixlabors-license.sh", StringComparison.Ordinal);
        int signature = package.IndexOf("git/tags/$tag_sha", StringComparison.Ordinal);
        int pack = package.IndexOf("dotnet pack RanaImageTool.csproj", StringComparison.Ordinal);
        int verifyPackage = package.IndexOf("scripts/verify-nupkg.sh", StringComparison.Ordinal);
        int checksum = package.IndexOf("sha256sum -c RanaImageTool.5.2.2.nupkg.sha256", StringComparison.Ordinal);
        int upload = package.IndexOf("actions/upload-artifact@", StringComparison.Ordinal);
        Assert.True(verifyTag >= 0 && license > verifyTag && signature > license && pack > signature && verifyPackage > pack && checksum > verifyPackage && upload > checksum);

        Assert.Contains("needs: package", publish, StringComparison.Ordinal);
        Assert.Contains("contents: write", publish, StringComparison.Ordinal);
        Assert.Contains("actions/download-artifact@9000827ccba6bdab643e8b6fd33ac0654aef8333", publish, StringComparison.Ordinal);
        Assert.Contains("sha256sum -c RanaImageTool.5.2.2.nupkg.sha256", publish, StringComparison.Ordinal);
        Assert.Contains("softprops/action-gh-release@4b16ca36ffa01f3b44351ceb81325d21f48602d5", publish, StringComparison.Ordinal);
        Assert.Contains("tag_name: ${{ github.ref_name }}", publish, StringComparison.Ordinal);
        Assert.Contains("fail_on_unmatched_files: true", publish, StringComparison.Ordinal);
        Assert.Contains("release-assets/RanaImageTool.5.2.2.nupkg", publish, StringComparison.Ordinal);
        Assert.Contains("release-assets/RanaImageTool.5.2.2.nupkg.sha256", publish, StringComparison.Ordinal);

        string readme = Read("README.md");
        Assert.Contains("`Test (windows-latest)`", readme, StringComparison.Ordinal);
        Assert.Contains("`Test (ubuntu-latest)`", readme, StringComparison.Ordinal);
        Assert.Contains("`Linux Performance`", readme, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void ReleaseWorkflowAndDocsUseGitHubVerifiedSshTags()
    {
        Assert.False(File.Exists(Path.Combine(Root, "scripts", "release-signing-key.pub")));
        Assert.False(File.Exists(Path.Combine(Root, "scripts", "allowed_signers")));
        Assert.False(File.Exists(Path.Combine(Root, "scripts", "release-signing-key.asc")));

        string readme = Read("README.md");
        Assert.Contains("GitHub API", readme, StringComparison.Ordinal);
        Assert.Contains("`verification`", readme, StringComparison.Ordinal);
        Assert.Contains("`verified == true`", readme, StringComparison.Ordinal);
        Assert.Contains("`reason == valid`", readme, StringComparison.Ordinal);
        Assert.Contains("git tag -s", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("allowed_signers", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("release-signing-key", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gpg --import", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("gpg.format=ssh", readme, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void DependabotChecksNugetAndActionsWeekly()
    {
        string dependabot = Read(".github/dependabot.yml");
        Assert.Contains("version: 2", dependabot, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(dependabot, "package-ecosystem: nuget"));
        Assert.Contains("package-ecosystem: github-actions", dependabot, StringComparison.Ordinal);
        Assert.Equal(3, CountOccurrences(dependabot, "interval: weekly"));
        Assert.Contains("directory: /", dependabot, StringComparison.Ordinal);
        Assert.Contains("directory: /tests/RanaImageTool.Tests", dependabot, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void ScriptsExistHaveLfEndingsAndExecutableMode()
    {
        string[] scripts =
        [
            "scripts/check-sixlabors-license.sh",
            "scripts/check-vulnerabilities.sh",
            "scripts/verify-release-tag.sh",
            "scripts/verify-nupkg.sh",
        ];
        foreach (string script in scripts)
        {
            string path = Path.Combine(Root, script);
            Assert.True(File.Exists(path), $"Missing script: {script}");
            byte[] bytes = File.ReadAllBytes(path);
            Assert.False(ContainsCrlf(bytes), $"Script must use LF line endings: {script}");
            string text = Encoding.UTF8.GetString(bytes);
            Assert.StartsWith("#!/usr/bin/env bash", text, StringComparison.Ordinal);
            Assert.True(PackagingTestSupport.IsUnixExecutable(path), $"Script must be executable: {script}");
        }

        Assert.False(File.Exists(Path.Combine(Root, ".github", "workflows", "dotnet.yml")));
        Assert.Contains("*.sh text eol=lf", Read(".gitattributes"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public void VulnerabilityAuditScriptTargetsBothProjectsAndDoesNotNeedJq()
    {
        string text = Read("scripts/check-vulnerabilities.sh");
        Assert.Contains("RanaImageTool.csproj", text, StringComparison.Ordinal);
        Assert.Contains("tests/RanaImageTool.Tests/RanaImageTool.Tests.csproj", text, StringComparison.Ordinal);
        Assert.Contains("--vulnerable --include-transitive --format json", text, StringComparison.Ordinal);
        Assert.Contains("python3", text, StringComparison.Ordinal);
        Assert.DoesNotContain("jq", text, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static bool ContainsCrlf(byte[] bytes)
    {
        for (int i = 1; i < bytes.Length; i++)
        {
            if (bytes[i - 1] == (byte)'\r' && bytes[i] == (byte)'\n')
                return true;
        }

        return false;
    }

    private static string JobSection(string workflow, string jobName)
    {
        string marker = "  " + jobName + ":";
        int start = workflow.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Job '{jobName}' was not found.");
        var next = Regex.Match(workflow[(start + marker.Length)..], @"(?m)^  [a-zA-Z0-9_-]+:");
        return next.Success
            ? workflow.Substring(start, marker.Length + next.Index)
            : workflow[start..];
    }
}
