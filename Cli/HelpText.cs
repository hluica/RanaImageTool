using RanaImageTool.Models;

namespace RanaImageTool.Cli;

public static class HelpText
{
    public static string ForRoot()
    {
        return string.Join(Environment.NewLine, new[]
        {
            "RanaImageTool 5.2.0",
            "",
            "A .NET CLI for batch image scanning, JPEG/WebP to PNG conversion, and PPI metadata editing.",
            "",
            "Usage:",
            "  RanaImageTool <command> [options]",
            "  RanaImageTool --help | -h",
            "  RanaImageTool --version | -v",
            "",
            "Commands:",
            "  webp     Convert static WebP files to static PNG and delete sources after commit.",
            "  convert  Convert static JPEG files to static PNG and delete sources after commit.",
            "  setppi   Set PPI on static JPEG/PNG files without re-encoding pixels.",
            "  scan     Count JPEG/PNG/WebP files by extension and report readability.",
            "",
            "Common behavior:",
            "  Commands and options are case-sensitive. Unknown options and invalid values exit with code 2.",
            "  Only standard static images are accepted. APNG, animated WebP, truncated files, CRC errors,",
            "  and trailing data after JPEG EOI or PNG IEND are rejected per item.",
            "  Outputs stay in each source file's directory; webp/convert fail if a target already exists.",
            "  setppi updates matching extensions in place; its mismatched-extension targets must not exist.",
            "  Input/output operations are limited to the requested root; nested symbolic links are skipped.",
            "  Unix output files are 0600 and transaction directories 0700; Windows inherits directory ACLs.",
            "  Exit codes: 0 success/no output (with warning), 1 partial/environment failure, 2 usage error, 130 cancelled.",
            "  Interactive stdout with ANSI colors shows stage progress unless --quiet/--verbose; redirected,",
            "  NO_COLOR, or TERM=dumb output stays plain and all stable logs are preserved.",
            "  Windows and Linux are the release-gate platforms; macOS is not a required check.",
            "",
            "Run 'RanaImageTool <command> --help' for command options and defaults.",
        });
    }

