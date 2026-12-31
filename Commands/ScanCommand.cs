using RanaImageTool.Services;
using RanaImageTool.Settings;

using Spectre.Console.Cli;

namespace RanaImageTool.Commands;

public sealed class ScanCommand(ScanProcessor scanProcessor) : AsyncCommand<CommonSettings>
{
    private readonly ScanProcessor _scanProcessor = scanProcessor;

    public Task<int> RunAsync(CommonSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    public override Task<int> ExecuteAsync(CommandContext context, CommonSettings settings, CancellationToken cancellationToken)
        => ExecuteCoreAsync(settings, cancellationToken);

    private async Task<int> ExecuteCoreAsync(CommonSettings settings, CancellationToken cancellationToken)
    {
        var options = new Models.ScanOptions(settings.Path, settings.IncludeHidden, settings.Verbose, settings.Quiet);
        Models.ScanSummary summary = await _scanProcessor.ExecuteAsync(options, cancellationToken).ConfigureAwait(false);
        return summary.ExitCode;
    }
}
