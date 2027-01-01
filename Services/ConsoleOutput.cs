using System.Text;

using Spectre.Console;

namespace RanaImageTool.Services;

/// <summary>决定某个标准输出流是否启用颜色：仅交互式、未设 NO_COLOR、TERM 不为 dumb。</summary>
public static class ConsoleOutputCapabilities
{
    public static bool ShouldUseColor(bool isRedirected, string? noColor, string? term)
    {
        if (isRedirected)
            return false;
        if (!string.IsNullOrEmpty(noColor))
            return false;
        return !string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
    }

    public static bool DetectForStdout()
        => ShouldUseColor(
            Console.IsOutputRedirected,
            Environment.GetEnvironmentVariable("NO_COLOR"),
            Environment.GetEnvironmentVariable("TERM"));

    public static bool DetectForStderr()
        => ShouldUseColor(
            Console.IsErrorRedirected,
            Environment.GetEnvironmentVariable("NO_COLOR"),
            Environment.GetEnvironmentVariable("TERM"));
}

/// <summary>按 Spectre.Console 标准通路创建 stdout/stderr 控制台。</summary>
public static class ConsoleOutputFactory
{
    public static IAnsiConsole Create(TextWriter writer, bool useColor, bool interactive = false)
    {
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = useColor ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = useColor ? ColorSystemSupport.Standard : ColorSystemSupport.NoColors,
            Interactive = interactive ? InteractionSupport.Yes : InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
            // 禁用默认 enricher：GitHub Actions 等环境的默认探测会覆盖显式设置的 ANSI 能力。
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
        });

        // 一条事件占一个物理行：固定宽度，避免 Spectre 按默认终端宽度折行。
        console.Profile.Width = int.MaxValue;
        return console;
    }

    /// <summary>Creates the transient progress console with an explicit terminal width.</summary>
    public static IAnsiConsole CreateProgress(TextWriter writer, bool useColor, int terminalWidth)
    {
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = useColor ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = useColor ? ColorSystemSupport.Standard : ColorSystemSupport.NoColors,
            Interactive = useColor ? InteractionSupport.Yes : InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
        });

        console.Profile.Width = terminalWidth > 0 ? terminalWidth : 80;
        return console;
    }
}

/// <summary>将纯文本日志与帮助转换为安全的 Spectre.Console Markup。</summary>
public static class ConsoleMarkup
{
    private static readonly IReadOnlyDictionary<string, string> TagStyles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["[INFO]"] = "grey",
        ["[SUCCESS]"] = "green",
        ["[WARNING]"] = "yellow",
        ["[ERROR]"] = "red",
        ["[PARTIAL]"] = "yellow",
        ["[CANCELLED]"] = "yellow",
    };

    public static string ForLine(string text, bool useColor)
    {
        if (TrySplitTag(text, out string tag, out string body))
        {
            if (useColor
                && (string.Equals(tag, "[PARTIAL]", StringComparison.Ordinal) || string.Equals(tag, "[ERROR]", StringComparison.Ordinal))
                && body.StartsWith(" Committed: ", StringComparison.Ordinal))
            {
                return FormatTag(tag)
                    + Markup.Escape(" Committed: ")
                    + FormatArtifactPath(body[" Committed: ".Length..]);
            }

            return FormatTag(tag) + Markup.Escape(body);
        }

        return Markup.Escape(text);
    }

    public static string ForVerbose(string text)
        => $"[grey]{Markup.Escape(text)}[/]";

    public static string ForHelp(string text)
    {
        string newLine = Environment.NewLine;
        string[] lines = text.Split(newLine, StringSplitOptions.None);
        var builder = new StringBuilder(text.Length + (lines.Length * 16));
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                builder.Append(newLine);

            string line = lines[i];
            if (IsHeading(line))
                builder.Append("[yellow]").Append(Markup.Escape(line)).Append("[/]");
            else
                builder.Append(FormatInlineTags(line));
        }

        return builder.ToString();
    }

    private static bool TrySplitTag(string message, out string tag, out string body)
    {
        tag = string.Empty;
        body = message;
        if (message.Length < 5 || message[0] != '[')
            return false;

        int closing = message.IndexOf(']');
        if (closing < 2 || closing + 1 >= message.Length || message[closing + 1] != ' ')
            return false;

        tag = message[..(closing + 1)];
        if (!TagStyles.ContainsKey(tag))
            return false;

        body = message[(closing + 1)..];
        return true;
    }

    private static string FormatTag(string tag)
        => TagStyles.TryGetValue(tag, out string? style)
            ? $"[{style}]{Markup.Escape(tag)}[/]"
            : Markup.Escape(tag);

    private static string FormatArtifactPath(string displayPath)
    {
        string escaped = Markup.Escape(displayPath);
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(displayPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return escaped;
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            return escaped;

        string uri;
        try
        {
            uri = new Uri(fullPath).AbsoluteUri;
        }
        catch (UriFormatException)
        {
            return escaped;
        }

        // .NET 的 Uri 不保证转义方括号；Spectre 的 link 属性以 `]` 结束，必须自行编码。
        uri = uri.Replace("[", "%5B", StringComparison.Ordinal).Replace("]", "%5D", StringComparison.Ordinal);
        return $"[green underline][link={uri}]{escaped}[/][/]";
    }

    private static bool IsHeading(string line)
        => line.Length > 1 && line[0] is >= 'A' and <= 'Z' && line[^1] == ':';

    private static string FormatInlineTags(string line)
    {
        if (line.IndexOf('[') < 0)
            return Markup.Escape(line);

        var builder = new StringBuilder(line.Length + 16);
        int index = 0;
        while (index < line.Length)
        {
            int open = line.IndexOf('[', index);
            if (open < 0)
            {
                builder.Append(Markup.Escape(line[index..]));
                break;
            }

            if (open > index)
                builder.Append(Markup.Escape(line[index..open]));

            string? matchedTag = null;
            foreach (string candidate in TagStyles.Keys)
            {
                if (open + candidate.Length <= line.Length
                    && string.CompareOrdinal(line, open, candidate, 0, candidate.Length) == 0)
                {
                    matchedTag = candidate;
                    break;
                }
            }

            if (matchedTag is null)
            {
                builder.Append(Markup.Escape("["));
                index = open + 1;
                continue;
            }

            builder.Append(FormatTag(matchedTag));
            index = open + matchedTag.Length;
        }

        return builder.ToString();
    }
}
