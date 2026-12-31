using System.ComponentModel;

using Spectre.Console.Cli;

namespace RanaImageTool.Settings;

public class PpiSettings : ImageCommandSettings
{
    [CommandOption("--val [PPI]")]
    [Description("Fixed PPI from 1 to 65535. Without a value, 144 is used. Cannot be combined with --linear.")]
    public int? FixedPpi { get; set; }

    [CommandOption("--linear")]
    [Description("Use trunc(displayWidth / 10), clamped to 1-65535. This is the default when --val is omitted.")]
    public bool Linear { get; set; }
}
