using System.Globalization;

using RanaImageTool.Models;
using RanaImageTool.Settings;

using Spectre.Console.Cli;

namespace RanaImageTool.Cli;

public enum CliAction
{
    Run,
    Help,
    Version,
    Error,
}

public sealed record ParsedInvocation(
    CliAction Action,
    CommandKind? Kind,
    CommandSettings? Settings,
    string? Error);

/// <summary>Strict, case-sensitive command-line parser. Parsing never touches the file system.</summary>
public static class CommandLineParser
{
    private static readonly Dictionary<string, CommandKind> Commands = new(StringComparer.Ordinal)
    {
        ["webp"] = CommandKind.Webp,
        ["convert"] = CommandKind.Convert,
        ["setppi"] = CommandKind.SetPpi,
        ["scan"] = CommandKind.Scan,
    };

    public static ParsedInvocation Parse(string[] args, string currentDirectory)
    {
        if (args.Length == 0)
            return new(CliAction.Help, null, null, null);

        string first = args[0];
        if (first is "-h" or "--help")
            return new(CliAction.Help, null, null, null);
        if (first is "-v" or "--version")
            return new(CliAction.Version, null, null, null);

        if (first.StartsWith('-'))
            return Failure($"Unexpected option '{first}'.");

        if (!Commands.TryGetValue(first, out CommandKind kind))
            return Failure($"Unknown command '{first}'.");

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "-h" or "--help")
                return new(CliAction.Help, kind, null, null);
        }

        bool isScan = kind == CommandKind.Scan;
        bool isSetPpi = kind == CommandKind.SetPpi;
        string path = currentDirectory;
        bool includeHidden = false;
        bool verbose = false;
        bool quiet = false;
        bool linear = false;
        int? fixedPpi = null;
        bool valSpecified = false;
        ConflictPolicy onConflict = ConflictPolicy.Fail;
        int memoryBudget = 1024;

        for (int i = 1; i < args.Length; i++)
        {
            string token = args[i];
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                int equals = token.IndexOf('=');
                string name = equals >= 0 ? token[..equals] : token;
                string? inline = equals >= 0 ? token[(equals + 1)..] : null;

                switch (name)
                {
                    case "--include-hidden":
                        if (inline is not null) return Failure("Option '--include-hidden' does not take a value.");
                        includeHidden = true;
                        break;
                    case "--verbose":
                        if (inline is not null) return Failure("Option '--verbose' does not take a value.");
                        verbose = true;
                        break;
                    case "--quiet":
                        if (inline is not null) return Failure("Option '--quiet' does not take a value.");
                        quiet = true;
                        break;
                    case "--path":
                        if (!TryTakeValue(args, ref i, inline, out string? pathValue, out string? pathError))
                            return Failure(pathError!);
                        if (pathValue!.Length == 0) return Failure("Option '--path' requires a non-empty value.");
                        path = pathValue;
                        break;
                    case "--linear":
                        if (!isSetPpi) return Failure("Unknown option '--linear'.");
                        if (inline is not null) return Failure("Option '--linear' does not take a value.");
                        linear = true;
                        break;
                    case "--val":
                        if (!isSetPpi) return Failure("Unknown option '--val'.");
                        valSpecified = true;
                        fixedPpi = 144;
                        if (inline is not null)
                        {
                            if (!TryParsePpi(inline, out int inlinePpi))
                                return Failure("Option '--val' must be an integer from 1 to 65535.");
                            fixedPpi = inlinePpi;
                        }
                        else if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                        {
                            if (!TryParsePpi(args[i + 1], out int parsedPpi))
                                return Failure("Option '--val' must be an integer from 1 to 65535.");
                            fixedPpi = parsedPpi;
                            i++;
                        }
                        break;
                    case "--on-conflict":
                        if (isScan) return Failure("Unknown option '--on-conflict'.");
                        if (!TryTakeValue(args, ref i, inline, out string? mode, out string? modeError))
                            return Failure(modeError!);
                        if (mode is not ("fail" or "rename" or "overwrite"))
                            return Failure("Option '--on-conflict' must be one of: fail, rename, overwrite.");
                        onConflict = mode switch
                        {
                            "fail" => ConflictPolicy.Fail,
                            "rename" => ConflictPolicy.Rename,
                            _ => ConflictPolicy.Overwrite,
                        };
                        break;
                    case "--memory-budget":
                        if (isScan) return Failure("Unknown option '--memory-budget'.");
                        if (!TryTakeValue(args, ref i, inline, out string? budgetText, out string? budgetError))
                            return Failure(budgetError!);
                        if (!int.TryParse(budgetText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedBudget)
                            || parsedBudget is < 64 or > 16384)
                            return Failure("Option '--memory-budget' must be an integer from 64 to 16384 MiB.");
                        memoryBudget = parsedBudget;
                        break;
                    default:
                        return Failure($"Unknown option '{name}'.");
                }

                continue;
            }

            if (token.StartsWith("-", StringComparison.Ordinal) && token.Length > 1)
            {
                if (token == "-p" || token.StartsWith("-p=", StringComparison.Ordinal))
                {
                    string? inline = token.StartsWith("-p=", StringComparison.Ordinal) ? token[3..] : null;
                    if (!TryTakeValue(args, ref i, inline, out string? shortPath, out string? shortError))
                        return Failure(shortError!);
                    if (shortPath!.Length == 0) return Failure("Option '-p' requires a non-empty value.");
                    path = shortPath;
                    continue;
                }

                return Failure($"Unknown option '{token}'.");
            }

            return Failure($"Unexpected argument '{token}'.");
        }

        if (verbose && quiet)
            return Failure("Options '--verbose' and '--quiet' cannot be used together.");

        CommandSettings settings;
        if (kind == CommandKind.Scan)
        {
            settings = new CommonSettings
            {
                Path = path,
                IncludeHidden = includeHidden,
                Verbose = verbose,
                Quiet = quiet,
            };
        }
        else if (isSetPpi)
        {
            if (valSpecified && linear)
                return Failure("Options '--val' and '--linear' cannot be used together.");

            settings = new PpiSettings
            {
                Path = path,
                IncludeHidden = includeHidden,
                Verbose = verbose,
                Quiet = quiet,
                OnConflict = onConflict,
                MemoryBudgetMiB = memoryBudget,
                FixedPpi = valSpecified ? fixedPpi : null,
                Linear = !valSpecified,
            };
        }
        else
        {
            settings = new BatchSettings
            {
                Path = path,
                IncludeHidden = includeHidden,
                Verbose = verbose,
                Quiet = quiet,
                OnConflict = onConflict,
                MemoryBudgetMiB = memoryBudget,
            };
        }

        return new(CliAction.Run, kind, settings, null);
    }

    private static bool TryTakeValue(
        string[] args,
        ref int index,
        string? inline,
        out string? value,
        out string? error)
    {
        if (inline is not null)
        {
            value = inline;
            error = null;
            return true;
        }

        if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
        {
            value = null;
            error = $"Option '{args[index].Split('=')[0]}' requires a value.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }

    private static bool TryParsePpi(string text, out int value)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
           && value is >= 1 and <= 65535;

    private static ParsedInvocation Failure(string error)
        => new(CliAction.Error, null, null, error);
}
