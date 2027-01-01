using RanaImageTool.Models;
using RanaImageTool.Services;
using RanaImageTool.Settings;

using Spectre.Console.Cli;

namespace RanaImageTool.Commands;

public sealed class JpgToPngCommand(BatchProcessor batchProcessor) : AsyncCommand<ImageCommandSettings>
{
    private readonly BatchProcessor _batchProcessor = batchProcessor;

    public Task<int> RunAsync(ImageCommandSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    public override Task<int> ExecuteAsync(CommandContext context, ImageCommandSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    private async Task<int> ExecuteCoreAsync(ImageCommandSettings settings, CancellationToken cancellationToken)
    {
        BatchOptions options = WebpToPngCommand.ToOptions(settings) with { Kind = CommandKind.Convert };
        BatchSummary summary = await _batchProcessor.ExecuteAsync(options, cancellationToken).ConfigureAwait(false);
        return summary.ExitCode;
    }
}
