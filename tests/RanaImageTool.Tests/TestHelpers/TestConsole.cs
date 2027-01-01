using System.Text;

using RanaImageTool.Services;

namespace RanaImageTool.Tests.TestHelpers;

public sealed class TestConsole : IAppConsole
{
    private readonly object _gate = new();
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();

    public TestConsole(bool isTerminal = false)
    {
        IsOutputTerminal = isTerminal;
    }

    public bool IsOutputTerminal { get; }

    public string StdOut { get { lock (_gate) return _stdout.ToString(); } }
    public string StdErr { get { lock (_gate) return _stderr.ToString(); } }

    public void WriteOut(string text)
    {
        lock (_gate)
        {
            _stdout.Append(text).Append(Environment.NewLine);
        }
    }

    public void WriteErr(string text)
    {
        lock (_gate)
        {
            _stderr.Append(text).Append(Environment.NewLine);
        }
    }

    public void WriteOutRaw(string text)
    {
        lock (_gate)
        {
            _stdout.Append(text);
        }
    }

    public void WriteErrRaw(string text)
    {
        lock (_gate)
        {
            _stderr.Append(text);
        }
    }

    public void WriteHelp(string text)
    {
        lock (_gate)
        {
            _stdout.Append(text).Append(Environment.NewLine);
        }
    }

    public void WriteVerbose(string text)
    {
        lock (_gate)
        {
            _stderr.Append(text).Append(Environment.NewLine);
        }
    }
}
