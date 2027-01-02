using System.Globalization;

using RanaImageTool.Models;
using RanaImageTool.Scanning;

namespace RanaImageTool.Services;

public sealed class ScanProcessor(IFileTreeWalker walker, IAppConsole console, IProgressUi progress)
{
    private readonly IFileTreeWalker _walker = walker;
    private readonly IAppConsole _console = console;
    private readonly IProgressUi _progress = progress;

    public async Task<ScanSummary> ExecuteAsync(ScanOptions options, CancellationToken cancellationToken)
    {
        var summary = new ScanSummary();
        bool showProgress = ProgressUiExtensions.ShouldShow(options.Quiet, options.Verbose);
        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            _console.WriteErr("[CANCELLED] Operation cancelled before starting.");
            return summary;
        }

        string root;
        try
        {
            root = Path.GetFullPath(options.RootPath.Length == 0 ? Directory.GetCurrentDirectory() : options.RootPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            summary.RootError = $"Invalid root path: {ex.Message}";
            _console.WriteErr($"[ERROR] {ConsoleText.DisplayPath(summary.RootError)}");
            return summary;
        }

        if (!options.Quiet)
            _console.WriteOut($"[INFO] Scanning: {ConsoleText.DisplayPath(root)}");

        TraversalResult traversal;
        try
        {
            traversal = await _progress.RunStageAsync(
                showProgress,
                "Scanning",
                null,
                _ => _walker.WalkAsync(root, SupportedExtensions.Scan, options.IncludeHidden, cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            summary.Cancelled = true;
            _console.WriteErr("[CANCELLED] Operation cancelled.");
            return summary;
        }
        catch (Exception ex)
        {
            summary.RootError = $"Failed to scan the root directory: {ex.Message}";
            _console.WriteErr($"[ERROR] {ConsoleText.DisplayPath(summary.RootError)}");
            return summary;
        }

        if (traversal.RootError is not null)
        {
            summary.RootError = traversal.RootError;
            _console.WriteErr($"[ERROR] {ConsoleText.DisplayPath(summary.RootError)}");
            return summary;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            _console.WriteErr("[CANCELLED] Operation cancelled.");
            return summary;
        }

        summary.Skips.Add(traversal.Skips);
        summary.UnreadableDirectories.AddRange(traversal.UnreadableDirectories);
        summary.StaleTransactionDirectories.AddRange(traversal.StaleTransactionDirectories);

        try
        {
            _ = await _progress.RunStageAsync(
                showProgress,
                "Checking files",
                traversal.Files.Count,
                async handle =>
                {
                    foreach (var file in traversal.Files.OrderBy(f => f.FullPath, StringComparer.Ordinal))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            string extension = Path.GetExtension(file.FullPath);
                            bool readable;
                            try
                            {
                                await using var stream = new FileStream(
                                    file.FullPath,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.ReadWrite | FileShare.Delete,
                                    1,
                                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                                readable = true;
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                readable = false;
                            }

                            if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                                || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                            {
                                summary.JpegCount++;
                                if (!readable)
                                {
                                    summary.JpegUnreadable++;
                                    summary.UnreadableFiles.Add(file.FullPath);
                                }
                            }
                            else if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                            {
                                summary.PngCount++;
                                if (!readable)
                                {
                                    summary.PngUnreadable++;
                                    summary.UnreadableFiles.Add(file.FullPath);
                                }
                            }
                            else if (extension.Equals(".webp", StringComparison.OrdinalIgnoreCase))
                            {
                                summary.WebPCount++;
                                if (!readable)
                                {
                                    summary.WebPUnreadable++;
                                    summary.UnreadableFiles.Add(file.FullPath);
                                }
                            }
                        }
                        finally
                        {
                            handle.Advance();
                        }
                    }

                    return true;
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            summary.Cancelled = true;
            _console.WriteErr("[CANCELLED] Operation cancelled.");
            return summary;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            summary.Cancelled = true;
            _console.WriteErr("[CANCELLED] Operation cancelled.");
            return summary;
        }

        if (!options.Quiet)
            _console.WriteOut($"[INFO] Scan complete: {summary.TotalCount} matching file(s), {summary.TotalUnreadable} unreadable file(s), {summary.UnreadableDirectories.Count} unreadable directory(ies).");

        WriteTable(summary);

        _console.WriteOut($"Hidden files: {summary.Skips.HiddenFiles}");
        _console.WriteOut($"Hidden directories: {summary.Skips.HiddenDirectories}");
        _console.WriteOut($"Symbolic links/junctions: {summary.Skips.SymbolicLinks}");
        _console.WriteOut($"Unreadable directories: {summary.Skips.UnreadableDirectories}");

        if (!options.Quiet
            && (summary.Skips.HiddenFiles + summary.Skips.HiddenDirectories + summary.Skips.SymbolicLinks) > 0)
        {
            _console.WriteErr($"[WARNING] Skipped {summary.Skips.HiddenFiles} hidden file(s), {summary.Skips.HiddenDirectories} hidden directory(ies), and {summary.Skips.SymbolicLinks} symbolic link(s)/junction(s).");
        }

        if (!options.Quiet && summary.TotalCount == 0)
            _console.WriteErr("[WARNING] No matching image files were found.");

        if (options.Verbose)
        {
            foreach (string path in traversal.HiddenFilePaths)
                _console.WriteVerbose($"skipped hidden file: {ConsoleText.DisplayPath(path)}");
            foreach (string path in traversal.HiddenDirectoryPaths)
                _console.WriteVerbose($"skipped hidden directory: {ConsoleText.DisplayPath(path)}");
            foreach (string path in traversal.SymbolicLinkPaths)
                _console.WriteVerbose($"skipped symbolic link/junction: {ConsoleText.DisplayPath(path)}");
            foreach (string path in summary.UnreadableDirectories)
                _console.WriteVerbose($"unreadable directory: {ConsoleText.DisplayPath(path)}");
            foreach (string path in summary.UnreadableFiles)
                _console.WriteVerbose($"unreadable file: {ConsoleText.DisplayPath(path)}");
            foreach (string path in summary.StaleTransactionDirectories)
                _console.WriteVerbose($"leftover transaction directory: {ConsoleText.DisplayPath(path)}");
        }

        if (summary.TotalUnreadable > 0 || summary.UnreadableDirectories.Count > 0 || summary.StaleTransactionDirectories.Count > 0)
        {
            summary.EnvironmentFailure = true;
            _console.WriteErr($"[ERROR] Scan incomplete: {summary.TotalUnreadable} unreadable file(s), {summary.UnreadableDirectories.Count} unreadable directory(ies), and {summary.StaleTransactionDirectories.Count} leftover transaction directory(ies).");
        }

        return summary;
    }

    private void WriteTable(ScanSummary summary)
    {
        _console.WriteOut(string.Format(CultureInfo.InvariantCulture, "{0,-8}{1,8}{2,13}", "Format", "Count", "Unreadable"));
        _console.WriteOut(string.Format(CultureInfo.InvariantCulture, "{0,-8}{1,8}{2,13}", "JPEG", summary.JpegCount, summary.JpegUnreadable));
        _console.WriteOut(string.Format(CultureInfo.InvariantCulture, "{0,-8}{1,8}{2,13}", "PNG", summary.PngCount, summary.PngUnreadable));
        _console.WriteOut(string.Format(CultureInfo.InvariantCulture, "{0,-8}{1,8}{2,13}", "WebP", summary.WebPCount, summary.WebPUnreadable));
        _console.WriteOut(string.Format(CultureInfo.InvariantCulture, "{0,-8}{1,8}{2,13}", "Total", summary.TotalCount, summary.TotalUnreadable));
    }
}
