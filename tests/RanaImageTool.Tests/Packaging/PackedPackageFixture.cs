using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Packaging;

public sealed class PackedPackageFixture : IAsyncLifetime
{
    private readonly TempDirectory _temp = new();

    public string RepoRoot { get; } = PackagingTestSupport.FindRepoRoot();
    public string PackagePath { get; private set; } = string.Empty;
    public string PackOutput { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        string outputDirectory = _temp.CreateDirectory("package");
        ProcessResult result = await PackagingTestSupport.RunAsync(
            "dotnet",
            new[]
            {
                "pack",
                "RanaImageTool.csproj",
                "-c",
                "Release",
                "--no-restore",
                $"-p:PackageOutputPath={outputDirectory}",
                "-p:ContinuousIntegrationBuild=true",
                "-p:TreatWarningsAsErrors=true",
                "--nologo",
            },
            RepoRoot,
            new Dictionary<string, string?>
            {
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                ["DOTNET_NOLOGO"] = "1",
            });
        PackOutput = $"STDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}";
        Assert.True(result.ExitCode == 0, $"dotnet pack failed with exit {result.ExitCode}.\n{PackOutput}");

        string[] packages = Directory.GetFiles(outputDirectory, "*.nupkg");
        Assert.Single(packages);
        PackagePath = packages[0];
        Assert.True(File.Exists(PackagePath));
    }

    public Task DisposeAsync()
    {
        _temp.Dispose();
        return Task.CompletedTask;
    }
}
