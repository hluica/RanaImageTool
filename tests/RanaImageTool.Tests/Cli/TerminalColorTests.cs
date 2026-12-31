using System.Text.RegularExpressions;

using RanaImageTool.Services;
using RanaImageTool.Tests.TestHelpers;

using Spectre.Console;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class TerminalColorTests
{
    private static readonly Regex AnsiStyle = new("\u001b\\[[0-9;]*m", RegexOptions.CultureInvariant);

    [Theory]
    [InlineData(true, null, "xterm-256color", false)]
    [InlineData(false, null, "xterm-256color", true)]
    [InlineData(false, "", "xterm-256color", true)]
    [InlineData(false, "1", "xterm-256color", false)]
    [InlineData(false, "anything", "xterm-256color", false)]
    [InlineData(false, null, "dumb", false)]
    [InlineData(false, null, "DUMB", false)]
    [InlineData(false, null, null, true)]
    [InlineData(false, null, "", true)]
    public void ColorDecisionRequiresTerminalWithoutNoColorOrDumbTerm(bool isRedirected, string? noColor, string? term, bool expected)
    {
        Assert.Equal(expected, ConsoleOutputCapabilities.ShouldUseColor(isRedirected, noColor, term));
    }

    [Theory]
    [InlineData("[INFO]", "grey")]
    [InlineData("[SUCCESS]", "green")]
    [InlineData("[WARNING]", "yellow")]
    [InlineData("[ERROR]", "red")]
    [InlineData("[PARTIAL]", "yellow")]
    [InlineData("[CANCELLED]", "yellow")]
    [InlineData("[VERBOSE]", "grey")]
    [InlineData("[CONFLICT]", "red")]
    [InlineData("[FAILED]", "red")]
    public void TagMarkupUsesSpectreStyles(string tag, string style)
    {
        Assert.Equal($"[{style}]{Markup.Escape(tag)}[/] sample", ConsoleMarkup.ForLine(tag + " sample"));
    }

    [Fact]
    public void UnknownTagsAndMarkupCharactersAreEscaped()
    {
        Assert.Equal(Markup.Escape("[DEBUG] sample"), ConsoleMarkup.ForLine("[DEBUG] sample"));
        Assert.Equal(
            $"[grey]{Markup.Escape("[INFO]")}[/] {Markup.Escape("[red]not markup[/]")}",
            ConsoleMarkup.ForLine("[INFO] [red]not markup[/]"));
    }

    [Fact]
    public void HelpMarkupStylesHeadingsAndKnownInlineTags()
    {
        string text = "Usage:" + Environment.NewLine
            + "  - [SUCCESS] is only printed after commit." + Environment.NewLine
            + "  - [DEBUG] stays literal.";

        string markup = ConsoleMarkup.ForHelp(text);

        Assert.Contains("[yellow]Usage:[/]", markup, StringComparison.Ordinal);
        Assert.Contains($"[green]{Markup.Escape("[SUCCESS]")}[/]", markup, StringComparison.Ordinal);
        Assert.Contains(Markup.Escape("[DEBUG]"), markup, StringComparison.Ordinal);
        Assert.DoesNotContain($"[grey]{Markup.Escape("[DEBUG]")}[/]", markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TerminalOutputColorsTagsAndStrippingAnsiMatchesPlainOutput()
    {
        using var temp = new TempDirectory();

        (int coloredCode, string coloredOut, string coloredErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: true, errorColor: true);
        (int plainCode, string plainOut, string plainErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: false, errorColor: false);

        Assert.Equal(0, coloredCode);
        Assert.Equal(plainCode, coloredCode);
        Assert.Contains("\u001b[", coloredOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[", coloredErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", plainOut + plainErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;5;", coloredOut + coloredErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[38;2;", coloredOut + coloredErr, StringComparison.Ordinal);
        Assert.Equal(plainOut, StripAnsi(coloredOut));
        Assert.Equal(plainErr, StripAnsi(coloredErr));
    }

    [Fact]
    public async Task StdoutAndStderrColorDecisionsAreIndependent()
    {
        using var temp = new TempDirectory();

        (_, string coloredOut, string plainErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: true, errorColor: false);
        Assert.Contains("\u001b[", coloredOut, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", plainErr, StringComparison.Ordinal);

        (_, string plainOut, string coloredErr) = await RunAsync(["scan", "-p", temp.Root], outputColor: false, errorColor: true);
        Assert.DoesNotContain("\u001b", plainOut, StringComparison.Ordinal);
        Assert.Contains("\u001b[", coloredErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpIsStyledOnlyOnTerminalAndStripsToPlainText()
    {
        (int coloredCode, string coloredOut, _) = await RunAsync(["setppi", "--help"], outputColor: true, errorColor: false);
        (int plainCode, string plainOut, _) = await RunAsync(["setppi", "--help"], outputColor: false, errorColor: false);

        Assert.Equal(0, coloredCode);
        Assert.Equal(plainCode, coloredCode);
        Assert.Contains("\u001b[", coloredOut, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", plainOut, StringComparison.Ordinal);
        Assert.Equal(plainOut, StripAnsi(coloredOut));
        Assert.Contains("Usage:", plainOut, StringComparison.Ordinal);
        Assert.Contains("[SUCCESS]", plainOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ErrorTagIsStyledOnTerminalStdErr()
    {
        using var temp = new TempDirectory();
        string missing = Path.Combine(temp.Root, "missing");

        (int code, string stdout, string stderr) = await RunAsync(["scan", "-p", missing, "--quiet"], outputColor: true, errorColor: true);
        (int plainCode, string plainOut, string plainErr) = await RunAsync(["scan", "-p", missing, "--quiet"], outputColor: false, errorColor: false);

        Assert.Equal(1, code);
        Assert.Equal(plainCode, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal(string.Empty, plainOut);
        Assert.Contains("\u001b[", stderr, StringComparison.Ordinal);
        Assert.Equal(plainErr, StripAnsi(stderr));
    }

    [Fact]
    public async Task PathsWithMarkupCharactersStayLiteral()
    {
        using var temp = new TempDirectory();
        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "a[red]b[INFO]c")).FullName;

        (int coloredCode, string coloredOut, string coloredErr) = await RunAsync(["scan", "-p", root], outputColor: true, errorColor: true);
        (int plainCode, string plainOut, string plainErr) = await RunAsync(["scan", "-p", root], outputColor: false, errorColor: false);

        Assert.Equal(0, coloredCode);
        Assert.Equal(plainCode, coloredCode);
        Assert.Contains("a[red]b[INFO]c", coloredOut, StringComparison.Ordinal);
        Assert.Equal(plainOut, StripAnsi(coloredOut));
        Assert.Equal(plainErr, StripAnsi(coloredErr));
        Assert.DoesNotContain("\u001b", plainOut + plainErr, StringComparison.Ordinal);
    }

    [Fact]
    public void LongLineIsNotWrappedOrTruncated()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var console = new AppConsole(
            ConsoleOutputFactory.Create(output, useColor: false),
            ConsoleOutputFactory.Create(error, useColor: false));
        string message = "[INFO] " + new string('x', 2000);

        console.WriteOut(message);

        string text = output.ToString();
        Assert.Equal(message + Environment.NewLine, text);
        Assert.Equal(1, text.Count(c => c == '\n'));
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(string[] args, bool outputColor, bool errorColor)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        IAnsiConsole stdout = ConsoleOutputFactory.Create(output, outputColor);
        IAnsiConsole stderr = ConsoleOutputFactory.Create(error, errorColor);
        var console = new AppConsole(stdout, stderr, outputIsTerminal: outputColor);
        int exitCode = await RanaImageApplication.RunAsync(args, console);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static string StripAnsi(string text) => AnsiStyle.Replace(text, string.Empty);
}
