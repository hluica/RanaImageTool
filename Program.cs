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
        bool outputIsTerminal = !Console.IsOutputRedirected;
        bool errorIsTerminal = !Console.IsErrorRedirected;
        string? noColor = Environment.GetEnvironmentVariable("NO_COLOR");
        string? term = Environment.GetEnvironmentVariable("TERM");
        var console = new AppConsole(
            Console.Out,
            Console.Error,
            outputIsTerminal,
            errorIsTerminal,
            ConsoleColorSupport.ShouldUseColor(outputIsTerminal, noColor, term),
            ConsoleColorSupport.ShouldUseColor(errorIsTerminal, noColor, term));
        return await RanaImageApplication.RunAsync(args, console, cancellation.Token).ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}
