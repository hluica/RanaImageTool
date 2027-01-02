using RanaImageTool.Models;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Png.Chunks;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Processing;

namespace RanaImageTool.Imaging;

public sealed class ImageProcessor : IImageProcessor
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public async Task<ImageHeader> ReadHeaderAsync(string sourcePath, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            long length = stream.Length;
            byte[] head = new byte[12];
            int read = 0;
            while (read < head.Length)
            {
                int n = await stream.ReadAsync(head.AsMemory(read, head.Length - read), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                    break;
                read += n;
            }

            var format = read >= 2 && head[0] == 0xFF && head[1] == 0xD8
                ? ImageFormatKind.Jpeg
                : read >= 8 && head.AsSpan(0, 8).SequenceEqual(PngSignature)
                ? ImageFormatKind.Png
                : read >= 12 && head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && head.AsSpan(8, 4).SequenceEqual("WEBP"u8)
                ? ImageFormatKind.WebP
                : throw new ImageValidationException("Input content is not a supported JPEG, PNG, or WebP image.");

            stream.Position = 0;
            (int width, int height) = format switch
            {
                ImageFormatKind.Jpeg => await JpegCodec.ReadDimensionsAsync(stream, cancellationToken).ConfigureAwait(false),
                ImageFormatKind.Png => await PngCodec.ReadDimensionsAsync(stream, cancellationToken).ConfigureAwait(false),
                ImageFormatKind.WebP => await WebpCodec.ReadDimensionsAsync(stream, cancellationToken).ConfigureAwait(false),
                _ => throw new ImageValidationException("Unsupported image format."),
            };
            return new ImageHeader(sourcePath, format, width, height, length);
        }
        catch (ImageValidationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImageValidationException("Source file could not be read.");
        }
    }

    public async Task<ValidatedImage> ValidateInputAsync(
        Stream input,
        ImageHeader header,
        CommandKind command,
        CancellationToken cancellationToken)
    {
        if (!IsFormatAllowed(command, header.Format))
            throw new ImageValidationException("Image content format is not allowed for this command.");
        if (!input.CanSeek)
            throw new ImageValidationException("Input stream must be seekable.");
        input.Position = 0;
        if (input.Length != header.FileLength)
            throw new ImageValidationException("Source file changed after header inspection.");

        int orientation;
        double effectivePpi;
        int inspectedWidth;
        int inspectedHeight;
        switch (header.Format)
        {
            case ImageFormatKind.Jpeg:
                {
                    var inspection = JpegCodec.Inspect(input, cancellationToken);
                    inspectedWidth = inspection.Width;
                    inspectedHeight = inspection.Height;
                    orientation = inspection.Orientation;
                    effectivePpi = inspection.EffectivePpi;
                    break;
                }
            case ImageFormatKind.Png:
                {
                    var inspection = PngCodec.Inspect(input, cancellationToken);
                    inspectedWidth = inspection.Width;
                    inspectedHeight = inspection.Height;
                    orientation = inspection.Orientation;
                    effectivePpi = inspection.EffectivePpi;
                    break;
                }
            case ImageFormatKind.WebP:
                {
                    var inspection = WebpCodec.Inspect(input, cancellationToken);
                    inspectedWidth = inspection.Width;
                    inspectedHeight = inspection.Height;
                    orientation = inspection.Orientation;
                    effectivePpi = inspection.EffectivePpi;
                    break;
                }
            default:
                throw new ImageValidationException("Unsupported image format.");
        }

        if (inspectedWidth != header.Width || inspectedHeight != header.Height)
            throw new ImageValidationException("Image dimensions changed after header inspection.");

        await DecodeAndVerifyAsync(input, header.Format, header.Width, header.Height, cancellationToken).ConfigureAwait(false);
        input.Position = 0;
        int displayWidth = orientation is >= 5 and <= 8 ? header.Height : header.Width;
        int displayHeight = orientation is >= 5 and <= 8 ? header.Width : header.Height;
        return new ValidatedImage(header, orientation, effectivePpi, displayWidth, displayHeight);
    }

    public async Task WriteConvertedPngAsync(
        Stream input,
        ValidatedImage image,
        Stream output,
        CancellationToken cancellationToken)
    {
        if (!input.CanSeek)
            throw new ImageValidationException("Input stream must be seekable.");
        if (image.Header.Format is not (ImageFormatKind.Jpeg or ImageFormatKind.WebP))
            throw new ImageValidationException("Conversion input must be JPEG or WebP.");

        input.Position = 0;
        Image loaded;
        try
        {
            loaded = await Image.LoadAsync(input, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ImageValidationException("Image decode failed.");
        }

        using (loaded)
        {
            if (loaded.Frames.Count != 1)
                throw new ImageValidationException("Animated or multi-frame images are not supported.");

            // Preserve JPEG comments as PNG text while converting metadata containers.
            if (image.Header.Format == ImageFormatKind.Jpeg)
            {
                var comments = loaded.Metadata.GetJpegMetadata().Comments;
                if (comments is { Count: > 0 })
                {
                    var png = loaded.Metadata.GetPngMetadata();
                    foreach (var comment in comments)
                        png.TextData.Add(new PngTextData("Comment", comment.ToString(), string.Empty, string.Empty));
                }
            }

            if (image.Orientation is >= 2 and <= 8)
            {
                loaded.Metadata.ExifProfile ??= new ExifProfile();
                loaded.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)image.Orientation);
                loaded.Mutate(x => x.AutoOrient());
            }

            var exif = loaded.Metadata.ExifProfile;
            if (exif is not null)
            {
                _ = exif.RemoveValue(ExifTag.Orientation);
                _ = exif.RemoveValue(ExifTag.XResolution);
                _ = exif.RemoveValue(ExifTag.YResolution);
                _ = exif.RemoveValue(ExifTag.ResolutionUnit);
                if (exif.Values.Count == 0)
                    loaded.Metadata.ExifProfile = null;
            }

            loaded.Metadata.HorizontalResolution = image.EffectivePpi;
            loaded.Metadata.VerticalResolution = image.EffectivePpi;
            loaded.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;

            await loaded.SaveAsync(output, new PngEncoder(), cancellationToken).ConfigureAwait(false);
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteSetPpiAsync(
        Stream input,
        ValidatedImage image,
        int targetPpi,
        Stream output,
        CancellationToken cancellationToken)
    {
        if (targetPpi is < 1 or > 65535)
            throw new ImageValidationException("Target PPI is out of range.");
        if (!input.CanSeek)
            throw new ImageValidationException("Input stream must be seekable.");
        input.Position = 0;
        switch (image.Header.Format)
        {
            case ImageFormatKind.Jpeg:
                await JpegCodec.RewriteMetadataAsync(input, output, targetPpi, cancellationToken).ConfigureAwait(false);
                break;
            case ImageFormatKind.Png:
                await PngCodec.RewriteForSetPpiAsync(input, output, targetPpi, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ImageValidationException("setppi only supports static JPEG and PNG input.");
        }
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ValidateOutputAsync(
        Stream input,
        ImageFormatKind expectedFormat,
        CancellationToken cancellationToken)
    {
        if (!input.CanSeek)
            throw new ImageValidationException("Output stream must be seekable.");
        input.Position = 0;
        int width;
        int height;
        switch (expectedFormat)
        {
            case ImageFormatKind.Jpeg:
                {
                    var inspection = JpegCodec.Inspect(input, cancellationToken);
                    if (!inspection.HasExif || !inspection.ExifParsed || inspection.ExifPpi is null || !inspection.ExifHasAllResolutionTags)
                        throw new ImageValidationException("JPEG output does not contain a valid EXIF resolution.");
                    if (inspection.HasJfif && !inspection.AllJfifNeutralized)
                        throw new ImageValidationException("JPEG output still carries an absolute JFIF density.");
                    width = inspection.Width;
                    height = inspection.Height;
                    break;
                }
            case ImageFormatKind.Png:
                {
                    var inspection = PngCodec.Inspect(input, cancellationToken);
                    if (inspection.PhysCount != 1 || !inspection.HasValidPhys)
                        throw new ImageValidationException("PNG output must contain exactly one valid pHYs chunk.");
                    if (inspection.AnyExifMalformed)
                        throw new ImageValidationException("PNG output eXIf metadata is malformed.");
                    if (inspection.AnyExifResolutionTags)
                        throw new ImageValidationException("PNG output still contains an eXIf resolution source.");
                    width = inspection.Width;
                    height = inspection.Height;
                    break;
                }
            case ImageFormatKind.WebP:
                {
                    var inspection = WebpCodec.Inspect(input, cancellationToken);
                    width = inspection.Width;
                    height = inspection.Height;
                    break;
                }
            default:
                throw new ImageValidationException("Unsupported output format.");
        }

        await DecodeAndVerifyAsync(input, expectedFormat, width, height, cancellationToken).ConfigureAwait(false);
        input.Position = 0;
    }

    public bool IsFormatAllowed(CommandKind command, ImageFormatKind format) => command switch
    {
        CommandKind.Webp => format == ImageFormatKind.WebP,
        CommandKind.Convert => format == ImageFormatKind.Jpeg,
        CommandKind.SetPpi => format is ImageFormatKind.Jpeg or ImageFormatKind.Png,
        CommandKind.Scan => true,
        _ => false,
    };

    public string ResolveTargetExtension(CommandKind command, ImageFormatKind actualFormat, string sourceExtension)
    {
        if (command == CommandKind.SetPpi)
        {
            bool matches = actualFormat switch
            {
                ImageFormatKind.Jpeg => sourceExtension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || sourceExtension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase),
                ImageFormatKind.Png => sourceExtension.Equals(".png", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            return matches ? sourceExtension : actualFormat == ImageFormatKind.Jpeg ? ".jpg" : ".png";
        }
        return ".png";
    }

    public int ComputeLinearPpi(ValidatedImage image)
    {
        int displayWidth = image.Orientation is >= 5 and <= 8 ? image.Header.Height : image.Header.Width;
        return Math.Clamp(displayWidth / 10, 1, 65535);
    }

    private static async Task DecodeAndVerifyAsync(
        Stream input,
        ImageFormatKind expectedFormat,
        int expectedWidth,
        int expectedHeight,
        CancellationToken cancellationToken)
    {
        input.Position = 0;
        try
        {
            using var decoded = await Image.LoadAsync(input, cancellationToken).ConfigureAwait(false);
            if (decoded.Frames.Count != 1)
                throw new ImageValidationException("Animated or multi-frame images are not supported.");
            if (decoded.Width != expectedWidth || decoded.Height != expectedHeight)
                throw new ImageValidationException("Decoded dimensions do not match the declared image header.");
        }
        catch (ImageValidationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ImageValidationException("Image decode failed.");
        }
        finally
        {
            input.Position = 0;
        }
    }
}