    public static string ForCommand(CommandKind kind)
    {
        string command = kind switch
        {
            CommandKind.Webp => "webp",
            CommandKind.Convert => "convert",
            CommandKind.SetPpi => "setppi",
            _ => "scan",
        };

        var lines = new List<string>
        {
            $"RanaImageTool {command}",
            "",
        };

        switch (kind)
        {
            case CommandKind.Webp:
                lines.Add("Convert static WebP files (.webp) to static PNG. Sources are deleted only after a successful commit.");
                break;
            case CommandKind.Convert:
                lines.Add("Convert static JPEG files (.jpg/.jpeg) to static PNG. Sources are deleted only after a successful commit.");
                break;
            case CommandKind.SetPpi:
                lines.Add("Set PPI on static JPEG/PNG files (.jpg/.jpeg/.png) without re-encoding pixel data.");
                break;
            case CommandKind.Scan:
                lines.Add("Count files by extension and report unreadable files/directories and skipped entries.");
                break;
        }

        lines.Add("");
        lines.Add("Usage:");
        lines.Add($"  RanaImageTool {command} [options]");
        lines.Add("");
        lines.Add("Options:");
        lines.Add("  -p, --path <PATH>             Directory to process recursively. Default: current directory.");

        if (kind != CommandKind.Scan)
        {
            lines.Add("      --memory-budget <INT>    Image memory budget in MiB. Range: 64-16384. Default: 1024.");
        }

        lines.Add("      --include-hidden          Include Hidden/System files and directories; links/junctions remain skipped.");
        lines.Add(kind == CommandKind.Scan
            ? "      --verbose                 List skipped/unreadable paths on stderr after scan; no progress. Cannot combine with --quiet."
            : "      --verbose                 Write real-time start/ok/failed diagnostics to stderr; no progress. Cannot combine with --quiet.");
        lines.Add("      --quiet                   Suppress INFO/SUCCESS/dynamic progress/WARNING; errors and failures remain.");

        if (kind == CommandKind.SetPpi)
        {
            lines.Add("      --val [PPI]               Fixed PPI from 1 to 65535. Omitting the value uses 144.");
            lines.Add("                                Explicit 0, negatives, decimals, or values above 65535 exit 2.");
            lines.Add("      --linear                  PPI = clamp(trunc(displayWidth / 10), 1, 65535). Default when --val is omitted.");
            lines.Add("                                Cannot be combined with --val.");
        }

        lines.Add("  -h, --help                    Show this help and exit 0.");
        lines.Add("");
        lines.Add("Behavior:");
        switch (kind)
        {
            case CommandKind.Webp:
                lines.Add("  - Input must be a single-frame static WebP; output is a single-frame static PNG.");
                lines.Add("  - Effective DPI comes from EXIF; if invalid or absent, output uses 72 PPI.");
                lines.Add("  - EXIF Orientation 1-8 is applied to pixels and removed from output.");
                lines.Add("  - Output PNG has pHYs as its only resolution source (no eXIf resolution tags).");
                break;
            case CommandKind.Convert:
                lines.Add("  - Input must be static JPEG (baseline or progressive); output is static PNG.");
                lines.Add("  - Effective DPI: valid EXIF, then valid JFIF; otherwise 72 PPI.");
                lines.Add("  - EXIF Orientation 1-8 is applied to pixels and removed from output.");
                lines.Add("  - Output PNG has pHYs as its only resolution source (no eXIf resolution tags).");
                break;
            case CommandKind.SetPpi:
                lines.Add("  - Input must be static JPEG or static PNG; content is fully decoded for validation but never re-encoded.");
                lines.Add("  - Matching extensions are preserved (.jpg stays .jpg, .jpeg stays .jpeg, .png stays .png).");
                lines.Add("  - Mismatched content uses .jpg for JPEG or .png for PNG and removes the source after commit.");
                lines.Add("  - JPEG writes EXIF resolution and neutralizes JFIF absolute density.");
                lines.Add("  - PNG writes one pHYs chunk and removes eXIf resolution tags.");
                lines.Add("  - Orientation is preserved; linear PPI uses display width (5-8 swaps width/height).");
                break;
            case CommandKind.Scan:
                lines.Add("  - Counts .jpg/.jpeg as JPEG, .png as PNG, and .webp as WebP by extension only.");
                lines.Add("  - Does not validate image content. Count includes unreadable files; Unreadable is a subset.");
                lines.Add("  - Hidden/System entries are skipped unless --include-hidden; nested links/junctions are always skipped.");
                lines.Add("  - Unreadable files/directories or leftover transaction directories exit 1; skips alone are warnings.");
                lines.Add("  - The table lists Format, Count, and Unreadable; Total is the sum of the three format rows.");
                break;
        }

        if (kind is CommandKind.Webp or CommandKind.Convert)
        {
            lines.Add("  - Existing targets, duplicate targets, and target/source collisions fail before writes.");
            lines.Add("  - Outputs are never renamed or overwritten; targets are derived from the source names.");
        }
        else if (kind == CommandKind.SetPpi)
        {
            lines.Add("  - Matching-extension files are updated in place; existing mismatched-extension targets fail.");
            lines.Add("  - Outputs are never renamed or overwritten; conflicts cause exit code 1 and zero writes.");
        }
        if (kind != CommandKind.Scan)
        {
            lines.Add("  - [SUCCESS] is printed only when at least one output commits with exit code 0.");
            lines.Add("  - Empty or all-candidate-failure batches exit 0 with a warning and no outputs.");
            lines.Add("  - Partial success, environment, or transaction failure exits 1; cancellation before commit exits 130.");
        }
        lines.Add("  - Use --path=-name for a directory name beginning with '-'.");
        lines.Add("  - Progress bars appear only on interactive color stdout without --quiet/--verbose; stable logs remain.");
        return string.Join(Environment.NewLine, lines);
    }
}
