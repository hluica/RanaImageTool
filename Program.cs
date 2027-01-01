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
        IAnsiConsole stdout = ConsoleOutputFactory.Create(Console.Out, outputUsesColor, interactive: outputIsTerminal);
        IAnsiConsole stderr = ConsoleOutputFactory.Create(Console.Error, errorUsesColor, interactive: !Console.IsErrorRedirected);
        var console = new AppConsole(stdout, stderr, outputIsTerminal, outputUsesColor, errorUsesColor);
        IProgressUi progressUi = ProgressUiFactory.CreateForStdout(
            Console.Out,
            outputIsTerminal,
            outputUsesColor,
            GetTerminalWidth());
        return await RanaImageApplication.RunAsync(args, console, cancellation.Token, progressUi: progressUi).ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}

static int GetTerminalWidth()
{
    try
    {
        int width = Console.WindowWidth;
        return width > 0 ? width : 80;
    }
    catch
    {
        return 80;
    }
}
