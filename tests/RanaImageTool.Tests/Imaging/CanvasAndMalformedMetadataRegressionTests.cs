using Microsoft.Extensions.DependencyInjection;

using RanaImageTool.Imaging;
using RanaImageTool.Models;
using RanaImageTool.Services;
using RanaImageTool.Tests.TestHelpers;

namespace RanaImageTool.Tests.Imaging;

[Trait("Category", "Image")]
[Trait("Category", "Ppi")]
public sealed class CanvasAndMalformedMetadataRegressionTests
{
    [Fact]
    public async Task WebpCanvasAndBitstreamDimensionMismatchFailsDuringHeaderInspection()
    {
        using var temp = new TempDirectory();
        byte[] webp = await ImageFixtureFactory.CreateWebpAsync(32, 24);
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(XResolutionNumerator: 72, YResolutionNumerator: 72, ResolutionUnit: 2));
        byte[] mismatched = ImageFixtureFactory.AddWebpExif(webp, tiff, width: 31, height: 24);
        string path = temp.PathOf("mismatch.webp");
        await File.WriteAllBytesAsync(path, mismatched);

        var processor = new ImageProcessor();
        ImageValidationException headerError = await Assert.ThrowsAsync<ImageValidationException>(
            () => processor.ReadHeaderAsync(path, CancellationToken.None));
        Assert.Contains("canvas dimensions", headerError.Message, StringComparison.OrdinalIgnoreCase);

