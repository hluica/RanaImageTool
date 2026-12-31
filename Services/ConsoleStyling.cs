using System.Text;

namespace RanaImageTool.Services;

/// <summary>Determines whether ANSI styling is safe for a terminal stream.</summary>
public static class ConsoleColorSupport
{
    public static bool ShouldUseColor(bool isTerminal, string? noColor, string? term)
    {
        if (!isTerminal)
            return false;
        if (!string.IsNullOrEmpty(noColor))
            return false;
        return !string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Applies portable standard-16-color SGR sequences. It deliberately avoids 24-bit and
/// 256-color sequences so terminals such as macOS Terminal.app render every style reliably.
/// </summary>
public static class ConsoleStyling
{
    public const string Reset = "\u001b[0m";
    private const string HeadingStyle = "\u001b[33m";

    private static readonly IReadOnlyDictionary<string, string> TagStyles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["[INFO]"] = "\u001b[90m",
        ["[SUCCESS]"] = "\u001b[32m",
        ["[WARNING]"] = "\u001b[33m",
        ["[ERROR]"] = "\u001b[31m",
        ["[PARTIAL]"] = "\u001b[33m",
        ["[CANCELLED]"] = "\u001b[33m",
        ["[VERBOSE]"] = "\u001b[90m",
        ["[CONFLICT]"] = "\u001b[31m",
        ["[FAILED]"] = "\u001b[31m",
    };

    public static string StyleLine(string text, bool useColor)
    {
        if (!useColor || text.Length < 3 || text[0] != '[')
            return text;

        int close = text.IndexOf(']');
        if (close < 0)
            return text;

        string tag = text[..(close + 1)];
        if (!TagStyles.TryGetValue(tag, out string? style))
            return text;

        return style + tag + Reset + text[(close + 1)..];
    }

    public static string StyleHelp(string text, bool useColor)
    {
        if (!useColor || text.Length == 0)
            return text;

        string newLine = Environment.NewLine;
        string[] lines = text.Split(newLine, StringSplitOptions.None);
        var builder = new StringBuilder(text.Length + (lines.Length * 12));
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                builder.Append(newLine);

            string line = lines[i];
            if (IsHeading(line))
                builder.Append(HeadingStyle).Append(line).Append(Reset);
            else
                builder.Append(StyleTagsInline(line));
        }

        return builder.ToString();
    }

    private static bool IsHeading(string line)
        => line.Length > 1 && line[0] is >= 'A' and <= 'Z' && line[^1] == ':';

    private static string StyleTagsInline(string line)
    {
        if (line.IndexOf('[') < 0)
            return line;

        var builder = new StringBuilder(line.Length + 16);
        int index = 0;
        while (index < line.Length)
        {
            int open = line.IndexOf('[', index);
            if (open < 0)
            {
                builder.Append(line, index, line.Length - index);
                break;
            }

            builder.Append(line, index, open - index);
            string? matchedTag = null;
            string? matchedStyle = null;
            foreach (var pair in TagStyles)
            {
                if (open + pair.Key.Length <= line.Length
                    && string.CompareOrdinal(line, open, pair.Key, 0, pair.Key.Length) == 0)
                {
                    matchedTag = pair.Key;
                    matchedStyle = pair.Value;
                    break;
                }
            }

            if (matchedTag is null)
            {
                builder.Append('[');
                index = open + 1;
                continue;
            }

            builder.Append(matchedStyle).Append(matchedTag).Append(Reset);
            index = open + matchedTag.Length;
        }

        return builder.ToString();
    }
}
