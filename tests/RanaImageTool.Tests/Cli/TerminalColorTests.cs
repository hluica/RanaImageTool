using System.Text.RegularExpressions;

using RanaImageTool.Services;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class TerminalColorTests
{
    private static readonly Regex AnsiStyle = new("\u001b\\[[0-9;]*m", RegexOptions.CultureInvariant);

    [Theory]
    [InlineData(false, null, "xterm-256color", false)]
    [InlineData(true, null, "xterm-256color", true)]
    [InlineData(true, "", "xterm-256color", true)]
    [InlineData(true, "1", "xterm-256color", false)]
    [InlineData(true, "anything", "xterm-256color", false)]
    [InlineData(true, null, "dumb", false)]
    [InlineData(true, null, "DUMB", false)]
    [InlineData(true, null, null, true)]
    [InlineData(true, null, "", true)]
    public void ColorDecisionRequiresTerminalWithoutNoColorOrDumbTerm(bool isTerminal, string? noColor, string? term, bool expected)
    {
        Assert.Equal(expected, ConsoleColorSupport.ShouldUseColor(isTerminal, noColor, term));
    }

    [Theory]
    [InlineData("[INFO]", "\u001b[90m")]
    [InlineData("[SUCCESS]", "\u001b[32m")]
    [InlineData("[WARNING]", "\u001b[33m")]
    [InlineData("[ERROR]", "\u001b[31m")]
    [InlineData("[PARTIAL]", "\u001b[33m")]
    [InlineData("[CANCELLED]", "\u001b[33m")]
    [InlineData("[VERBOSE]", "\u001b[90m")]
    [InlineData("[CONFLICT]", "\u001b[31m")]
    [InlineData("[FAILED]", "\u001b[31m")]
    public void TagColorsUseStandardAnsiSgr(string tag, string style)
    {
        var output = new StringWriter();
        var console = new AppConsole(output, new StringWriter(), outputIsTerminal: true, outputUsesColor: true);

        console.WriteOut(tag + " sample");

        Assert.Equal(style + tag + ConsoleStyling.Reset + " sample" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public async Task TerminalOutputColorsTagsAndStrippingAnsiMatchesPlainOutput()
    {
        using var temp = new TempDirectory();

        (int coloredCode, string coloredOut, string coloredErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: true, errorColor: true);
        (int plainCode, string plainOut, string plainErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: false, errorColor: false);

        Assert.Equal(0, coloredCode);
        Assert.Equal(plainCode, coloredCode);
        Assert.Contains("\u001b[90m[INFO]" + ConsoleStyling.Reset + " Scanning:", coloredOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[33m[WARNING]" + ConsoleStyling.Reset + " No matching image files were found.", coloredErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;2;", coloredOut + coloredErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;5;", coloredOut + coloredErr, StringComparison.Ordinal);
        Assert.Equal(plainOut, StripAnsi(coloredOut));
        Assert.Equal(plainErr, StripAnsi(coloredErr));
        Assert.DoesNotContain("\u001b", plainOut + plainErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StdoutAndStderrColorDecisionsAreIndependent()
    {
        using var temp = new TempDirectory();

        (_, string coloredOut, string plainErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: true, errorColor: false);
        Assert.Contains("\u001b[90m[INFO]" + ConsoleStyling.Reset, coloredOut, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", plainErr, StringComparison.Ordinal);

        (_, string plainOut, string coloredErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: false, errorColor: true);
        Assert.DoesNotContain("\u001b", plainOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[33m[WARNING]" + ConsoleStyling.Reset, coloredErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpHeadingsAndInlineTagsAreColoredOnlyOnTerminal()
    {
        (int coloredCode, string coloredOut, _) = await RunAsync(["setppi", "--help"], outputColor: true, errorColor: false);
        (int plainCode, string plainOut, _) = await RunAsync(["setppi", "--help"], outputColor: false, errorColor: false);

        Assert.Equal(0, coloredCode);
        Assert.Equal(plainCode, coloredCode);
        Assert.Contains("\u001b[33mUsage:" + ConsoleStyling.Reset, coloredOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[33mOptions:" + ConsoleStyling.Reset, coloredOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[33mBehavior:" + ConsoleStyling.Reset, coloredOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[32m[SUCCESS]" + ConsoleStyling.Reset, coloredOut, StringComparison.Ordinal);
        Assert.Equal(plainOut, StripAnsi(coloredOut));
        Assert.DoesNotContain("\u001b", plainOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ErrorTagIsRedOnTerminalStdErr()
    {
        using var temp = new TempDirectory();
        string missing = Path.Combine(temp.Root, "missing");

        (int code, string stdout, string stderr) = await RunAsync(["scan", "-p", missing, "--quiet"], outputColor: true, errorColor: true);

        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("\u001b[31m[ERROR]" + ConsoleStyling.Reset, stderr, StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(string[] args, bool outputColor, bool errorColor)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var console = new AppConsole(
            output,
            error,
            outputIsTerminal: outputColor,
            errorIsTerminal: errorColor,
            outputUsesColor: outputColor,
            errorUsesColor: errorColor);
        int exitCode = await RanaImageApplication.RunAsync(args, console);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static string StripAnsi(string text) => AnsiStyle.Replace(text, string.Empty);
}
