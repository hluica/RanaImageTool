using System.ComponentModel;

using RanaImageTool.Models;

using Spectre.Console.Cli;

namespace RanaImageTool.Settings;

public class ImageCommandSettings : CommonSettings
{
    [CommandOption("--memory-budget <INT>")]
    [Description("Total image memory budget in MiB (64-16384, default 1024).")]
    public int MemoryBudgetMiB { get; set; } = 1024;
}

public class BatchSettings : ImageCommandSettings
{
    [CommandOption("--on-conflict <MODE>")]
    [Description("Existing target policy: fail (default), rename, or overwrite.")]
    public ConflictPolicy OnConflict { get; set; } = ConflictPolicy.Fail;
}
