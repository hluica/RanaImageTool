using System.Text;

using Spectre.Console;

namespace RanaImageTool.Services;

public interface IAppConsole
{
    bool IsOutputTerminal { get; }
    void WriteOut(string text);
    void WriteErr(string text);
    void WriteOutRaw(string text);
    void WriteErrRaw(string text);
    void WriteHelp(string text);
    void WriteVerbose(string text);
}

public sealed class AppConsole(
    IAnsiConsole output,
    IAnsiConsole error,
    bool outputIsTerminal = false,
    bool outputUsesColor = false,
    bool errorUsesColor = false) : IAppConsole
{
    private readonly IAnsiConsole _output = output;
    private readonly IAnsiConsole _error = error;
    private readonly object _gate = new();

    public bool IsOutputTerminal { get; } = outputIsTerminal;

    public void WriteOut(string text)
    {
        lock (_gate)
        {
            Write(_output, ConsoleMarkup.ForLine(text, outputUsesColor), text);
        }
    }

    public void WriteErr(string text)
    {
        lock (_gate)
        {
            Write(_error, ConsoleMarkup.ForLine(text, errorUsesColor), text);
        }
    }

    public void WriteHelp(string text)
    {
        lock (_gate)
        {
            Write(_output, ConsoleMarkup.ForHelp(text), text);
        }
    }

    public void WriteVerbose(string text)
    {
        lock (_gate)
        {
            Write(_error, ConsoleMarkup.ForVerbose(text), text);
        }
    }

    public void WriteOutRaw(string text)
    {
        lock (_gate)
        {
            WriteRaw(_output, text);
        }
    }

    public void WriteErrRaw(string text)
    {
        lock (_gate)
        {
            WriteRaw(_error, text);
        }
    }

    private static void Write(IAnsiConsole console, string markup, string plain)
    {
        try
        {
            console.Write(new Markup(markup));
            TextWriter writer = console.Profile.Out.Writer;
            writer.Write(Environment.NewLine);
            writer.Flush();
        }
        catch (Exception ex) when (ex is not IOException and not OutOfMemoryException)
        {
            // 样式渲染失败时降级为纯文本，不丢行、不改变退出码。
            WriteRaw(console, plain);
            TextWriter writer = console.Profile.Out.Writer;
            writer.Write(Environment.NewLine);
            writer.Flush();
        }
    }

    private static void WriteRaw(IAnsiConsole console, string text)
    {
        TextWriter writer = console.Profile.Out.Writer;
        writer.Write(text);
        writer.Flush();
    }
}

public static class ConsoleText
{
    public static string DisplayPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return string.Empty;

        var builder = new StringBuilder(path.Length);
        foreach (char c in path)
        {
            if (char.IsControl(c))
                builder.Append("U+").Append(((int)c).ToString("X4"));
            else
                builder.Append(c);
        }

        return builder.ToString();
    }
}
