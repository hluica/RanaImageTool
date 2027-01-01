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
        bool outputUsesColor = ConsoleOutputCapabilities.DetectForStdout();
        bool errorUsesColor = ConsoleOutputCapabilities.DetectForStderr();
        IAnsiConsole stdout = ConsoleOutputFactory.Create(Console.Out, outputUsesColor);
        IAnsiConsole stderr = ConsoleOutputFactory.Create(Console.Error, errorUsesColor);
        var console = new AppConsole(stdout, stderr, outputIsTerminal, outputUsesColor, errorUsesColor);
        return await RanaImageApplication.RunAsync(args, console, cancellation.Token).ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}
