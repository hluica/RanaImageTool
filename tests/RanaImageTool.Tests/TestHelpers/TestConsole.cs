using System.Text;

using RanaImageTool.Services;

namespace RanaImageTool.Tests.TestHelpers;

public sealed record TestConsoleEvent(string Stream, string Text);

public sealed class TestConsole(bool isTerminal = false) : IAppConsole
{
    private readonly object _gate = new();
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly List<TestConsoleEvent> _events = [];

    public bool IsOutputTerminal { get; } = isTerminal;

    public string StdOut
    {
        get
        {
            lock (_gate)
                return _stdout.ToString();
        }
    }
    public string StdErr
    {
        get
        {
            lock (_gate)
                return _stderr.ToString();
        }
    }
    public IReadOnlyList<TestConsoleEvent> Events
    {
        get
        {
            lock (_gate)
                return [.. _events];
        }
    }

    public void WriteOut(string text)
    {
        lock (_gate)
        {
            _ = _stdout.Append(text).Append(Environment.NewLine);
            _events.Add(new TestConsoleEvent("out", text));
        }
    }

    public void WriteErr(string text)
    {
        lock (_gate)
        {
            _ = _stderr.Append(text).Append(Environment.NewLine);
            _events.Add(new TestConsoleEvent("err", text));
        }
    }

    public void WriteOutRaw(string text)
    {
        lock (_gate)
        {
            _ = _stdout.Append(text);
            _events.Add(new TestConsoleEvent("out", text));
        }
    }

    public void WriteErrRaw(string text)
    {
        lock (_gate)
        {
            _ = _stderr.Append(text);
            _events.Add(new TestConsoleEvent("err", text));
        }
    }

    public void WriteHelp(string text)
    {
        lock (_gate)
        {
            _ = _stdout.Append(text).Append(Environment.NewLine);
            _events.Add(new TestConsoleEvent("out", text));
        }
    }

    public void WriteVerbose(string text)
    {
        lock (_gate)
        {
            _ = _stderr.Append(text).Append(Environment.NewLine);
            _events.Add(new TestConsoleEvent("err", text));
        }
    }
}
