using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using RanaImageTool.Services;
using RanaImageTool.Tests.TestHelpers;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace RanaImageTool.Tests.Output;

internal sealed class CheckpointObserver(Action<string, string?>? onCheckpoint = null) : IOperationObserver
{
    private readonly object _gate = new();
    private readonly List<string> _seen = [];
    private readonly Action<string, string?>? _onCheckpoint = onCheckpoint;

    public IReadOnlyList<string> Seen
    {
        get
        {
            lock (_gate)
                return [.. _seen];
        }
    }

    public void Checkpoint(string stage, string? path)
    {
        lock (_gate)
        {
            _seen.Add(stage);
        }

        _onCheckpoint?.Invoke(stage, path);
    }
}

internal static class OutputTestSupport
{
    public static string CreateJpeg(string path, int width = 32, int height = 24, byte r = 20, byte g = 120, byte b = 200)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = new Image<Rgb24>(width, height);
        Rgb24 color = new(r, g, b);
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
                accessor.GetRowSpan(y).Fill(color);
        });
        image.Save(path, new JpegEncoder { Quality = 85 });
        return path;
    }

    public static string CreatePng(string path, int width = 32, int height = 24, byte r = 200, byte g = 80, byte b = 20)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = new Image<Rgba32>(width, height);
        Rgba32 color = new(r, g, b, 255);
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
                accessor.GetRowSpan(y).Fill(color);
        });
        image.Save(path, new PngEncoder());
        return path;
    }

    public static void WriteCraftedJpeg(string path, int width, int height, int padding = 0)
    {
        var bytes = new List<byte>
        {
            0xFF,
            0xD8,
            0xFF,
            0xC0,
            0x00,
            0x0B,
            0x08,
            (byte)(height >> 8),
            (byte)height,
            (byte)(width >> 8),
            (byte)width
        };
        bytes.AddRange([0x01, 0x01, 0x11, 0x00]);
        bytes.AddRange(Enumerable.Repeat((byte)0, padding));
        bytes.AddRange([0xFF, 0xD9]);
        File.WriteAllBytes(path, [.. bytes]);
    }

    public static string Snapshot(string root)
    {
        var lines = new List<string>();
        foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, path);
            byte[] hash = SHA256.HashData(File.ReadAllBytes(path));
            lines.Add(relative + "|" + Convert.ToHexString(hash));
        }

        foreach (string directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
            lines.Add("DIR: " + Path.GetRelativePath(root, directory));

        return string.Join("\n", lines);
    }

    public static List<string> TransactionDirectories(string root)
        => [.. Directory.EnumerateDirectories(root, ".rana-image-tool-txn-*", SearchOption.AllDirectories)
            .Select(Path.GetFullPath)
            .OrderBy(p => p, StringComparer.Ordinal)];

    public static void AssertNoTransactionDirectories(string root)
        => Assert.Empty(TransactionDirectories(root));

    public static async Task<CliResult> RunAsync(
        string[] args,
        IOperationObserver? observer = null,
        CancellationToken cancellationToken = default) => await CliTestHost.RunAsync(
            args,
            cancellationToken,
            observer is null ? null : services => services.AddSingleton<IOperationObserver>(observer)).ConfigureAwait(false);
}
