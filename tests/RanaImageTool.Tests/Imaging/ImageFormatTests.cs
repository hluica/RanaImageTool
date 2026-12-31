using System.Buffers.Binary;

using RanaImageTool.Imaging;
using RanaImageTool.Models;
using RanaImageTool.Tests.TestHelpers;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace RanaImageTool.Tests.Imaging;

[Trait("Category", "Image")]
public sealed class ImageFormatTests
{
    [Fact]
    public async Task ValidStaticInputsAreConvertedAndSourcesDeletedOnlyOnSuccess()
    {
        using var temp = new TempDirectory();
        string jpegPath = temp.PathOf("photo.jpg");
        string webpPath = temp.PathOf("picture.webp");
        string pngPath = temp.PathOf("already.png");
        await File.WriteAllBytesAsync(jpegPath, await ImageFixtureFactory.CreateJpegAsync(32, 24, progressive: true));
        await File.WriteAllBytesAsync(webpPath, await ImageFixtureFactory.CreateWebpAsync(32, 24, (x, _) => new Rgba32(40, 120, 210, x < 16 ? (byte)255 : (byte)80)));
        await File.WriteAllBytesAsync(pngPath, await ImageFixtureFactory.CreatePngAsync(32, 24));

        CliResult convert = await CliTestHost.RunAsync(["convert", "-p", temp.Root]);
        Assert.Equal(0, convert.ExitCode);
        Assert.True(File.Exists(temp.PathOf("photo.png")));
        Assert.False(File.Exists(jpegPath));
        Assert.True(File.Exists(webpPath));
        Assert.True(File.Exists(pngPath));

        CliResult webp = await CliTestHost.RunAsync(["webp", "-p", temp.Root]);
        Assert.Equal(0, webp.ExitCode);
        Assert.True(File.Exists(temp.PathOf("picture.png")));
        Assert.False(File.Exists(webpPath));

        CliResult ppi = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);
        Assert.Equal(0, ppi.ExitCode);
        Assert.True(File.Exists(pngPath));
        Assert.Empty(Directory.EnumerateDirectories(temp.Root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(temp.Root, "*.tmp_*", SearchOption.AllDirectories));

        ImageTestInspector.PngInfo png = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(temp.PathOf("photo.png")));
        Assert.Single(png.Phys);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), png.Phys[0].X);
    }

    [Fact]
    public async Task JpegTrailingDataFailsWithoutChangingOrDeletingSource()
    {
        using var temp = new TempDirectory();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(32, 32);
        byte[] trailing = [.. jpeg, .. "TRAILER"u8.ToArray()];
        string path = temp.PathOf("trailing.jpg");
        await File.WriteAllBytesAsync(path, trailing);

        CliResult result = await CliTestHost.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("trailing", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(trailing, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(temp.PathOf("trailing.png")));
        AssertNoTransactionResidue(temp.Root);
    }

    [Fact]
    public async Task TruncatedJpegAndOutOfBoundsSegmentFail()
    {
        using var temp = new TempDirectory();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(32, 32);
        byte[] truncated = jpeg[..^2];
        byte[] badLength = (byte[])jpeg.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(badLength.AsSpan(4, 2), 0xFFFF);
        string truncatedPath = temp.PathOf("truncated.jpg");
        string badPath = temp.PathOf("bad-length.jpg");
        await File.WriteAllBytesAsync(truncatedPath, truncated);
        await File.WriteAllBytesAsync(badPath, badLength);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.Equal(truncated, await File.ReadAllBytesAsync(truncatedPath));
        Assert.Equal(badLength, await File.ReadAllBytesAsync(badPath));
        AssertNoTransactionResidue(temp.Root);
    }

    [Fact]
    public async Task PngStructuralFailuresAndApngAreRejected()
    {
        using var temp = new TempDirectory();
        byte[] basePng = await ImageFixtureFactory.CreatePngAsync(32, 32);
        byte[] png = ImageFixtureFactory.PngWithMetadata(
            basePng,
            ImageFixtureFactory.BuildTiff(new ExifSpec(XResolutionNumerator: 72, YResolutionNumerator: 72, ResolutionUnit: 2)),
            (ImageFixtureFactory.PpmForPpi(72), ImageFixtureFactory.PpmForPpi(72), 1));
        var cases = new Dictionary<string, byte[]>
        {
            ["missing-iend.png"] = png[..^12],
            ["truncated.png"] = png[..^7],
            ["bad-crc.png"] = ImageFixtureFactory.MutatePngChunk(png, "IHDR", data => data, fixCrc: false),
            ["bad-exif-crc.png"] = ImageFixtureFactory.MutatePngChunk(png, "eXIf", data => data, fixCrc: false),
            ["bad-iend-crc.png"] = ImageFixtureFactory.MutatePngChunk(png, "IEND", data => data, fixCrc: false),
            ["apng.png"] = ImageFixtureFactory.InsertPngChunkAfterIhdr(png, "acTL", new byte[] { 0, 0, 0, 2, 0, 0, 0, 0 }),
        };
        cases["missing-idat.png"] = ImageFixtureFactory.RebuildPng(
            ImageTestInspector.InspectPng(png).Chunks.Where(chunk => chunk.Type != "IDAT").Select(chunk => (chunk.Type, chunk.Data)));
        byte[] idatData = ImageTestInspector.InspectPng(png).Chunks.First(chunk => chunk.Type == "IDAT").Data;
        cases["bad-idat.png"] = ImageFixtureFactory.MutatePngChunk(png, "IDAT", data =>
        {
            data[2] ^= 0xFF;
            data[3] ^= 0xFF;
            return data;
        }, fixCrc: true);
        Assert.NotEmpty(idatData);

        foreach (var entry in cases)
            await File.WriteAllBytesAsync(temp.PathOf(entry.Key), entry.Value);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.True(result.ExitCode == 0, $"Unexpected exit {result.ExitCode}\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        foreach (var entry in cases)
            Assert.Equal(entry.Value, await File.ReadAllBytesAsync(temp.PathOf(entry.Key)));
        AssertNoTransactionResidue(temp.Root);
        foreach (string file in Directory.EnumerateFiles(temp.Root, "*", SearchOption.AllDirectories))
            Assert.Contains(Path.GetFileName(file), cases.Keys);
    }

    [Fact]
    public async Task JpegCorruptScanDataWithIntactContainerFailsDecode()
    {
        using var temp = new TempDirectory();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(64, 64);
        ImageTestInspector.JpegInfo info = ImageTestInspector.InspectJpeg(jpeg);
        byte[] corrupt = (byte[])jpeg.Clone();
        // Keep SOI/SOF/SOS/EOI and all segment/RIFF lengths structurally valid, but corrupt
        // the SOS component count. A full decoder must reject these scan parameters.
        corrupt[info.SosOffset + 4] = 0;
        string path = temp.PathOf("corrupt.jpg");
        await File.WriteAllBytesAsync(path, corrupt);

        CliResult result = await CliTestHost.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(corrupt, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(temp.PathOf("corrupt.png")));
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("decode failed", result.StdErr, StringComparison.OrdinalIgnoreCase);
        AssertNoTransactionResidue(temp.Root);
    }


    [Fact]
    public async Task JpegCorruptEntropyContainingUnescapedMarkersFailsWithoutChangingSource()
    {
        using var temp = new TempDirectory();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(32, 32);
        ImageTestInspector.JpegInfo info = ImageTestInspector.InspectJpeg(jpeg);
        int sosLength = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(info.SosOffset + 2, 2));
        int entropyStart = info.SosOffset + 2 + sosLength;
        byte[] corrupt = (byte[])jpeg.Clone();
        for (int i = entropyStart; i + 1 < info.EoiOffset; i += 2)
        {
            corrupt[i] = 0xFF;
            corrupt[i + 1] = 0xC0;
        }
        string path = temp.PathOf("entropy.jpg");
        await File.WriteAllBytesAsync(path, corrupt);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(corrupt, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(temp.PathOf("entropy.png")));
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        AssertNoTransactionResidue(temp.Root);
    }

    [Fact]
    public async Task WebpAnimatedMismatchedFakeAndTrailingInputsFail()
    {
        using var temp = new TempDirectory();
        byte[] staticWebp = await ImageFixtureFactory.CreateWebpAsync(32, 32);
        var cases = new Dictionary<string, byte[]>
        {
            ["anim.webp"] = ImageFixtureFactory.CreateAnimatedWebpContainer(staticWebp),
            ["riff.webp"] = ImageFixtureFactory.MutateWebpRiffSize(staticWebp, 1),
            ["trailing.webp"] = [.. staticWebp, 1],
            ["fake.webp"] = await ImageFixtureFactory.CreateJpegAsync(16, 16),
        };
        foreach (var entry in cases)
            await File.WriteAllBytesAsync(temp.PathOf(entry.Key), entry.Value);

        CliResult result = await CliTestHost.RunAsync(["webp", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[WARNING]", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("[SUCCESS]", result.StdOut, StringComparison.Ordinal);
        foreach (var entry in cases)
        {
            Assert.Equal(entry.Value, await File.ReadAllBytesAsync(temp.PathOf(entry.Key)));
            Assert.False(File.Exists(temp.PathOf(Path.GetFileNameWithoutExtension(entry.Key) + ".png")));
        }
        AssertNoTransactionResidue(temp.Root);
    }

    [Fact]
    public async Task SetPpiPreservesJpegScanCompressionCommentsApp2AndExifTags()
    {
        using var temp = new TempDirectory();
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 6,
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2,
            Artist: "Metadata Author",
            ImageDescription: "Keep me"));
        byte[] app2Payload = "Custom-APP2-payload"u8.ToArray();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(64, 32);
        jpeg = ImageFixtureFactory.WithJpegExif(jpeg, tiff);
        jpeg = ImageFixtureFactory.AddJpegComment(jpeg, "A JPEG comment");
        jpeg = ImageFixtureFactory.AddJpegApp2(jpeg, app2Payload);
        string path = temp.PathOf("photo.jpeg");
        await File.WriteAllBytesAsync(path, jpeg);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(temp.PathOf("photo.jpg")));
        byte[] output = await File.ReadAllBytesAsync(path);
        ImageTestInspector.JpegInfo before = ImageTestInspector.InspectJpeg(jpeg);
        ImageTestInspector.JpegInfo after = ImageTestInspector.InspectJpeg(output);
        Assert.Equal(jpeg.AsSpan(before.SosOffset).ToArray(), output.AsSpan(after.SosOffset).ToArray());
        Assert.Single(after.ExifTiffs);
        ImageTestInspector.TiffInfo info = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((ushort)6, info.GetShort(ImageTestInspector.TagOrientation)!.Value);
        Assert.Equal((300u, 1u), info.GetRational(ImageTestInspector.TagXResolution));
        Assert.Equal((300u, 1u), info.GetRational(ImageTestInspector.TagYResolution));
        Assert.Equal((ushort)2, info.GetShort(ImageTestInspector.TagResolutionUnit)!.Value);
        Assert.Equal("Metadata Author", info.GetAscii(ImageTestInspector.TagArtist));
        Assert.Equal("Keep me", info.GetAscii(ImageTestInspector.TagImageDescription));
        Assert.Contains(after.Segments, segment => segment.Marker == 0xFE && System.Text.Encoding.UTF8.GetString(segment.Payload) == "A JPEG comment");
        Assert.Contains(after.Segments, segment => segment.Marker == 0xE2 && segment.Payload.AsSpan().SequenceEqual(app2Payload));
        AssertNoTransactionResidue(temp.Root);
    }

    [Fact]
    public async Task SetPpiPreservesPngIdatTextAndNonResolutionExif()
    {
        using var temp = new TempDirectory();
        byte[] png = await ImageFixtureFactory.CreatePngAsync(20, 10);
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 3,
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2,
            Artist: "PNG Author"));
        png = ImageFixtureFactory.PngWithMetadata(png, tiff, (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 1));
        byte[] textChunk = [];
        using (var ms = new MemoryStream())
        {
            ms.Write("Comment\0Keep this text"u8);
            textChunk = ms.ToArray();
        }
        png = ImageFixtureFactory.InsertPngChunkAfterIhdr(png, "tEXt", textChunk);
        string path = temp.PathOf("image.png");
        await File.WriteAllBytesAsync(path, png);
        ImageTestInspector.PngInfo before = ImageTestInspector.InspectPng(png);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(0, result.ExitCode);
        byte[] output = await File.ReadAllBytesAsync(path);
        ImageTestInspector.PngInfo after = ImageTestInspector.InspectPng(output);
        Assert.Equal(before.Idat, after.Idat);
        Assert.Single(after.Phys);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), after.Phys[0].X);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), after.Phys[0].Y);
        Assert.Equal(1, after.Phys[0].Unit);
        Assert.Single(after.ExifTiffs);
        ImageTestInspector.TiffInfo info = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((ushort)3, info.GetShort(ImageTestInspector.TagOrientation)!.Value);
        Assert.Equal("PNG Author", info.GetAscii(ImageTestInspector.TagArtist));
        Assert.False(info.Has(ImageTestInspector.TagXResolution));
        Assert.False(info.Has(ImageTestInspector.TagYResolution));
        Assert.False(info.Has(ImageTestInspector.TagResolutionUnit));
        Assert.Contains(after.Texts, text => text.Key == "Comment" && text.Value == "Keep this text");
        AssertNoTransactionResidue(temp.Root);
    }

    [Fact]
    public async Task SetPpiCorrectsMismatchedExtensionsAndRejectsOtherContent()
    {
        using var temp = new TempDirectory();
        using var mismatch = new TempDirectory();
        using var rejected = new TempDirectory();
        string jpgWithPng = temp.PathOf("a.jpg");
        await File.WriteAllBytesAsync(jpgWithPng, await ImageFixtureFactory.CreatePngAsync(16, 8));
        string pngWithJpeg = temp.PathOf("b.png");
        await File.WriteAllBytesAsync(pngWithJpeg, await ImageFixtureFactory.CreateJpegAsync(8, 16));

        CliResult corrected = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "144"]);
        Assert.Equal(0, corrected.ExitCode);
        Assert.True(File.Exists(temp.PathOf("a.png")));
        Assert.True(File.Exists(temp.PathOf("b.jpg")));
        Assert.False(File.Exists(jpgWithPng));
        Assert.False(File.Exists(pngWithJpeg));

        string webpBytesPath = mismatch.PathOf("fake.jpg");
        await File.WriteAllBytesAsync(webpBytesPath, await ImageFixtureFactory.CreateWebpAsync(8, 8));
        CliResult wrong = await CliTestHost.RunAsync(["setppi", "-p", mismatch.Root, "--val", "144"]);
        Assert.Equal(0, wrong.ExitCode);
        Assert.Contains("[WARNING]", wrong.StdErr, StringComparison.Ordinal);
        Assert.True(File.Exists(webpBytesPath));
        Assert.False(File.Exists(mismatch.PathOf("fake.png")));

        await File.WriteAllBytesAsync(rejected.PathOf("only.webp"), await ImageFixtureFactory.CreateWebpAsync(8, 8));
        CliResult noCandidate = await CliTestHost.RunAsync(["setppi", "-p", rejected.Root, "--val", "144"]);
        Assert.Equal(0, noCandidate.ExitCode);
        Assert.Contains("[WARNING]", noCandidate.StdErr, StringComparison.Ordinal);
        Assert.True(File.Exists(rejected.PathOf("only.webp")));
    }

    [Fact]
    public async Task ConversionToPngUsesOnlyPhysAndKeepsNonResolutionMetadata()
    {
        using var temp = new TempDirectory();
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 1,
            XResolutionNumerator: 300,
            YResolutionNumerator: 300,
            ResolutionUnit: 2,
            Artist: "Conversion Author"));
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(32, 24);
        jpeg = ImageFixtureFactory.WithJpegExif(jpeg, tiff);
        jpeg = ImageFixtureFactory.AddJpegComment(jpeg, "Preserve this comment");
        await File.WriteAllBytesAsync(temp.PathOf("source.jpg"), jpeg);

        CliResult result = await CliTestHost.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        byte[] output = await File.ReadAllBytesAsync(temp.PathOf("source.png"));
        ImageTestInspector.PngInfo png = ImageTestInspector.InspectPng(output);
        Assert.Single(png.Phys);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), png.Phys[0].X);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), png.Phys[0].Y);
        Assert.Equal(1, png.Phys[0].Unit);
        if (png.ExifTiffs.Count > 0)
        {
            ImageTestInspector.TiffInfo exif = ImageTestInspector.ParseTiff(png.ExifTiffs[0]);
            Assert.False(exif.Has(ImageTestInspector.TagXResolution));
            Assert.False(exif.Has(ImageTestInspector.TagYResolution));
            Assert.False(exif.Has(ImageTestInspector.TagResolutionUnit));
            Assert.False(exif.Has(ImageTestInspector.TagOrientation));
            Assert.Equal("Conversion Author", exif.GetAscii(ImageTestInspector.TagArtist));
        }
        Assert.Contains(png.Texts, text => text.Value.Contains("Preserve this comment", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PngParserHandlesShortReadStreamsAndRejectsTruncatedStream()
    {
        using var temp = new TempDirectory();
        byte[] png = ImageFixtureFactory.PngWithMetadata(await ImageFixtureFactory.CreatePngAsync(24, 16));
        string path = temp.PathOf("short.png");
        await File.WriteAllBytesAsync(path, png);
        var processor = new ImageProcessor();
        ImageHeader header = await processor.ReadHeaderAsync(path, CancellationToken.None);
        Assert.Equal(ImageFormatKind.Png, header.Format);

        using (var stream = new ShortReadStream(png, 2))
        {
            ValidatedImage validated = await processor.ValidateInputAsync(stream, header, CommandKind.SetPpi, CancellationToken.None);
            Assert.Equal(24, validated.Header.Width);
            Assert.Equal(16, validated.Header.Height);
        }

        using (var truncated = new ShortReadStream(png[..^8], 3))
            await Assert.ThrowsAnyAsync<Exception>(() => processor.ValidateInputAsync(truncated, header, CommandKind.SetPpi, CancellationToken.None));
    }

    private static void AssertNoTransactionResidue(string root)
    {
        Assert.Empty(Directory.EnumerateDirectories(root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(root, "*.tmp_*", SearchOption.AllDirectories));
    }
}
