using System.Reflection;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.IO;

using RanaImageTool.Cli;
using RanaImageTool.Commands;
using RanaImageTool.Imaging;
using RanaImageTool.Models;
using RanaImageTool.Output;
using RanaImageTool.Scanning;
using RanaImageTool.Services;
using RanaImageTool.Settings;

using Spectre.Console.Cli;

namespace RanaImageTool;

public static class RanaImageApplication
{
    public static async Task<int> RunAsync(
        string[] args,
        IAppConsole console,
        CancellationToken cancellationToken = default,
        Action<IServiceCollection>? configureServices = null,
        IProgressUi? progressUi = null)
    {
        ParsedInvocation parsed;
        try
        {
            parsed = CommandLineParser.Parse(args, Directory.GetCurrentDirectory());
        }
        catch (Exception ex)
        {
            console.WriteErr($"[ERROR] Invalid arguments: {ConsoleText.DisplayPath(ex.Message)}");
            return 2;
        }

        if (parsed.Action == CliAction.Error)
        {
            console.WriteErr($"[ERROR] {ConsoleText.DisplayPath(parsed.Error)}");
            return 2;
        }

        if (parsed.Action == CliAction.Help)
        {
            console.WriteHelp(parsed.Kind is null ? HelpText.ForRoot() : HelpText.ForCommand(parsed.Kind.Value));
            return 0;
        }

        if (parsed.Action == CliAction.Version)
        {
            console.WriteOut(GetVersion());
            return 0;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            console.WriteErr("[CANCELLED] Operation cancelled before starting.");
            return 130;
        }

        var services = new ServiceCollection();
        _ = services.AddSingleton(console);
        _ = services.AddSingleton<IAppConsole>(console);
        _ = services.AddSingleton<IProgressUi>(progressUi ?? NullProgressUi.Instance);
        _ = services.AddSingleton<IOperationObserver>(NullOperationObserver.Instance);
        _ = services.AddSingleton(_ => new RecyclableMemoryStreamManager(new RecyclableMemoryStreamManager.Options
        {
            BlockSize = 131072,
            LargeBufferMultiple = 1048576,
            MaximumBufferSize = 134217728,
            MaximumSmallPoolFreeBytes = 67108864L,
            MaximumLargePoolFreeBytes = 134217728L,
            GenerateCallStacks = false,
        }));
        _ = services.AddSingleton<IImageProcessor, ImageProcessor>();
        _ = services.AddSingleton<IFileTreeWalker, FileTreeWalker>();
        _ = services.AddSingleton<IOutputPlanner, OutputPlanner>();
        _ = services.AddSingleton<IOutputTransactionFactory, OutputTransactionFactory>();
        _ = services.AddSingleton<BatchProcessor>();
        _ = services.AddSingleton<ScanProcessor>();
        _ = services.AddSingleton<WebpToPngCommand>();
        _ = services.AddSingleton<JpgToPngCommand>();
        _ = services.AddSingleton<SetPpiCommand>();
        _ = services.AddSingleton<ScanCommand>();
        configureServices?.Invoke(services);

        bool verbose = parsed.Settings is CommonSettings { Verbose: true };
        using var provider = services.BuildServiceProvider();
        try
        {
            return parsed.Kind switch
            {
                CommandKind.Webp => await provider.GetRequiredService<WebpToPngCommand>()
                    .RunAsync((ImageCommandSettings)parsed.Settings!, cancellationToken).ConfigureAwait(false),
                CommandKind.Convert => await provider.GetRequiredService<JpgToPngCommand>()
                    .RunAsync((ImageCommandSettings)parsed.Settings!, cancellationToken).ConfigureAwait(false),
                CommandKind.SetPpi => await provider.GetRequiredService<SetPpiCommand>()
                    .RunAsync((PpiSettings)parsed.Settings!, cancellationToken).ConfigureAwait(false),
                CommandKind.Scan => await provider.GetRequiredService<ScanCommand>()
                    .RunAsync((CommonSettings)parsed.Settings!, cancellationToken).ConfigureAwait(false),
                _ => 2,
            };
        }
        catch (OperationCanceledException)
        {
            console.WriteErr("[CANCELLED] Operation cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            console.WriteErr($"[ERROR] Unexpected failure: {ConsoleText.DisplayPath(ex.Message)}");
            if (verbose)
                console.WriteErrRaw(ex.ToString() + Environment.NewLine);
            return 1;
        }
    }

    public static string GetVersion()
    {
        string? version = typeof(RanaImageApplication).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        return string.IsNullOrWhiteSpace(version) ? "5.2.0" : version;
    }
}
