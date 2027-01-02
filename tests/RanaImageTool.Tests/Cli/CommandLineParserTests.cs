using RanaImageTool.Cli;
using RanaImageTool.Models;
using RanaImageTool.Settings;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class CommandLineParserTests
{
    private const string CWD = "/tmp/rana-parser-cwd";

    [Theory]
    [InlineData("webp", CommandKind.Webp)]
    [InlineData("convert", CommandKind.Convert)]
    [InlineData("setppi", CommandKind.SetPpi)]
    [InlineData("scan", CommandKind.Scan)]
    public void ParsesSupportedCommands(string command, CommandKind expected)
    {
        var parsed = CommandLineParser.Parse([command], CWD);
        Assert.Equal(CliAction.Run, parsed.Action);
        Assert.Equal(expected, parsed.Kind);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void DefaultsUseCurrentDirectoryFailPolicyAndLinearPpi()
    {
        var parsed = CommandLineParser.Parse(["setppi"], CWD);
        var settings = Assert.IsType<PpiSettings>(parsed.Settings);
        Assert.Equal(CWD, settings.Path);
        Assert.Equal(1024, settings.MemoryBudgetMiB);
        Assert.Null(settings.FixedPpi);
        Assert.True(settings.Linear);
        Assert.False(settings.IncludeHidden);
        Assert.False(settings.Verbose);
        Assert.False(settings.Quiet);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("144")]
    [InlineData("300")]
    [InlineData("65535")]
    public void ValAcceptsRangeAndSeparateOrInlineValue(string value)
    {
        var separate = CommandLineParser.Parse(["setppi", "--val", value], CWD);
        var separateSettings = Assert.IsType<PpiSettings>(separate.Settings);
        Assert.Equal(int.Parse(value), separateSettings.FixedPpi);
        Assert.False(separateSettings.Linear);

        var inline = CommandLineParser.Parse(["setppi", $"--val={value}"], CWD);
        var inlineSettings = Assert.IsType<PpiSettings>(inline.Settings);
        Assert.Equal(int.Parse(value), inlineSettings.FixedPpi);
        Assert.False(inlineSettings.Linear);
    }

    [Fact]
    public void ValWithoutValueUses144BeforeEndOrAnotherOption()
    {
        var atEnd = CommandLineParser.Parse(["setppi", "--val"], CWD);
        var endSettings = Assert.IsType<PpiSettings>(atEnd.Settings);
        Assert.Equal(144, endSettings.FixedPpi);
        Assert.False(endSettings.Linear);

        var beforeOption = CommandLineParser.Parse(["setppi", "--val", "--quiet"], CWD);
        var beforeSettings = Assert.IsType<PpiSettings>(beforeOption.Settings);
        Assert.Equal(144, beforeSettings.FixedPpi);
        Assert.False(beforeSettings.Linear);
        Assert.True(beforeSettings.Quiet);
    }

    [Fact]
    public void LinearIsExplicitOrDefault()
    {
        var implicitLinear = CommandLineParser.Parse(["setppi"], CWD);
        var implicitSettings = Assert.IsType<PpiSettings>(implicitLinear.Settings);
        Assert.True(implicitSettings.Linear);
        Assert.Null(implicitSettings.FixedPpi);

        var explicitLinear = CommandLineParser.Parse(["setppi", "--linear"], CWD);
        var explicitSettings = Assert.IsType<PpiSettings>(explicitLinear.Settings);
        Assert.True(explicitSettings.Linear);
        Assert.Null(explicitSettings.FixedPpi);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("300x")]
    [InlineData("")]
    [InlineData("999999999999999999999999")]
    public void InvalidValValueIsUsageError(string value)
    {
        var parsed = value.Length == 0
            ? CommandLineParser.Parse(["setppi", "--val="], CWD)
            : CommandLineParser.Parse(["setppi", "--val", value], CWD);
        Assert.Equal(CliAction.Error, parsed.Action);
    }

    [Theory]
    [InlineData("setppi --val -1")]
    [InlineData("setppi --val --linear")]
    [InlineData("setppi --linear --val")]
    [InlineData("setppi --linear --val 300")]
    [InlineData("setppi --val 300 --linear")]
    public void ConflictingValAndLinearCombinationsAreRejected(string commandLine)
    {
        var parsed = CommandLineParser.Parse(commandLine.Split(' '), CWD);
        Assert.Equal(CliAction.Error, parsed.Action);
    }

    [Theory]
    [InlineData("setppi -p relative")]
    [InlineData("setppi -p=relative")]
    [InlineData("setppi --path relative")]
    [InlineData("setppi --path=relative")]
    public void PathSupportsShortLongAndInlineForms(string commandLine)
    {
        var parsed = CommandLineParser.Parse(commandLine.Split(' '), CWD);
        var settings = Assert.IsType<PpiSettings>(parsed.Settings);
        Assert.Equal("relative", settings.Path);
    }

    [Theory]
    [InlineData("64")]
    [InlineData("1024")]
    [InlineData("16384")]
    public void MemoryBudgetAcceptsBoundaries(string value)
    {
        var parsed = CommandLineParser.Parse(["convert", "--memory-budget", value], CWD);
        var settings = Assert.IsType<ImageCommandSettings>(parsed.Settings);
        Assert.Equal(int.Parse(value), settings.MemoryBudgetMiB);
    }

    [Theory]
    [InlineData("63")]
    [InlineData("16385")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("abc")]
    [InlineData("")]
    public void InvalidMemoryBudgetIsUsageError(string value)
    {
        var parsed = value.Length == 0
            ? CommandLineParser.Parse(["convert", "--memory-budget="], CWD)
            : CommandLineParser.Parse(["convert", "--memory-budget", value], CWD);
        Assert.Equal(CliAction.Error, parsed.Action);
    }

    [Theory]
    [InlineData("webp")]
    [InlineData("convert")]
    [InlineData("setppi")]
    [InlineData("scan")]
    public void AllCommandsRejectConflictPolicyOption(string command)
    {
        Assert.Equal(CliAction.Error, CommandLineParser.Parse([command, "--on-conflict", "fail"], CWD).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse([command, "--on-conflict=rename"], CWD).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse([command, "--on-conflict", "overwrite"], CWD).Action);
    }

    [Fact]
    public void ScanDoesNotAcceptBatchOnlyOptions()
    {
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["scan", "--memory-budget", "1024"], CWD).Action);
        var scan = Assert.IsType<CommonSettings>(CommandLineParser.Parse(["scan", "--include-hidden", "--verbose"], CWD).Settings);
        Assert.True(scan.IncludeHidden);
        Assert.True(scan.Verbose);
    }

    [Fact]
    public void BatchCommandsRejectPpiOnlyOptions()
    {
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["convert", "--val", "300"], CWD).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["webp", "--linear"], CWD).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["convert", "--overwrite"], CWD).Action);
    }

    [Fact]
    public void VerboseAndQuietAreMutuallyExclusive()
    {
        foreach (string command in new[] { "scan", "convert", "webp", "setppi" })
        {
            var parsed = CommandLineParser.Parse([command, "--verbose", "--quiet"], CWD);
            Assert.Equal(CliAction.Error, parsed.Action);
            Assert.Contains("--verbose", parsed.Error);
        }
    }

    [Theory]
    [InlineData("scan --bogus")]
    [InlineData("scan --Path /tmp")]
    [InlineData("scan -p")]
    [InlineData("scan --path")]
    [InlineData("scan extra")]
    [InlineData("scan -v")]
    [InlineData("SCAN")]
    [InlineData("trans")]
    [InlineData("--jobs 4")]
    [InlineData("scan --follow-symlinks")]
    [InlineData("convert --dry-run")]
    [InlineData("convert --val 300")]
    public void UnknownOrMalformedInputIsUsageError(string commandLine)
    {
        var parsed = CommandLineParser.Parse(commandLine.Split(' '), CWD);
        Assert.Equal(CliAction.Error, parsed.Action);
        Assert.False(string.IsNullOrWhiteSpace(parsed.Error));
    }

    [Fact]
    public void MissingValueForValueOptionsIsUsageError()
    {
        foreach (string option in new[] { "--path", "-p", "--memory-budget" })
        {
            var parsed = CommandLineParser.Parse(["convert", option], CWD);
            Assert.Equal(CliAction.Error, parsed.Action);
        }
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("scan --help")]
    [InlineData("setppi -h")]
    public void HelpFormsAreRecognized(string commandLine)
    {
        var parsed = CommandLineParser.Parse(commandLine.Split(' '), CWD);
        Assert.Equal(CliAction.Help, parsed.Action);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public void VersionFormsAreRecognizedAtRootOnly(string option)
    {
        Assert.Equal(CliAction.Version, CommandLineParser.Parse([option], CWD).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["scan", option], CWD).Action);
    }

    [Fact]
    public void NoArgumentsShowsRootHelp() => Assert.Equal(CliAction.Help, CommandLineParser.Parse([], CWD).Action);
}
