using RanaImageTool.Imaging;
using RanaImageTool.Models;
using RanaImageTool.Tests.TestHelpers;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace RanaImageTool.Tests.Imaging;

[Trait("Category", "Ppi")]
public sealed class PpiTests
{
    [Fact]
    public async Task JpegSetPpiWritesSingleExifSourceNeutralizesJfifAndPreservesScanAndOrientation()
    {
        using var temp = new TempDirectory();
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 6,
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2));
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(64, 32);
        jpeg = ImageFixtureFactory.SetJfif(jpeg, 1, 100, 100);
        jpeg = ImageFixtureFactory.WithJpegExif(jpeg, tiff);
        string path = temp.PathOf("photo.jpg");
        await File.WriteAllBytesAsync(path, jpeg);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);

        Assert.Equal(0, result.ExitCode);
        byte[] output = await File.ReadAllBytesAsync(path);
        ImageTestInspector.JpegInfo before = ImageTestInspector.InspectJpeg(jpeg);
        ImageTestInspector.JpegInfo after = ImageTestInspector.InspectJpeg(output);
        Assert.NotNull(after.Jfif);
        Assert.Equal((byte)0, after.Jfif!.Units);
        Assert.Equal((ushort)1, after.Jfif.XDensity);
        Assert.Equal((ushort)1, after.Jfif.YDensity);
        Assert.Single(after.ExifTiffs);
        ImageTestInspector.TiffInfo exif = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((300u, 1u), exif.GetRational(ImageTestInspector.TagXResolution));
        Assert.Equal((300u, 1u), exif.GetRational(ImageTestInspector.TagYResolution));
        Assert.Equal((ushort)2, exif.GetShort(ImageTestInspector.TagResolutionUnit)!.Value);
        Assert.Equal((ushort)6, exif.GetShort(ImageTestInspector.TagOrientation)!.Value);
        Assert.Equal(jpeg.AsSpan(before.SosOffset).ToArray(), output.AsSpan(after.SosOffset).ToArray());
        AssertEmptyTransactionDirectories(temp.Root);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public async Task JpegWithoutExifGetsCreatedExifAndKeepsExtension()
    {
        using var temp = new TempDirectory();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(24, 16);
        jpeg = ImageFixtureFactory.SetJfif(jpeg, 1, 100, 100);
        string path = temp.PathOf("created.jpeg");
        await File.WriteAllBytesAsync(path, jpeg);
        ImageTestInspector.JpegInfo before = ImageTestInspector.InspectJpeg(jpeg);
        Assert.Empty(before.ExifTiffs);

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "144"]);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(temp.PathOf("created.jpg")));
        byte[] output = await File.ReadAllBytesAsync(path);
        ImageTestInspector.JpegInfo after = ImageTestInspector.InspectJpeg(output);
        Assert.Single(after.ExifTiffs);
        ImageTestInspector.TiffInfo exif = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((144u, 1u), exif.GetRational(ImageTestInspector.TagXResolution));
        Assert.Equal((144u, 1u), exif.GetRational(ImageTestInspector.TagYResolution));
        Assert.Equal((ushort)2, exif.GetShort(ImageTestInspector.TagResolutionUnit)!.Value);
        Assert.Equal((byte)0, after.Jfif!.Units);
        Assert.Equal((ushort)1, after.Jfif.XDensity);
        Assert.Equal((ushort)1, after.Jfif.YDensity);
        Assert.Equal(jpeg.AsSpan(before.SosOffset).ToArray(), output.AsSpan(after.SosOffset).ToArray());
    }

    [Fact]
    public async Task PngSetPpiWritesOnePhysRemovesOnlyResolutionExifTagsAndRemovesEmptyExif()
    {
        using var temp = new TempDirectory();
        using var onlyResolution = new TempDirectory();
        byte[] basePng = await ImageFixtureFactory.CreatePngAsync(20, 10);
        byte[] exifWithArtist = ImageFixtureFactory.BuildTiff(new ExifSpec(
            Orientation: 3,
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2,
            Artist: "Author"));
        byte[] png = ImageFixtureFactory.PngWithMetadata(basePng, exifWithArtist, (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 1));
        string path = temp.PathOf("image.png");
        await File.WriteAllBytesAsync(path, png);
        byte[] beforeIdat = ImageTestInspector.InspectPng(png).Idat;

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "300"]);
        Assert.Equal(0, result.ExitCode);
        byte[] output = await File.ReadAllBytesAsync(path);
        ImageTestInspector.PngInfo after = ImageTestInspector.InspectPng(output);
        Assert.Equal(beforeIdat, after.Idat);
        Assert.Single(after.Phys);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), after.Phys[0].X);
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), after.Phys[0].Y);
        Assert.Equal((byte)1, after.Phys[0].Unit);
        ImageTestInspector.TiffInfo info = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((ushort)3, info.GetShort(ImageTestInspector.TagOrientation)!.Value);
        Assert.Equal("Author", info.GetAscii(ImageTestInspector.TagArtist));
        Assert.False(info.Has(ImageTestInspector.TagXResolution));
        Assert.False(info.Has(ImageTestInspector.TagYResolution));
        Assert.False(info.Has(ImageTestInspector.TagResolutionUnit));

        byte[] onlyResExif = ImageFixtureFactory.BuildTiff(new ExifSpec(
            XResolutionNumerator: 72,
            YResolutionNumerator: 72,
            ResolutionUnit: 2));
        byte[] onlyResPng = ImageFixtureFactory.PngWithMetadata(basePng, onlyResExif, (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 1));
        await File.WriteAllBytesAsync(onlyResolution.PathOf("only.png"), onlyResPng);
        CliResult second = await CliTestHost.RunAsync(["setppi", "-p", onlyResolution.Root, "--val", "300"]);
        Assert.Equal(0, second.ExitCode);
        ImageTestInspector.PngInfo onlyAfter = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(onlyResolution.PathOf("only.png")));
        Assert.Empty(onlyAfter.ExifTiffs);
        Assert.DoesNotContain("eXIf", onlyAfter.ChunkTypes);
        Assert.Single(onlyAfter.Phys);
    }

    [Fact]
    public async Task ConversionReadsExifBeforeJfifAndFallsBackToJfifOr72()
    {
        using var root = new TempDirectory();
        string high = root.CreateDirectory("high");
        string fallback = root.CreateDirectory("fallback");
        string defaulted = root.CreateDirectory("default");
        byte[] exif300 = ImageFixtureFactory.BuildTiff(new ExifSpec(XResolutionNumerator: 300, YResolutionNumerator: 300, ResolutionUnit: 2));
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(24, 16);
        byte[] withExif = ImageFixtureFactory.WithJpegExif(ImageFixtureFactory.SetJfif(jpeg, 1, 100, 100), exif300);
        await File.WriteAllBytesAsync(Path.Combine(high, "a.jpg"), withExif);

        byte[] invalidExif = ImageFixtureFactory.BuildTiff(new ExifSpec(XResolutionNumerator: 300, YResolutionNumerator: 200, ResolutionUnit: 2));
        byte[] fallbackJpeg = ImageFixtureFactory.WithJpegExif(ImageFixtureFactory.SetJfif(jpeg, 1, 150, 150), invalidExif);
        await File.WriteAllBytesAsync(Path.Combine(fallback, "b.jpg"), fallbackJpeg);
        await File.WriteAllBytesAsync(Path.Combine(defaulted, "c.jpg"), ImageFixtureFactory.SetJfif(jpeg, 0, 100, 100));

        CliResult highResult = await CliTestHost.RunAsync(["convert", "-p", high]);
        Assert.Equal(0, highResult.ExitCode);
        ImageTestInspector.PngInfo highPng = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(high, "a.png")));
        Assert.Equal(ImageFixtureFactory.PpmForPpi(300), highPng.Phys[0].X);
        if (highPng.ExifTiffs.Count > 0)
        {
            ImageTestInspector.TiffInfo info = ImageTestInspector.ParseTiff(highPng.ExifTiffs[0]);
            Assert.False(info.Has(ImageTestInspector.TagXResolution));
            Assert.False(info.Has(ImageTestInspector.TagYResolution));
            Assert.False(info.Has(ImageTestInspector.TagResolutionUnit));
        }

        CliResult fallbackResult = await CliTestHost.RunAsync(["convert", "-p", fallback]);
        Assert.Equal(0, fallbackResult.ExitCode);
        ImageTestInspector.PngInfo fallbackPng = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(fallback, "b.png")));
        Assert.Equal(ImageFixtureFactory.PpmForPpi(150), fallbackPng.Phys[0].X);

        CliResult defaultResult = await CliTestHost.RunAsync(["convert", "-p", defaulted]);
        Assert.Equal(0, defaultResult.ExitCode);
        ImageTestInspector.PngInfo defaultPng = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(defaulted, "c.png")));
        Assert.Equal(ImageFixtureFactory.PpmForPpi(72), defaultPng.Phys[0].X);
        Assert.Equal(2835u, defaultPng.Phys[0].X);
    }

    [Fact]
    public async Task PngEffectiveDpiPrefersPhysThenExifThen72()
    {
        using var temp = new TempDirectory();
        var processor = new ImageProcessor();
        byte[] basePng = await ImageFixtureFactory.CreatePngAsync(20, 10);
        byte[] exif300 = ImageFixtureFactory.BuildTiff(new ExifSpec(XResolutionNumerator: 300, YResolutionNumerator: 300, ResolutionUnit: 2));

        string bothPath = temp.PathOf("both.png");
        await File.WriteAllBytesAsync(bothPath, ImageFixtureFactory.PngWithMetadata(basePng, exif300, (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 1)));
        ValidatedImage both = await processor.ValidateInputAsync(await OpenReadAsync(bothPath), await processor.ReadHeaderAsync(bothPath, CancellationToken.None), CommandKind.SetPpi, CancellationToken.None);
        Assert.InRange(both.EffectivePpi, 99.9, 100.1);

        string exifOnlyPath = temp.PathOf("exif-only.png");
        await File.WriteAllBytesAsync(exifOnlyPath, ImageFixtureFactory.PngWithMetadata(basePng, exif300, (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 2)));
        ValidatedImage exifOnly = await processor.ValidateInputAsync(await OpenReadAsync(exifOnlyPath), await processor.ReadHeaderAsync(exifOnlyPath, CancellationToken.None), CommandKind.SetPpi, CancellationToken.None);
        Assert.Equal(300, exifOnly.EffectivePpi);

        string nonePath = temp.PathOf("none.png");
        await File.WriteAllBytesAsync(nonePath, ImageFixtureFactory.PngWithMetadata(basePng));
        ValidatedImage none = await processor.ValidateInputAsync(await OpenReadAsync(nonePath), await processor.ReadHeaderAsync(nonePath, CancellationToken.None), CommandKind.SetPpi, CancellationToken.None);
        Assert.Equal(72, none.EffectivePpi);
    }

    [Fact]
    public async Task WebpConversionReadsExifDpiAndDefaultsTo72()
    {
        using var root = new TempDirectory();
        string withDpi = root.CreateDirectory("with-dpi");
        string noDpi = root.CreateDirectory("no-dpi");
        byte[] webp = await ImageFixtureFactory.CreateWebpAsync(32, 24);
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(XResolutionNumerator: 150, YResolutionNumerator: 150, ResolutionUnit: 2));
        await File.WriteAllBytesAsync(Path.Combine(withDpi, "dpi.webp"), ImageFixtureFactory.AddWebpExif(webp, tiff, 32, 24));
        await File.WriteAllBytesAsync(Path.Combine(noDpi, "plain.webp"), webp);

        CliResult dpiResult = await CliTestHost.RunAsync(["webp", "-p", withDpi]);
        Assert.Equal(0, dpiResult.ExitCode);
        ImageTestInspector.PngInfo dpiPng = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(withDpi, "dpi.png")));
        Assert.Equal(ImageFixtureFactory.PpmForPpi(150), dpiPng.Phys[0].X);
        Assert.Equal(5906u, dpiPng.Phys[0].X);

        CliResult plainResult = await CliTestHost.RunAsync(["webp", "-p", noDpi]);
        Assert.Equal(0, plainResult.ExitCode);
        ImageTestInspector.PngInfo plainPng = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(noDpi, "plain.png")));
        Assert.Equal(2835u, plainPng.Phys[0].X);
    }

    [Fact]
    public async Task JpegOrientationOneThroughEightAppliesPixelsDimensionsAndRemovesTag()
    {
        using var temp = new TempDirectory();
        const int width = 16;
        const int height = 8;
        for (int orientation = 1; orientation <= 8; orientation++)
        {
            byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(width, height, (x, _) =>
                x < width / 2 ? new Rgba32(240, 20, 20) : new Rgba32(20, 20, 240));
            byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(Orientation: (ushort)orientation));
            await File.WriteAllBytesAsync(temp.PathOf($"o{orientation}.jpg"), ImageFixtureFactory.WithJpegExif(jpeg, tiff));
        }

        CliResult result = await CliTestHost.RunAsync(["convert", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        for (int orientation = 1; orientation <= 8; orientation++)
        {
            string outputPath = temp.PathOf($"o{orientation}.png");
            byte[] output = await File.ReadAllBytesAsync(outputPath);
            ImageTestInspector.PngInfo png = ImageTestInspector.InspectPng(output);
            if (png.ExifTiffs.Count > 0)
                Assert.False(ImageTestInspector.ParseTiff(png.ExifTiffs[0]).Has(ImageTestInspector.TagOrientation));

            using var decoded = await Image.LoadAsync<Rgba32>(outputPath);
            bool rotated = orientation >= 5;
            Assert.Equal(rotated ? height : width, decoded.Width);
            Assert.Equal(rotated ? width : height, decoded.Height);
            Assert.True(IsReddish(decoded[Map(width, height, orientation, 3, 3).X, Map(width, height, orientation, 3, 3).Y]), $"Orientation {orientation} red sample was not preserved.");
            Assert.True(IsBluish(decoded[Map(width, height, orientation, 12, 4).X, Map(width, height, orientation, 12, 4).Y]), $"Orientation {orientation} blue sample was not preserved.");
        }
    }

    [Fact]
    public async Task WebpOrientationSixIsAppliedAndRemoved()
    {
        using var temp = new TempDirectory();
        const int width = 16;
        const int height = 8;
        byte[] webp = await ImageFixtureFactory.CreateWebpAsync(width, height, (x, _) =>
            x < width / 2 ? new Rgba32(240, 20, 20) : new Rgba32(20, 20, 240));
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(Orientation: 6));
        await File.WriteAllBytesAsync(temp.PathOf("rotated.webp"), ImageFixtureFactory.AddWebpExif(webp, tiff, width, height));

        CliResult result = await CliTestHost.RunAsync(["webp", "-p", temp.Root]);

        Assert.Equal(0, result.ExitCode);
        string outputPath = temp.PathOf("rotated.png");
        ImageTestInspector.PngInfo png = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(outputPath));
        Assert.Single(png.Phys);
        Assert.Equal(2835u, png.Phys[0].X);
        if (png.ExifTiffs.Count > 0)
            Assert.False(ImageTestInspector.ParseTiff(png.ExifTiffs[0]).Has(ImageTestInspector.TagOrientation));
        using var decoded = await Image.LoadAsync<Rgba32>(outputPath);
        Assert.Equal(8, decoded.Width);
        Assert.Equal(16, decoded.Height);
        Assert.True(IsReddish(decoded[4, 3]));
        Assert.True(IsBluish(decoded[3, 12]));
    }

    [Fact]
    public async Task SetPpiLinearUsesDisplayWidthWithoutRotatingPixelsAndKeepsOrientation()
    {
        using var temp = new TempDirectory();
        byte[] jpeg = await ImageFixtureFactory.CreateJpegAsync(64, 32);
        byte[] tiff = ImageFixtureFactory.BuildTiff(new ExifSpec(Orientation: 6));
        jpeg = ImageFixtureFactory.WithJpegExif(jpeg, tiff);
        string jpegPath = temp.PathOf("rotated.jpg");
        await File.WriteAllBytesAsync(jpegPath, jpeg);
        ImageTestInspector.JpegInfo before = ImageTestInspector.InspectJpeg(jpeg);

        CliResult jpegResult = await CliTestHost.RunAsync(["setppi", "-p", temp.Root]);
        Assert.Equal(0, jpegResult.ExitCode);
        byte[] jpegOutput = await File.ReadAllBytesAsync(jpegPath);
        ImageTestInspector.JpegInfo after = ImageTestInspector.InspectJpeg(jpegOutput);
        ImageTestInspector.TiffInfo info = ImageTestInspector.ParseTiff(after.ExifTiffs[0]);
        Assert.Equal((3u, 1u), info.GetRational(ImageTestInspector.TagXResolution));
        Assert.Equal((3u, 1u), info.GetRational(ImageTestInspector.TagYResolution));
        Assert.Equal((ushort)6, info.GetShort(ImageTestInspector.TagOrientation)!.Value);
        Assert.Equal(jpeg.AsSpan(before.SosOffset).ToArray(), jpegOutput.AsSpan(after.SosOffset).ToArray());
        using (var loaded = await Image.LoadAsync<Rgba32>(jpegPath))
        {
            Assert.Equal(64, loaded.Width);
            Assert.Equal(32, loaded.Height);
        }

        using var pngTemp = new TempDirectory();
        byte[] png = ImageFixtureFactory.PngWithMetadata(
            await ImageFixtureFactory.CreatePngAsync(5, 4),
            ImageFixtureFactory.BuildTiff(new ExifSpec(Orientation: 6)),
            (ImageFixtureFactory.PpmForPpi(100), ImageFixtureFactory.PpmForPpi(100), 1));
        string pngPath = pngTemp.PathOf("small.png");
        await File.WriteAllBytesAsync(pngPath, png);
        byte[] pngIdat = ImageTestInspector.InspectPng(png).Idat;
        CliResult pngResult = await CliTestHost.RunAsync(["setppi", "-p", pngTemp.Root]);
        Assert.Equal(0, pngResult.ExitCode);
        ImageTestInspector.PngInfo pngAfter = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(pngPath));
        Assert.Equal(pngIdat, pngAfter.Idat);
        ImageTestInspector.TiffInfo pngInfo = ImageTestInspector.ParseTiff(pngAfter.ExifTiffs[0]);
        Assert.Equal((ushort)6, pngInfo.GetShort(ImageTestInspector.TagOrientation)!.Value);
        Assert.Single(pngAfter.Phys);
        Assert.Equal(39u, pngAfter.Phys[0].X);
        using var pngLoaded = await Image.LoadAsync<Rgba32>(pngPath);
        Assert.Equal(5, pngLoaded.Width);
        Assert.Equal(4, pngLoaded.Height);
    }

    [Fact]
    public async Task SetPpiFixedValueAcceptOneAnd65535AndRejectInvalidOrMutuallyExclusiveValues()
    {
        using var temp = new TempDirectory();
        byte[] png = ImageFixtureFactory.PngWithMetadata(await ImageFixtureFactory.CreatePngAsync(20, 10));
        string path = temp.PathOf("image.png");
        await File.WriteAllBytesAsync(path, png);

        CliResult one = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "1"]);
        Assert.Equal(0, one.ExitCode);
        ImageTestInspector.PngInfo oneInfo = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(path));
        Assert.Equal(39u, oneInfo.Phys[0].X);

        CliResult max = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val=65535"]);
        Assert.Equal(0, max.ExitCode);
        ImageTestInspector.PngInfo maxInfo = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(path));
        Assert.Equal(ImageFixtureFactory.PpmForPpi(65535), maxInfo.Phys[0].X);

        CliResult noValue = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val"]);
        Assert.Equal(0, noValue.ExitCode);
        ImageTestInspector.PngInfo defaultValue = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(path));
        Assert.Equal(ImageFixtureFactory.PpmForPpi(144), defaultValue.Phys[0].X);

        foreach (string[] invalid in new[]
        {
            new[] { "setppi", "-p", temp.Root, "--val", "0" },
            new[] { "setppi", "-p", temp.Root, "--val", "-1" },
            new[] { "setppi", "-p", temp.Root, "--val", "65536" },
            new[] { "setppi", "-p", temp.Root, "--val", "abc" },
            new[] { "setppi", "-p", temp.Root, "--val", "1.5" },
            new[] { "setppi", "-p", temp.Root, "--val=0" },
            new[] { "setppi", "-p", temp.Root, "--linear", "--val", "300" },
            new[] { "setppi", "-p", temp.Root, "--val", "--linear" },
        })
        {
            byte[] before = await File.ReadAllBytesAsync(path);
            CliResult result = await CliTestHost.RunAsync(invalid);
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
            Assert.Contains("[ERROR]", result.StdErr, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", result.StdErr, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateDirectories(temp.Root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task SetPpiPreservesMatchedExtensionCaseForms()
    {
        using var temp = new TempDirectory();
        await File.WriteAllBytesAsync(temp.PathOf("a.jpg"), await ImageFixtureFactory.CreateJpegAsync(16, 8));
        await File.WriteAllBytesAsync(temp.PathOf("b.jpeg"), await ImageFixtureFactory.CreateJpegAsync(16, 8));
        await File.WriteAllBytesAsync(temp.PathOf("c.JPG"), await ImageFixtureFactory.CreateJpegAsync(16, 8));
        await File.WriteAllBytesAsync(temp.PathOf("d.png"), await ImageFixtureFactory.CreatePngAsync(16, 8));

        CliResult result = await CliTestHost.RunAsync(["setppi", "-p", temp.Root, "--val", "144"]);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(temp.PathOf("a.jpg")));
        Assert.True(File.Exists(temp.PathOf("b.jpeg")));
        Assert.True(File.Exists(temp.PathOf("c.JPG")));
        Assert.True(File.Exists(temp.PathOf("d.png")));
        string[] names = Directory.EnumerateFiles(temp.Root).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray()!;
        Assert.DoesNotContain("a.jpeg", names);
        Assert.DoesNotContain("c.jpg", names);
        Assert.Contains("a.jpg", names);
        Assert.Contains("c.JPG", names);
        AssertEmptyTransactionDirectories(temp.Root);
    }


    [Fact]
    public async Task IccProfilesArePreservedBySetPpiAndConversion()
    {
        using var root = new TempDirectory();
        string jpegDir = root.CreateDirectory("jpeg");
        string pngDir = root.CreateDirectory("png");
        string convertDir = root.CreateDirectory("convert");
        byte[] icc = IccFixtureFactory.SrgbProfile();

        byte[] jpeg = IccFixtureFactory.AddToJpeg(await ImageFixtureFactory.CreateJpegAsync(24, 16), icc);
        string jpegPath = Path.Combine(jpegDir, "photo.jpg");
        await File.WriteAllBytesAsync(jpegPath, jpeg);
        CliResult jpegResult = await CliTestHost.RunAsync(["setppi", "-p", jpegDir, "--val", "300"]);
        Assert.Equal(0, jpegResult.ExitCode);
        byte[] jpegAfter = await File.ReadAllBytesAsync(jpegPath);
        Assert.True(IccFixtureFactory.JpegContainsIcc(jpegAfter, icc));

        byte[] png = IccFixtureFactory.AddToPng(await ImageFixtureFactory.CreatePngAsync(24, 16), icc);
        string pngPath = Path.Combine(pngDir, "image.png");
        await File.WriteAllBytesAsync(pngPath, png);
        byte[] pngIdat = ImageTestInspector.InspectPng(png).Idat;
        CliResult pngResult = await CliTestHost.RunAsync(["setppi", "-p", pngDir, "--val", "300"]);
        Assert.Equal(0, pngResult.ExitCode);
        ImageTestInspector.PngInfo pngAfter = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(pngPath));
        Assert.Equal(pngIdat, pngAfter.Idat);
        Assert.Equal(icc, IccFixtureFactory.ReadPngIcc(pngAfter));

        byte[] convertJpeg = IccFixtureFactory.AddToJpeg(await ImageFixtureFactory.CreateJpegAsync(24, 16), icc);
        await File.WriteAllBytesAsync(Path.Combine(convertDir, "source.jpg"), convertJpeg);
        CliResult convertResult = await CliTestHost.RunAsync(["convert", "-p", convertDir]);
        Assert.Equal(0, convertResult.ExitCode);
        ImageTestInspector.PngInfo converted = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(convertDir, "source.png")));
        Assert.Equal(icc, IccFixtureFactory.ReadPngIcc(converted));
        if (converted.ExifTiffs.Count > 0)
        {
            ImageTestInspector.TiffInfo exif = ImageTestInspector.ParseTiff(converted.ExifTiffs[0]);
            Assert.False(exif.Has(ImageTestInspector.TagXResolution));
            Assert.False(exif.Has(ImageTestInspector.TagYResolution));
            Assert.False(exif.Has(ImageTestInspector.TagResolutionUnit));
        }
        AssertEmptyTransactionDirectories(root.Root);
    }

    [Fact]
    public async Task InvalidOrientationIsTreatedAsOneAndRemovedOnWrite()
    {
        using var root = new TempDirectory();
        string convertDir = root.CreateDirectory("convert");
        string ppiDir = root.CreateDirectory("ppi");
        byte[] invalidOrientation = ImageFixtureFactory.BuildTiff(new ExifSpec(Orientation: 9));
        byte[] jpeg = ImageFixtureFactory.WithJpegExif(await ImageFixtureFactory.CreateJpegAsync(16, 8), invalidOrientation);
        await File.WriteAllBytesAsync(Path.Combine(convertDir, "source.jpg"), jpeg);
        CliResult convert = await CliTestHost.RunAsync(["convert", "-p", convertDir]);
        Assert.Equal(0, convert.ExitCode);
        ImageTestInspector.PngInfo converted = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(Path.Combine(convertDir, "source.png")));
        if (converted.ExifTiffs.Count > 0)
            Assert.False(ImageTestInspector.ParseTiff(converted.ExifTiffs[0]).Has(ImageTestInspector.TagOrientation));
        using (var image = await Image.LoadAsync<Rgba32>(Path.Combine(convertDir, "source.png")))
        {
            Assert.Equal(16, image.Width);
            Assert.Equal(8, image.Height);
        }

        byte[] png = ImageFixtureFactory.PngWithMetadata(
            await ImageFixtureFactory.CreatePngAsync(16, 8),
            invalidOrientation,
            (ImageFixtureFactory.PpmForPpi(72), ImageFixtureFactory.PpmForPpi(72), 1));
        string pngPath = Path.Combine(ppiDir, "image.png");
        await File.WriteAllBytesAsync(pngPath, png);
        CliResult setPpi = await CliTestHost.RunAsync(["setppi", "-p", ppiDir, "--val", "300"]);
        Assert.Equal(0, setPpi.ExitCode);
        ImageTestInspector.PngInfo pngAfter = ImageTestInspector.InspectPng(await File.ReadAllBytesAsync(pngPath));
        Assert.True(pngAfter.ExifTiffs.Count == 0 || !ImageTestInspector.ParseTiff(pngAfter.ExifTiffs[0]).Has(ImageTestInspector.TagOrientation));
    }

    private static (int X, int Y) Map(int width, int height, int orientation, int x, int y) => orientation switch
    {
        1 => (x, y),
        2 => (width - 1 - x, y),
        3 => (width - 1 - x, height - 1 - y),
        4 => (x, height - 1 - y),
        5 => (y, x),
        6 => (height - 1 - y, x),
        7 => (height - 1 - y, width - 1 - x),
        8 => (y, width - 1 - x),
        _ => (x, y),
    };

    private static bool IsReddish(Rgba32 pixel) => pixel.R > pixel.B + 40;
    private static bool IsBluish(Rgba32 pixel) => pixel.B > pixel.R + 40;

    private static async Task<FileStream> OpenReadAsync(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);

    private static void AssertEmptyTransactionDirectories(string root)
        => Assert.Empty(Directory.EnumerateDirectories(root, ".rana-image-tool-txn-*", SearchOption.AllDirectories));
}
