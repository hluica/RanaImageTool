using RanaImageTool.Models;
using RanaImageTool.Services;
using RanaImageTool.Settings;

using Spectre.Console.Cli;

namespace RanaImageTool.Commands;

public sealed class SetPpiCommand(BatchProcessor batchProcessor) : AsyncCommand<PpiSettings>
{
    private readonly BatchProcessor _batchProcessor = batchProcessor;

    public Task<int> RunAsync(PpiSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    public override Task<int> ExecuteAsync(CommandContext context, PpiSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    private async Task<int> ExecuteCoreAsync(PpiSettings settings, CancellationToken cancellationToken)
    {
        BatchOptions options = WebpToPngCommand.ToOptions(new BatchSettings
        {
            Path = settings.Path,
            IncludeHidden = settings.IncludeHidden,
            Verbose = settings.Verbose,
            Quiet = settings.Quiet,
            OnConflict = settings.OnConflict,
            MemoryBudgetMiB = settings.MemoryBudgetMiB,
        }) with
        {
            Kind = CommandKind.SetPpi,
            FixedPpi = settings.FixedPpi,
        };
        BatchSummary summary = await _batchProcessor.ExecuteAsync(options, cancellationToken).ConfigureAwait(false);
        return summary.ExitCode;
    }
}
