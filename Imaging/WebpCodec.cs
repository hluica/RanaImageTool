using System.Buffers.Binary;
using System.Text;

namespace RanaImageTool.Imaging;

internal sealed class WebpInspection
{
    public int Width { get; set; }
    public int Height { get; set; }
    public long FileLength { get; set; }
    public bool HasExif { get; set; }
    public bool ExifParsed { get; set; }
    public double? ExifPpi { get; set; }
    public int Orientation { get; set; } = 1;
    public int ImageChunkCount { get; set; }

    public double EffectivePpi => ExifParsed && ExifPpi is not null ? ExifPpi.Value : 72;
}

internal static class WebpCodec
{
    public static async Task<(int Width, int Height)> ReadDimensionsAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new ImageValidationException("WebP input stream must be seekable.");
        stream.Position = 0;
        long fileLength = stream.Length;
        if (fileLength < 12)
            throw new ImageValidationException("WebP file is truncated.");
        byte[] riff = new byte[12];
        StreamIo.ReadExactly(stream, riff);
        if (!riff.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !riff.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            throw new ImageValidationException("Invalid WebP RIFF header.");
        long declaredLength = checked((long)StreamIo.ReadUInt32LE(riff.AsSpan(4, 4)) + 8);
        if (declaredLength != fileLength)
            throw new ImageValidationException("WebP RIFF length does not match file length.");

        long pos = 12;
        bool hasCanvas = false;
        int canvasWidth = 0;
        int canvasHeight = 0;
        (int Width, int Height)? image = null;
        int imageChunkCount = 0;
        while (pos < fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string fourcc, uint size, long payloadStart, long next) = ReadChunkHeader(stream, pos, fileLength);
            if (fourcc is "ANIM" or "ANMF")
                throw new ImageValidationException("Animated WebP is not supported.");
            if (fourcc == "VP8X")
            {
                if (size < 10)
                    throw new ImageValidationException("WebP VP8X chunk is truncated.");
                stream.Position = payloadStart;
                byte[] data = new byte[10];
                StreamIo.ReadExactly(stream, data);
                if ((data[0] & 0x02) != 0)
                    throw new ImageValidationException("Animated WebP is not supported.");
                int width = 1 + (data[4] | (data[5] << 8) | (data[6] << 16));
                int height = 1 + (data[7] | (data[8] << 8) | (data[9] << 16));
                if (width <= 0 || height <= 0)
                    throw new ImageValidationException("WebP dimensions are invalid.");
                canvasWidth = width;
                canvasHeight = height;
                hasCanvas = true;
            }
            else if (fourcc is "VP8 " or "VP8L")
            {
                imageChunkCount++;
                if (imageChunkCount > 1)
                    throw new ImageValidationException("WebP contains multiple image chunks.");
                stream.Position = payloadStart;
                image = ReadImageChunkDimensions(stream, fourcc, size);
            }
            pos = next;
        }
        if (pos != fileLength)
            throw new ImageValidationException("WebP RIFF has trailing data.");
        if (imageChunkCount != 1 || image is null)
            throw new ImageValidationException("WebP image chunk was not found.");
        if (hasCanvas && (canvasWidth != image.Value.Width || canvasHeight != image.Value.Height))
            throw new ImageValidationException("WebP canvas dimensions do not match the image chunk dimensions.");
        await Task.CompletedTask.ConfigureAwait(false);
        return image.Value;
    }

    public static WebpInspection Inspect(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new ImageValidationException("WebP input stream must be seekable.");
        stream.Position = 0;
        long fileLength = stream.Length;
        if (fileLength < 12)
            throw new ImageValidationException("WebP file is truncated.");
        byte[] riff = new byte[12];
        StreamIo.ReadExactly(stream, riff);
        if (!riff.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !riff.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            throw new ImageValidationException("Invalid WebP RIFF header.");
        long declaredLength = checked((long)StreamIo.ReadUInt32LE(riff.AsSpan(4, 4)) + 8);
        if (declaredLength != fileLength)
            throw new ImageValidationException("WebP RIFF length does not match file length.");

        var inspection = new WebpInspection { FileLength = fileLength };
        bool hasCanvas = false;
        int canvasWidth = 0;
        int canvasHeight = 0;
        long pos = 12;
        while (pos < fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string fourcc, uint size, long payloadStart, long next) = ReadChunkHeader(stream, pos, fileLength);
            if (fourcc is "ANIM" or "ANMF")
                throw new ImageValidationException("Animated WebP is not supported.");

            if (fourcc == "VP8X")
            {
                if (size < 10)
                    throw new ImageValidationException("WebP VP8X chunk is truncated.");
                stream.Position = payloadStart;
                byte[] data = new byte[10];
                StreamIo.ReadExactly(stream, data);
                if ((data[0] & 0x02) != 0)
                    throw new ImageValidationException("Animated WebP is not supported.");
                int width = 1 + (data[4] | (data[5] << 8) | (data[6] << 16));
                int height = 1 + (data[7] | (data[8] << 8) | (data[9] << 16));
                if (width <= 0 || height <= 0)
                    throw new ImageValidationException("WebP dimensions are invalid.");
                canvasWidth = width;
                canvasHeight = height;
                hasCanvas = true;
            }
            else if (fourcc is "VP8 " or "VP8L")
            {
                inspection.ImageChunkCount++;
                if (inspection.ImageChunkCount > 1)
                    throw new ImageValidationException("WebP contains multiple image chunks.");
                stream.Position = payloadStart;
                (int width, int height) = ReadImageChunkDimensions(stream, fourcc, size);
                inspection.Width = width;
                inspection.Height = height;
            }
            else if (fourcc == "EXIF")
            {
                if (size > 32 * 1024 * 1024)
                    throw new ImageValidationException("WebP EXIF chunk is too large.");
                stream.Position = payloadStart;
                byte[] data = new byte[checked((int)size)];
                StreamIo.ReadExactly(stream, data);
                inspection.HasExif = true;
                if (!inspection.ExifParsed)
                {
                    try
                    {
                        var document = TiffDocument.ParseWithExifPrefix(data, out _);
                        inspection.ExifParsed = true;
                        inspection.Orientation = document.Orientation;
                        inspection.ExifPpi = document.ResolutionPpi;
                    }
                    catch (FormatException)
                    {
                        inspection.ExifParsed = false;
                    }
                }
            }

            pos = next;
        }

        return pos != fileLength
            ? throw new ImageValidationException("WebP RIFF has trailing data.")
            : inspection.ImageChunkCount != 1
            ? throw new ImageValidationException("WebP must contain exactly one static image chunk.")
            : inspection.Width <= 0 || inspection.Height <= 0
            ? throw new ImageValidationException("WebP dimensions are invalid.")
            : hasCanvas && (canvasWidth != inspection.Width || canvasHeight != inspection.Height)
            ? throw new ImageValidationException("WebP canvas dimensions do not match the image chunk dimensions.")
            : inspection;
    }

    private static (string FourCc, uint Size, long PayloadStart, long Next) ReadChunkHeader(Stream stream, long pos, long fileLength)
    {
        if (fileLength - pos < 8)
            throw new ImageValidationException("WebP chunk header is truncated.");
        stream.Position = pos;
        byte[] header = new byte[8];
        StreamIo.ReadExactly(stream, header);
        ReadOnlySpan<byte> cc = header.AsSpan(0, 4);
        foreach (byte b in cc)
        {
            if (b is < 0x20 or > 0x7E)
                throw new ImageValidationException("WebP chunk fourcc is invalid.");
        }
        string fourcc = Encoding.ASCII.GetString(cc);
        uint size = StreamIo.ReadUInt32LE(header.AsSpan(4, 4));
        long payloadStart = pos + 8;
        long payloadEnd = payloadStart + size;
        long next = payloadEnd + (size & 1u);
        if (payloadEnd > fileLength || next > fileLength)
            throw new ImageValidationException("WebP chunk extends past end of file.");
        if ((size & 1u) != 0)
        {
            stream.Position = payloadEnd;
            int pad = stream.ReadByte();
            if (pad < 0)
                throw new ImageValidationException("WebP chunk padding is truncated.");
        }
        return (fourcc, size, payloadStart, next);
    }

    private static (int Width, int Height) ReadImageChunkDimensions(Stream stream, string fourcc, uint size)
    {
        if (fourcc == "VP8 ")
        {
            if (size < 10)
                throw new ImageValidationException("WebP VP8 chunk is truncated.");
            byte[] data = new byte[10];
            StreamIo.ReadExactly(stream, data);
            if (data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A)
                throw new ImageValidationException("WebP VP8 start code is invalid.");
            int width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6, 2)) & 0x3FFF;
            int height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8, 2)) & 0x3FFF;
            return width <= 0 || height <= 0 ? throw new ImageValidationException("WebP dimensions are invalid.") : ((int Width, int Height))(width, height);
        }
        else
        {
            if (size < 5)
                throw new ImageValidationException("WebP VP8L chunk is truncated.");
            byte[] data = new byte[5];
            StreamIo.ReadExactly(stream, data);
            if (data[0] != 0x2F)
                throw new ImageValidationException("WebP VP8L signature is invalid.");
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1, 4));
            int width = 1 + (int)(bits & 0x3FFF);
            int height = 1 + (int)((bits >> 14) & 0x3FFF);
            return (width, height);
        }
    }
}