        var observer = new RecordingObserver();
        CliResult result = await CliTestHost.RunAsync(
            ["webp", "-p", temp.Root],
            configureServices: services => services.AddSingleton<IOperationObserver>(observer));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(mismatched, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(temp.PathOf("mismatch.png")));
        AssertNoTransactionResidue(temp.Root);
        Assert.DoesNotContain("budget-acquired", observer.Checkpoints);
        Assert.DoesNotContain("read", observer.Checkpoints);
        Assert.DoesNotContain("decode", observer.Checkpoints);
        Assert.DoesNotContain("before-stage", observer.Checkpoints);
        Assert.DoesNotContain("staged", observer.Checkpoints);
        Assert.DoesNotContain("before-commit", observer.Checkpoints);
    }

    [Fact]
    public async Task JpegWithCorruptExifTiffHeaderIsRewrittenWithSingleCanonicalExif()
    {
        using var temp = new TempDirectory();
        string inPlaceDir = temp.CreateDirectory("in-place");
        string mismatchedDir = temp.CreateDirectory("mismatched");
        byte[] validTiff = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 6,
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2,
            Artist: "Lost metadata"));
        byte[] corruptTiff = CorruptTiffHeader(validTiff);
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(64, 32);
        jpeg = ImageFixtureFactory.SetJfif(jpeg, 1, 100, 100);
        jpeg = ImageFixtureFactory.WithJpegExif(jpeg, corruptTiff);
        string inPlacePath = Path.Combine(inPlaceDir, "damaged.jpg");
        await File.WriteAllBytesAsync(inPlacePath, jpeg);
        ImageTestInspector.JpegInfo inputInfo = ImageTestInspector.InspectJpeg(jpeg);
        Assert.Single(inputInfo.ExifTiffs);

        CliResult inPlaceResult = await CliTestHost.RunAsync(["setppi", "-p", inPlaceDir, "--val", "300"]);
        Assert.Equal(0, inPlaceResult.ExitCode);
        byte[] output = await File.ReadAllBytesAsync(inPlacePath);
        AssertCanonicalJpeg(jpeg, output);
        Assert.NotEqual(jpeg, output);
        Assert.Equal(new[] { "damaged.jpg" }, Directory.EnumerateFiles(inPlaceDir).Select(path => Path.GetFileName(path)!).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        AssertNoTransactionResidue(inPlaceDir);

        string sourcePath = Path.Combine(mismatchedDir, "damaged.png");
        string targetPath = Path.Combine(mismatchedDir, "damaged.jpg");
        await File.WriteAllBytesAsync(sourcePath, jpeg);
        CliResult corrected = await CliTestHost.RunAsync(["setppi", "-p", mismatchedDir, "--val", "300"]);
        Assert.Equal(0, corrected.ExitCode);
        Assert.False(File.Exists(sourcePath));
        Assert.True(File.Exists(targetPath));
        Assert.Equal(new[] { "damaged.jpg" }, Directory.EnumerateFiles(mismatchedDir).Select(path => Path.GetFileName(path)!).ToArray());
        AssertCanonicalJpeg(jpeg, await File.ReadAllBytesAsync(targetPath));
        AssertNoTransactionResidue(mismatchedDir);
    }

    [Fact]
    public async Task PngWithCorruptExifTiffHeaderDropsExifAndRewritesOnlyPhys()
    {
        using var temp = new TempDirectory();
        string inPlaceDir = temp.CreateDirectory("in-place");
        string mismatchedDir = temp.CreateDirectory("mismatched");
        byte[] validTiff = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 3,
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2,
            Artist: "Lost metadata"));
        byte[] corruptTiff = CorruptTiffHeader(validTiff);
        byte[] png = ImageFixtureFactory.PngWithMetadata(
            await ImageFixtureFactory.CreatePngAsync(20, 10),
            corruptTiff,
            (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 1));
        string inPlacePath = Path.Combine(inPlaceDir, "damaged.png");
        await File.WriteAllBytesAsync(inPlacePath, png);
        ImageTestInspector.PngInfo inputInfo = ImageTestInspector.InspectPng(png);
        Assert.Single(inputInfo.ExifTiffs);

        CliResult inPlaceResult = await CliTestHost.RunAsync(["setppi", "-p", inPlaceDir, "--val", "300"]);
        Assert.Equal(0, inPlaceResult.ExitCode);
        byte[] output = await File.ReadAllBytesAsync(inPlacePath);
        AssertCanonicalPng(png, output);
        Assert.NotEqual(png, output);
        Assert.Equal(new[] { "damaged.png" }, Directory.EnumerateFiles(inPlaceDir).Select(path => Path.GetFileName(path)!).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        AssertNoTransactionResidue(inPlaceDir);

        string sourcePath = Path.Combine(mismatchedDir, "damaged.jpg");
        string targetPath = Path.Combine(mismatchedDir, "damaged.png");
        await File.WriteAllBytesAsync(sourcePath, png);
        CliResult corrected = await CliTestHost.RunAsync(["setppi", "-p", mismatchedDir, "--val", "300"]);
        Assert.Equal(0, corrected.ExitCode);
        Assert.False(File.Exists(sourcePath));
        Assert.True(File.Exists(targetPath));
        Assert.Equal(new[] { "damaged.png" }, Directory.EnumerateFiles(mismatchedDir).Select(path => Path.GetFileName(path)!).ToArray());
        AssertCanonicalPng(png, await File.ReadAllBytesAsync(targetPath));
        AssertNoTransactionResidue(mismatchedDir);
    }

    private static byte[] CorruptTiffHeader(byte[] tiff)
    {
        Assert.True(tiff.Length >= 8);
        byte[] corrupt = (byte[])tiff.Clone();
        corrupt[0] = (byte)'X';
        corrupt[1] = (byte)'Y';
        return corrupt;
    }

    private static void AssertCanonicalJpeg(byte[] input, byte[] output)
    {
        ImageTestInspector.JpegInfo before = ImageTestInspector.InspectJpeg(input);
        ImageTestInspector.JpegInfo after = ImageTestInspector.InspectJpeg(output);
        Assert.Single(after.ExifTiffs);
        ImageTestInspector.TiffInfo exif = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((300u, 1u), exif.GetRational(ImageTestInspector.TagXResolution));
        Assert.Equal((300u, 1u), exif.GetRational(ImageTestInspector.TagYResolution));
        Assert.Equal((ushort)2, exif.GetShort(ImageTestInspector.TagResolutionUnit)!.Value);
        Assert.NotNull(after.Jfif);
        Assert.Equal((byte)0, after.Jfif!.Units);
        Assert.Equal((ushort)1, after.Jfif.XDensity);
        Assert.Equal((ushort)1, after.Jfif.YDensity);
        Assert.Equal(input.AsSpan(before.SosOffset).ToArray(), output.AsSpan(after.SosOffset).ToArray());
    }

    private static void AssertCanonicalPng(byte[] input, byte[] output)
    {
        ImageTestInspector.PngInfo before = ImageTestInspector.InspectPng(input);
        ImageTestInspector.PngInfo after = ImageTestInspector.InspectPng(output);
        Assert.Equal(before.Idat, after.Idat);
        Assert.Empty(after.ExifTiffs);
        Assert.DoesNotContain("eXIf", after.ChunkTypes);
        Assert.Single(after.Phys);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), after.Phys[0].X);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), after.Phys[0].Y);
        Assert.Equal((byte)1, after.Phys[0].Unit);
    }

    private static void AssertNoTransactionResidue(string root)
    {
        Assert.Empty(Directory.EnumerateDirectories(root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(root, "*.tmp_*", SearchOption.AllDirectories));
    }

    private sealed class RecordingObserver : IOperationObserver
    {
        private readonly object _gate = new();
        private readonly List<string> _checkpoints = [];

        public string[] Checkpoints
        {
            get { lock (_gate) return _checkpoints.ToArray(); }
        }

        public void Checkpoint(string stage, string? path)
        {
            lock (_gate) _checkpoints.Add(stage);
        }
    }
}
