using RanaImageTool;
using RanaImageTool.Services;

return await RunMainAsync(args).ConfigureAwait(false);

static async Task<int> RunMainAsync(string[] args)
{
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += handler;
    try
    {
        var console = new AppConsole(Console.Out, Console.Error, !Console.IsOutputRedirected);
        return await RanaImageApplication.RunAsync(args, console, cancellation.Token).ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}
