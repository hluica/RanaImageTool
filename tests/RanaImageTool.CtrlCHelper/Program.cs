using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

using Microsoft.Win32.SafeHandles;

namespace RanaImageTool.CtrlCHelper;

internal static partial class Program
{
    private const int STD_OUTPUT_HANDLE = -11;
    private const int STD_ERROR_HANDLE = -12;

    public static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("RanaImageTool.CtrlCHelper only supports Windows.");
            return 2;
        }

        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: RanaImageTool.CtrlCHelper <tool-assembly> <tool-args...>");
            return 2;
        }

        try
        {
            return await RunWindowsAsync(args).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("CTRL_C_EVENT helper failed: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunWindowsAsync(string[] args)
    {
        IntPtr outputHandle = GetStdHandle(STD_OUTPUT_HANDLE);
        IntPtr errorHandle = GetStdHandle(STD_ERROR_HANDLE);
        if (outputHandle == IntPtr.Zero || outputHandle == new IntPtr(-1)
            || errorHandle == IntPtr.Zero || errorHandle == new IntPtr(-1))
        {
            throw new InvalidOperationException("Parent stdout/stderr handles are not available.");
        }

        using var parentOut = new FileStream(new SafeFileHandle(outputHandle, ownsHandle: false), FileAccess.Write);
        using var parentErr = new FileStream(new SafeFileHandle(errorHandle, ownsHandle: false), FileAccess.Write);
        using var parentOutWriter = new StreamWriter(parentOut, new UTF8Encoding(false)) { AutoFlush = true };
        using var parentErrWriter = new StreamWriter(parentErr, new UTF8Encoding(false)) { AutoFlush = true };

        _ = FreeConsole();
        if (!AllocConsole())
            throw new InvalidOperationException("AllocConsole failed; a private console could not be created.");

        try
        {
            string toolAssembly = Path.GetFullPath(args[0]);
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            start.ArgumentList.Add(toolAssembly);
            for (int i = 1; i < args.Length; i++)
                start.ArgumentList.Add(args[i]);

            using var child = Process.Start(start)
                ?? throw new InvalidOperationException("Could not start the tool process.");
            // Install the helper's ignore handler only after the child has been created so the
            // child does not inherit an ignore-CTRL_C attribute from this process.
            if (!SetConsoleCtrlHandler(IntPtr.Zero, true))
            {
                try
                {
                    child.Kill(entireProcessTree: true);
                }
                catch { }
                throw new InvalidOperationException("SetConsoleCtrlHandler could not ignore CTRL_C_EVENT in the helper.");
            }
            var scanning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stdoutTask = ForwardAsync(child.StandardOutput, parentOutWriter, scanning, forwardLine: true);
            var stderrTask = ForwardAsync(child.StandardError, parentErrWriter, scanning, forwardLine: false);
            try
            {
                var completed = await Task.WhenAny(
                    scanning.Task,
                    child.WaitForExitAsync(),
                    Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                if (child.HasExited)
                {
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                    return child.ExitCode;
                }

                if (completed != scanning.Task)
                {
                    parentErrWriter.WriteLine("Timed out waiting for the tool to print [INFO] Scanning.");
                    try
                    {
                        child.Kill(entireProcessTree: true);
                    }
                    catch { }
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                    return 1;
                }

                if (!GenerateConsoleCtrlEvent(0, 0))
                {
                    parentErrWriter.WriteLine("GenerateConsoleCtrlEvent(CTRL_C_EVENT) failed: " + Marshal.GetLastWin32Error());
                    try
                    {
                        child.Kill(entireProcessTree: true);
                    }
                    catch { }
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                    return 1;
                }

                _ = await Task.WhenAny(child.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                if (!child.HasExited)
                {
                    parentErrWriter.WriteLine("Timed out waiting for the tool to exit after CTRL_C_EVENT.");
                    try
                    {
                        child.Kill(entireProcessTree: true);
                    }
                    catch { }
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                    return 1;
                }

                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                return child.ExitCode;
            }
            finally
            {
                if (!child.HasExited)
                {
                    try
                    {
                        child.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
        }
        finally
        {
            _ = SetConsoleCtrlHandler(IntPtr.Zero, false);
            _ = FreeConsole();
        }
    }

    private static async Task ForwardAsync(
        StreamReader reader,
        TextWriter parent,
        TaskCompletionSource scanning,
        bool forwardLine)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                await parent.WriteLineAsync(line).ConfigureAwait(false);
                if (forwardLine && line.Contains("[INFO] Scanning", StringComparison.Ordinal))
                    _ = scanning.TrySetResult();
            }
        }
        catch (Exception ex)
        {
            await parent.WriteLineAsync("Failed to forward child output: " + ex.Message).ConfigureAwait(false);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllocConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(IntPtr handlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);
}
