using System.ComponentModel;

using Spectre.Console.Cli;

namespace RanaImageTool.Settings;

public class CommonSettings : CommandSettings
{
    [CommandOption("-p|--path <PATH>")]
    [Description("Directory to scan. Defaults to the current directory. Subdirectories are processed recursively.")]
    public string Path { get; set; } = Directory.GetCurrentDirectory();

    [CommandOption("--include-hidden")]
    [Description("Include Hidden/System files and directories. Symbolic links and junctions are still skipped.")]
    public bool IncludeHidden { get; set; }

    [CommandOption("--verbose")]
    [Description("Write per-item start/ok/failed diagnostics to stderr. Mutually exclusive with --quiet.")]
    public bool Verbose { get; set; }

    [CommandOption("--quiet")]
    [Description("Suppress INFO/SUCCESS/progress and WARNING messages. Mutually exclusive with --verbose.")]
    public bool Quiet { get; set; }
}
