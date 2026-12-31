using RanaImageTool.Cli;
using RanaImageTool.Models;
using RanaImageTool.Settings;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class CommandLineParserTests
{
    private const string Cwd = "/tmp/rana-parser-cwd";

    [Theory]
    [InlineData("webp", CommandKind.Webp)]
    [InlineData("convert", CommandKind.Convert)]
    [InlineData("setppi", CommandKind.SetPpi)]
    [InlineData("scan", CommandKind.Scan)]
    public void ParsesSupportedCommands(string command, CommandKind expected)
    {
        ParsedInvocation parsed = CommandLineParser.Parse([command], Cwd);
        Assert.Equal(CliAction.Run, parsed.Action);
        Assert.Equal(expected, parsed.Kind);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void DefaultsUseCurrentDirectoryFailPolicyAndLinearPpi()
    {
        ParsedInvocation parsed = CommandLineParser.Parse(["setppi"], Cwd);
        var settings = Assert.IsType<PpiSettings>(parsed.Settings);
        Assert.Equal(Cwd, settings.Path);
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
        ParsedInvocation separate = CommandLineParser.Parse(["setppi", "--val", value], Cwd);
        var separateSettings = Assert.IsType<PpiSettings>(separate.Settings);
        Assert.Equal(int.Parse(value), separateSettings.FixedPpi);
        Assert.False(separateSettings.Linear);

        ParsedInvocation inline = CommandLineParser.Parse(["setppi", $"--val={value}"], Cwd);
        var inlineSettings = Assert.IsType<PpiSettings>(inline.Settings);
        Assert.Equal(int.Parse(value), inlineSettings.FixedPpi);
        Assert.False(inlineSettings.Linear);
    }

    [Fact]
    public void ValWithoutValueUses144BeforeEndOrAnotherOption()
    {
        ParsedInvocation atEnd = CommandLineParser.Parse(["setppi", "--val"], Cwd);
        var endSettings = Assert.IsType<PpiSettings>(atEnd.Settings);
        Assert.Equal(144, endSettings.FixedPpi);
        Assert.False(endSettings.Linear);

        ParsedInvocation beforeOption = CommandLineParser.Parse(["setppi", "--val", "--quiet"], Cwd);
        var beforeSettings = Assert.IsType<PpiSettings>(beforeOption.Settings);
        Assert.Equal(144, beforeSettings.FixedPpi);
        Assert.False(beforeSettings.Linear);
        Assert.True(beforeSettings.Quiet);
    }

    [Fact]
    public void LinearIsExplicitOrDefault()
    {
        ParsedInvocation implicitLinear = CommandLineParser.Parse(["setppi"], Cwd);
        var implicitSettings = Assert.IsType<PpiSettings>(implicitLinear.Settings);
        Assert.True(implicitSettings.Linear);
        Assert.Null(implicitSettings.FixedPpi);

        ParsedInvocation explicitLinear = CommandLineParser.Parse(["setppi", "--linear"], Cwd);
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
        ParsedInvocation parsed = value.Length == 0
            ? CommandLineParser.Parse(["setppi", "--val="], Cwd)
            : CommandLineParser.Parse(["setppi", "--val", value], Cwd);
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
        ParsedInvocation parsed = CommandLineParser.Parse(commandLine.Split(' '), Cwd);
        Assert.Equal(CliAction.Error, parsed.Action);
    }

    [Theory]
    [InlineData("setppi -p relative")]
    [InlineData("setppi -p=relative")]
    [InlineData("setppi --path relative")]
    [InlineData("setppi --path=relative")]
    public void PathSupportsShortLongAndInlineForms(string commandLine)
    {
        ParsedInvocation parsed = CommandLineParser.Parse(commandLine.Split(' '), Cwd);
        var settings = Assert.IsType<PpiSettings>(parsed.Settings);
        Assert.Equal("relative", settings.Path);
    }

    [Theory]
    [InlineData("64")]
    [InlineData("1024")]
    [InlineData("16384")]
    public void MemoryBudgetAcceptsBoundaries(string value)
    {
        ParsedInvocation parsed = CommandLineParser.Parse(["convert", "--memory-budget", value], Cwd);
        var settings = Assert.IsType<BatchSettings>(parsed.Settings);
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
        ParsedInvocation parsed = value.Length == 0
            ? CommandLineParser.Parse(["convert", "--memory-budget="], Cwd)
            : CommandLineParser.Parse(["convert", "--memory-budget", value], Cwd);
        Assert.Equal(CliAction.Error, parsed.Action);
    }

    [Theory]
    [InlineData("fail", ConflictPolicy.Fail)]
    [InlineData("rename", ConflictPolicy.Rename)]
    [InlineData("overwrite", ConflictPolicy.Overwrite)]
    public void ConflictModesAreAccepted(string mode, ConflictPolicy expected)
    {
        ParsedInvocation parsed = CommandLineParser.Parse(["convert", "--on-conflict", mode], Cwd);
        var settings = Assert.IsType<BatchSettings>(parsed.Settings);
        Assert.Equal(expected, settings.OnConflict);
    }

    [Theory]
    [InlineData("Fail")]
    [InlineData("RENAME")]
    [InlineData("bad")]
    [InlineData("")]
    public void InvalidConflictModeIsUsageError(string mode)
    {
        ParsedInvocation parsed = CommandLineParser.Parse(["convert", "--on-conflict", mode], Cwd);
        Assert.Equal(CliAction.Error, parsed.Action);
    }

    [Fact]
    public void ScanDoesNotAcceptBatchOnlyOptions()
    {
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["scan", "--on-conflict", "fail"], Cwd).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["scan", "--memory-budget", "1024"], Cwd).Action);
        var scan = Assert.IsType<CommonSettings>(CommandLineParser.Parse(["scan", "--include-hidden", "--verbose"], Cwd).Settings);
        Assert.True(scan.IncludeHidden);
        Assert.True(scan.Verbose);
    }

    [Fact]
    public void SetPpiDoesNotAcceptConflictPolicyOption()
    {
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["setppi", "--on-conflict", "fail"], Cwd).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["setppi", "--on-conflict=rename"], Cwd).Action);
    }

    [Fact]
    public void BatchCommandsRejectPpiOnlyOptions()
    {
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["convert", "--val", "300"], Cwd).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["webp", "--linear"], Cwd).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["convert", "--overwrite"], Cwd).Action);
    }

    [Fact]
    public void VerboseAndQuietAreMutuallyExclusive()
    {
        foreach (string command in new[] { "scan", "convert", "webp", "setppi" })
        {
            ParsedInvocation parsed = CommandLineParser.Parse([command, "--verbose", "--quiet"], Cwd);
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
        ParsedInvocation parsed = CommandLineParser.Parse(commandLine.Split(' '), Cwd);
        Assert.Equal(CliAction.Error, parsed.Action);
        Assert.False(string.IsNullOrWhiteSpace(parsed.Error));
    }

    [Fact]
    public void MissingValueForValueOptionsIsUsageError()
    {
        foreach (string option in new[] { "--path", "-p", "--on-conflict", "--memory-budget" })
        {
            ParsedInvocation parsed = CommandLineParser.Parse(["convert", option], Cwd);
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
        ParsedInvocation parsed = CommandLineParser.Parse(commandLine.Split(' '), Cwd);
        Assert.Equal(CliAction.Help, parsed.Action);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public void VersionFormsAreRecognizedAtRootOnly(string option)
    {
        Assert.Equal(CliAction.Version, CommandLineParser.Parse([option], Cwd).Action);
        Assert.Equal(CliAction.Error, CommandLineParser.Parse(["scan", option], Cwd).Action);
    }

    [Fact]
    public void NoArgumentsShowsRootHelp()
    {
        Assert.Equal(CliAction.Help, CommandLineParser.Parse([], Cwd).Action);
    }
}
