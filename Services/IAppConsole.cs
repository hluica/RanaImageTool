using System.Text;

namespace RanaImageTool.Services;

public interface IAppConsole
{
    bool IsOutputTerminal { get; }
    void WriteOut(string text);
    void WriteErr(string text);
    void WriteOutRaw(string text);
    void WriteErrRaw(string text);
    void WriteHelp(string text);
}

public sealed class AppConsole(
    TextWriter output,
    TextWriter error,
    bool outputIsTerminal = false,
    bool errorIsTerminal = false,
    bool outputUsesColor = false,
    bool errorUsesColor = false) : IAppConsole
{
    private readonly TextWriter _output = output;
    private readonly TextWriter _error = error;
    private readonly object _gate = new();

    public bool IsOutputTerminal { get; } = outputIsTerminal;
    public bool IsErrorTerminal { get; } = errorIsTerminal;

    public void WriteOut(string text)
    {
        lock (_gate)
        {
            _output.WriteLine(ConsoleStyling.StyleLine(text, outputUsesColor));
            _output.Flush();
        }
    }

    public void WriteErr(string text)
    {
        lock (_gate)
        {
            _error.WriteLine(ConsoleStyling.StyleLine(text, errorUsesColor));
            _error.Flush();
        }
    }

    public void WriteHelp(string text)
    {
        lock (_gate)
        {
            _output.WriteLine(ConsoleStyling.StyleHelp(text, outputUsesColor));
            _output.Flush();
        }
    }

    public void WriteOutRaw(string text)
    {
        lock (_gate)
        {
            _output.Write(text);
            _output.Flush();
        }
    }

    public void WriteErrRaw(string text)
    {
        lock (_gate)
        {
            _error.Write(text);
            _error.Flush();
        }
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
