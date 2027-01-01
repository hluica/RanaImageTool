using System.Text.RegularExpressions;

using RanaImageTool.Services;
using RanaImageTool.Tests.TestHelpers;

using Spectre.Console;

namespace RanaImageTool.Tests.Cli;

[Trait("Category", "CLI")]
public sealed class TerminalColorTests
{
    private static readonly Regex AnsiStyle = new(
        "\\x1B(?:\\[[0-?]*[ -/]*[@-~]|\\][^\\x07\\x1B]*(?:\\x07|\\x1B\\\\))",
        RegexOptions.CultureInvariant);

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
    public void TagMarkupUsesSpectreStyles(string tag, string style)
    {
        Assert.Equal($"[{style}]{Markup.Escape(tag)}[/] sample", ConsoleMarkup.ForLine(tag + " sample", useColor: true));
    }

    [Fact]
    public void VerboseLinesAreGreyForTheWholeLineAndHaveNoTag()
    {
        using var writer = new StringWriter();
        var console = new AppConsole(
            ConsoleOutputFactory.Create(new StringWriter(), useColor: false),
            ConsoleOutputFactory.Create(writer, useColor: true),
            errorUsesColor: true);

        console.WriteVerbose("/tmp/a.png: ok");

        string output = writer.ToString();
        Assert.Contains("\u001b[", output, StringComparison.Ordinal);
        Assert.Equal("/tmp/a.png: ok" + Environment.NewLine, StripAnsi(output));
        Assert.DoesNotContain("[VERBOSE]", output, StringComparison.Ordinal);
        Assert.Equal($"[grey]{Markup.Escape("/tmp/a.png: ok")}[/]", ConsoleMarkup.ForVerbose("/tmp/a.png: ok"));

        using var plainWriter = new StringWriter();
        var plain = new AppConsole(
            ConsoleOutputFactory.Create(new StringWriter(), useColor: false),
            ConsoleOutputFactory.Create(plainWriter, useColor: false));
        plain.WriteVerbose("/tmp/a.png: ok");
        Assert.Equal("/tmp/a.png: ok" + Environment.NewLine, plainWriter.ToString());
        Assert.DoesNotContain("\u001b", plainWriter.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownTagsAndMarkupCharactersAreEscaped()
    {
        Assert.Equal(Markup.Escape("[DEBUG] sample"), ConsoleMarkup.ForLine("[DEBUG] sample", useColor: true));
        Assert.Equal(
            $"[grey]{Markup.Escape("[INFO]")}[/] {Markup.Escape("[red]not markup[/]")}",
            ConsoleMarkup.ForLine("[INFO] [red]not markup[/]", useColor: true));
    }

    [Fact]
    public void ExistingCommittedPathsGetUnderlinedFileLinksOnlyWithColor()
    {
        using var temp = new TempDirectory();
        string file = temp.CreateTextFile("a [b] c.png", "x");
        string line = "[PARTIAL] Committed: " + file;

        string coloredMarkup = ConsoleMarkup.ForLine(line, useColor: true);
        Assert.Contains("[green underline][link=file://", coloredMarkup, StringComparison.Ordinal);
        Assert.Contains("%20", coloredMarkup, StringComparison.Ordinal);
        Assert.Contains("%5B", coloredMarkup, StringComparison.Ordinal);
        Assert.Contains("%5D", coloredMarkup, StringComparison.Ordinal);

        string plainMarkup = ConsoleMarkup.ForLine(line, useColor: false);
        Assert.DoesNotContain("[link=", plainMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("[green underline]", plainMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingCommittedPathsAreNotLinked()
    {
        using var temp = new TempDirectory();
        string line = "[PARTIAL] Committed: " + temp.PathOf("missing.png");

        string markup = ConsoleMarkup.ForLine(line, useColor: true);

        Assert.DoesNotContain("[link=", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("[green underline]", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void CommittedPathLineEmitsFileLinkOnlyOnInteractiveErr()
    {
        using var temp = new TempDirectory();
        string file = temp.CreateTextFile("a b.png", "x");
        string line = "[PARTIAL] Committed: " + file;

        using var coloredWriter = new StringWriter();
        var colored = new AppConsole(
            ConsoleOutputFactory.Create(new StringWriter(), useColor: false),
            ConsoleOutputFactory.Create(coloredWriter, useColor: true),
            outputIsTerminal: false,
            outputUsesColor: false,
            errorUsesColor: true);
        colored.WriteErr(line);
        string coloredText = coloredWriter.ToString();
        Assert.Contains("file://", coloredText, StringComparison.Ordinal);
        Assert.Contains("a%20b.png", coloredText, StringComparison.Ordinal);
        Assert.Contains("\u001b[", coloredText, StringComparison.Ordinal);
        Assert.Equal(line + Environment.NewLine, StripAnsi(coloredText));

        using var plainWriter = new StringWriter();
        var plain = new AppConsole(
            ConsoleOutputFactory.Create(new StringWriter(), useColor: false),
            ConsoleOutputFactory.Create(plainWriter, useColor: false),
            outputIsTerminal: false,
            outputUsesColor: false,
            errorUsesColor: false);
        plain.WriteErr(line);
        Assert.Equal(line + Environment.NewLine, plainWriter.ToString());
        Assert.DoesNotContain("\u001b", plainWriter.ToString(), StringComparison.Ordinal);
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
        var console = new AppConsole(
            stdout,
            stderr,
            outputIsTerminal: outputColor,
            outputUsesColor: outputColor,
            errorUsesColor: errorColor);
        int exitCode = await RanaImageApplication.RunAsync(args, console);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static string StripAnsi(string text) => AnsiStyle.Replace(text, string.Empty);
}
