using System.Diagnostics;
using System.Text.RegularExpressions;

using RanaImageTool.Tests.Output;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Performance;

[Trait("Category", "Performance")]
public sealed class PerformanceTests
{
    [Fact]
    public async Task LinuxConvertOfTwelveLargeJpegsAtDefaultBudgetStaysBelowOneGiB()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var temp = new TempDirectory();
        for (int i = 0; i < 12; i++)
            _ = OutputTestSupport.CreateJpeg(temp.PathOf($"image-{i:00}.jpg"), 2000, 2000, (byte)i);

        string toolAssembly = typeof(RanaImageApplication).Assembly.Location;
        var start = new ProcessStartInfo("/usr/bin/time")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-v");
        start.ArgumentList.Add("dotnet");
        start.ArgumentList.Add(toolAssembly);
        start.ArgumentList.Add("convert");
        start.ArgumentList.Add("-p");
        start.ArgumentList.Add(temp.Root);
        start.ArgumentList.Add("--quiet");

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start /usr/bin/time.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string timeOutput = await stderr;
            string toolOutput = await stdout;

            Assert.True(process.ExitCode == 0, $"Tool exited {process.ExitCode}. stdout: {toolOutput} stderr: {timeOutput}");
            var match = Regex.Match(timeOutput, @"Maximum resident set size \(kbytes\):\s*(\d+)", RegexOptions.CultureInvariant);
            Assert.True(match.Success, "GNU time did not report maximum RSS. stderr: " + timeOutput);
            long peakKiB = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(peakKiB, 1, 1_048_576);

            Assert.Equal(12, Directory.EnumerateFiles(temp.Root, "*.png").Count());
            Assert.Empty(Directory.EnumerateFiles(temp.Root, "*.jpg"));
            Assert.Empty(OutputTestSupport.TransactionDirectories(temp.Root));
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
    }
}
