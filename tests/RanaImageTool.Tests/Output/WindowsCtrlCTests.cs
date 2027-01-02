using System.Diagnostics;

using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Output;

[Trait("Category", "Output")]
public sealed class WindowsCtrlCTests
{
    [Fact]
    public async Task WindowsCtrlCEventBeforeCommitReturns130AndLeavesNoOutput()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string helper = Path.Combine(AppContext.BaseDirectory, "CtrlCHelper", "RanaImageTool.CtrlCHelper.dll");
        Assert.True(File.Exists(helper), "CTRL_C_EVENT helper was not copied to the test output: " + helper);
        using var temp = new TempDirectory();
        for (int i = 0; i < 24; i++)
            _ = OutputTestSupport.CreateJpeg(temp.PathOf($"image-{i:00}.jpg"), 2000, 2000, (byte)i);

        string toolAssembly = typeof(RanaImageApplication).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(helper);
        start.ArgumentList.Add(toolAssembly);
        start.ArgumentList.Add("convert");
        start.ArgumentList.Add("-p");
        start.ArgumentList.Add(temp.Root);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the CTRL_C_EVENT helper.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string helperOut = await stdout;
            string helperErr = await stderr;

            Assert.True(process.ExitCode == 130, $"Helper/tool exited {process.ExitCode}. stdout: {helperOut} stderr: {helperErr}");
            Assert.Contains("[CANCELLED]", helperErr, StringComparison.Ordinal);
            Assert.False(File.Exists(temp.PathOf("image-00.png")));
            Assert.True(File.Exists(temp.PathOf("image-00.jpg")));
            OutputTestSupport.AssertNoTransactionDirectories(temp.Root);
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
