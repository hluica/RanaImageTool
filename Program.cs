using RanaImageTool;
using RanaImageTool.Services;

using Spectre.Console;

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
        IAnsiConsole stdout = ConsoleOutputFactory.Create(Console.Out, ConsoleOutputCapabilities.DetectForStdout());
        IAnsiConsole stderr = ConsoleOutputFactory.Create(Console.Error, ConsoleOutputCapabilities.DetectForStderr());
        var console = new AppConsole(stdout, stderr, outputIsTerminal);
        return await RanaImageApplication.RunAsync(args, console, cancellation.Token).ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}
