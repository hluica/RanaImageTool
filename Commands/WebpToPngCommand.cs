using RanaImageTool.Models;
using RanaImageTool.Services;
using RanaImageTool.Settings;

using Spectre.Console.Cli;

namespace RanaImageTool.Commands;

public sealed class WebpToPngCommand(BatchProcessor batchProcessor) : AsyncCommand<ImageCommandSettings>
{
    private readonly BatchProcessor _batchProcessor = batchProcessor;

    public Task<int> RunAsync(ImageCommandSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    public override Task<int> ExecuteAsync(CommandContext context, ImageCommandSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    private async Task<int> ExecuteCoreAsync(ImageCommandSettings settings, CancellationToken cancellationToken)
    {
        BatchSummary summary = await _batchProcessor.ExecuteAsync(ToOptions(settings), cancellationToken).ConfigureAwait(false);
        return summary.ExitCode;
    }

    internal static BatchOptions ToOptions(ImageCommandSettings settings) => new(
        CommandKind.Webp,
        settings.Path,
        settings.MemoryBudgetMiB,
        settings.IncludeHidden,
        settings.Verbose,
        settings.Quiet,
        null);
}
