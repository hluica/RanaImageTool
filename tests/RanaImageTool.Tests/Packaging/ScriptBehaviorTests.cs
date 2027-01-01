using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Packaging;

public sealed class ScriptBehaviorTests
{
    private static readonly string Root = PackagingTestSupport.FindRepoRoot();

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task LicenseScriptAcceptsCurrentKeyAndNeverPrintsTheSecret()
    {
        if (OperatingSystem.IsWindows())
            return;

        string script = Path.Combine(Root, "scripts", "check-sixlabors-license.sh");
        string licensePath = Path.Combine(Root, "sixlabors.lic");
        string license = File.ReadAllText(licensePath);
        Match keyMatch = Regex.Match(license, @"(?:^|;)Key=([^;\r\n]+)");
        Assert.True(keyMatch.Success && keyMatch.Groups[1].Value.Length > 10);
        string secret = keyMatch.Groups[1].Value;

        ProcessResult current = await PackagingTestSupport.BashAsync(Root, script, licensePath);
        Assert.True(current.ExitCode == 0, $"Current committed license should be valid.\n{current.StdOut}\n{current.StdErr}");
        Assert.Contains("2028-03-30T13:58:23Z", current.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, current.StdOut + current.StdErr, StringComparison.Ordinal);

        using var temp = new TempDirectory();
        string secretValue = "this-is-not-a-real-key-secret-value";
        string expired = Path.Combine(temp.Root, "expired.lic");
        File.WriteAllText(expired, $"Id=fake;Kind=fake;ExpiryDateUtc=2000-01-01T00:00:00Z;Key={secretValue}");
        ProcessResult expiredResult = await PackagingTestSupport.BashAsync(Root, script, expired);
        Assert.NotEqual(0, expiredResult.ExitCode);
        Assert.Contains("expired", expiredResult.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretValue, expiredResult.StdOut + expiredResult.StdErr, StringComparison.Ordinal);

        string invalid = Path.Combine(temp.Root, "invalid.lic");
        File.WriteAllText(invalid, $"Id=fake;ExpiryDateUtc=not-a-date;Key={secretValue}");
        ProcessResult invalidResult = await PackagingTestSupport.BashAsync(Root, script, invalid);
        Assert.NotEqual(0, invalidResult.ExitCode);
        Assert.DoesNotContain(secretValue, invalidResult.StdOut + invalidResult.StdErr, StringComparison.Ordinal);

        string withinWindow = DateTimeOffset.UtcNow.AddDays(30).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string warning = Path.Combine(temp.Root, "warning.lic");
        File.WriteAllText(warning, $"Id=fake;Kind=fake;ExpiryDateUtc={withinWindow};Key={secretValue}");
        ProcessResult warningResult = await PackagingTestSupport.BashAsync(Root, script, warning);
        Assert.True(warningResult.ExitCode == 0, $"License inside warning window must still pass.\n{warningResult.StdOut}\n{warningResult.StdErr}");
        Assert.Contains("::warning::", warningResult.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(secretValue, warningResult.StdOut + warningResult.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task ReleaseTagScriptRequiresAnnotatedTagWithMatchingVersionAndHead()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        string script = Path.Combine(Root, "scripts", "verify-release-tag.sh");
        File.WriteAllText(Path.Combine(temp.Root, "RanaImageTool.csproj"),
            "<Project><PropertyGroup><Version>5.2.0</Version></PropertyGroup></Project>");

        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "init", "--quiet")).ExitCode);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "config", "user.name", "RanaImageTool Tests")).ExitCode);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "config", "user.email", "tests@example.invalid")).ExitCode);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "config", "commit.gpgSign", "false")).ExitCode);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "config", "tag.gpgSign", "false")).ExitCode);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "add", "RanaImageTool.csproj")).ExitCode);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "commit", "-m", "initial", "--quiet")).ExitCode);

        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "tag", "v5.2.0")).ExitCode);
        ProcessResult lightweight = await PackagingTestSupport.RunAsync("bash", new[] { script, "v5.2.0" }, temp.Root);
        Assert.NotEqual(0, lightweight.ExitCode);
        Assert.Contains("annotated tag", lightweight.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "tag", "-d", "v5.2.0")).ExitCode);

        Assert.Equal(0, (await PackagingTestSupport.GitAsync(temp.Root, "tag", "-a", "v5.2.0", "-m", "release")).ExitCode);
        ProcessResult annotated = await PackagingTestSupport.RunAsync("bash", new[] { script, "v5.2.0" }, temp.Root);
        Assert.True(annotated.ExitCode == 0, $"Annotated matching tag should pass.\n{annotated.StdOut}\n{annotated.StdErr}");
        Assert.Contains("matches project version 5.2.0", annotated.StdOut, StringComparison.Ordinal);

        ProcessResult mismatch = await PackagingTestSupport.RunAsync("bash", new[] { script, "v5.0.2" }, temp.Root);
        Assert.NotEqual(0, mismatch.ExitCode);
        Assert.Contains("does not match project version", mismatch.StdErr, StringComparison.Ordinal);

        ProcessResult uppercase = await PackagingTestSupport.RunAsync("bash", new[] { script, "V5.2.0" }, temp.Root);
        Assert.NotEqual(0, uppercase.ExitCode);
        Assert.Contains("lowercase 'v'", uppercase.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Packaging")]
    public async Task VulnerabilityAuditScriptFailsWhenEitherProjectHasAnAdvisoryAndPassesClean()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        temp.CreateTextFile("RanaImageTool.csproj", "<Project />");
        temp.CreateTextFile("tests/RanaImageTool.Tests/RanaImageTool.Tests.csproj", "<Project />");
        string script = Path.Combine(Root, "scripts", "check-vulnerabilities.sh");

        ProcessResult clean = await Task.Run(() => PackagingTestSupport.RunBashWithFakeDotnet(temp.Root, script, vulnerable: false));
        Assert.True(clean.ExitCode == 0, $"Clean audit should pass.\n{clean.StdOut}\n{clean.StdErr}");
        Assert.Contains("completed for 2 project(s)", clean.StdOut, StringComparison.Ordinal);

        ProcessResult vulnerable = await Task.Run(() => PackagingTestSupport.RunBashWithFakeDotnet(temp.Root, script, vulnerable: true));
        Assert.NotEqual(0, vulnerable.ExitCode);
        Assert.Contains("Fake.Package", vulnerable.StdErr, StringComparison.Ordinal);
        Assert.Contains("https://example.invalid/advisory", vulnerable.StdErr, StringComparison.Ordinal);
    }
}
