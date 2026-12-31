using System.Text;

namespace RanaImageTool.Services;

public interface IAppConsole
{
    bool IsOutputTerminal { get; }
    void WriteOut(string text);
    void WriteErr(string text);
    void WriteOutRaw(string text);
    void WriteErrRaw(string text);
}

public sealed class AppConsole(TextWriter output, TextWriter error, bool outputIsTerminal = false) : IAppConsole
{
    private readonly TextWriter _output = output;
    private readonly TextWriter _error = error;
    private readonly object _gate = new();

    public bool IsOutputTerminal { get; } = outputIsTerminal;

    public void WriteOut(string text)
    {
        lock (_gate)
        {
            _output.WriteLine(text);
            _output.Flush();
        }
    }

    public void WriteErr(string text)
    {
        lock (_gate)
        {
            _error.WriteLine(text);
            _error.Flush();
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
