using System.Buffers.Binary;
using System.Text;

namespace RanaImageTool.Imaging;

internal sealed class PngInspection
{
    public int Width { get; set; }
    public int Height { get; set; }
    public long FileLength { get; set; }
    public int PhysCount { get; set; }
    public bool HasValidPhys { get; set; }
    public double? PhysPpi { get; set; }
    public int ExifChunkCount { get; set; }
    public bool HasExif { get; set; }
    public bool AnyExifMalformed { get; set; }
    public bool AnyExifResolutionTags { get; set; }
    public bool AnyExifParsed { get; set; }
    public double? ExifPpi { get; set; }
    public int Orientation { get; set; } = 1;

    public double EffectivePpi => PhysPpi ?? ExifPpi ?? 72;
}

internal static class PngCodec
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static async Task<(int Width, int Height)> ReadDimensionsAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new ImageValidationException("PNG input stream must be seekable.");
        stream.Position = 0;
        byte[] signature = new byte[8];
        StreamIo.ReadExactly(stream, signature);
        if (!signature.AsSpan().SequenceEqual(Signature))
            throw new ImageValidationException("Invalid PNG signature.");
        byte[] header = new byte[8];
        StreamIo.ReadExactly(stream, header);
        if (!header.AsSpan(4, 4).SequenceEqual("IHDR"u8))
            throw new ImageValidationException("PNG IHDR was not the first chunk.");
        int length = checked((int)StreamIo.ReadUInt32BE(header.AsSpan(0, 4)));
        if (length != 13)
            throw new ImageValidationException("PNG IHDR chunk length is invalid.");
        byte[] data = new byte[13];
        StreamIo.ReadExactly(stream, data);
        int width = (int)StreamIo.ReadUInt32BE(data.AsSpan(0, 4));
        int height = (int)StreamIo.ReadUInt32BE(data.AsSpan(4, 4));
        if (width <= 0 || height <= 0)
            throw new ImageValidationException("PNG dimensions are invalid.");
        await Task.CompletedTask.ConfigureAwait(false);
        return (width, height);
    }

    public static PngInspection Inspect(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new ImageValidationException("PNG input stream must be seekable.");
        stream.Position = 0;
        long fileLength = stream.Length;
        byte[] signature = new byte[8];
        StreamIo.ReadExactly(stream, signature);
        if (!signature.AsSpan().SequenceEqual(Signature))
            throw new ImageValidationException("Invalid PNG signature.");

        var inspection = new PngInspection { FileLength = fileLength };
        bool firstChunk = true;
        bool sawIhdr = false;
        bool sawIdat = false;
        byte[] transfer = new byte[65536];

        bool sawIend;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] header = new byte[8];
            int headerRead = stream.ReadAtLeast(header, 8, throwOnEndOfStream: false);
            if (headerRead == 0)
                throw new ImageValidationException("PNG is missing IEND.");
            if (headerRead != 8)
                throw new ImageValidationException("PNG chunk header is truncated.");

            uint length = StreamIo.ReadUInt32BE(header.AsSpan(0, 4));
            if (length > int.MaxValue)
                throw new ImageValidationException("PNG chunk length is invalid.");
            ReadOnlySpan<byte> typeBytes = header.AsSpan(4, 4);
            if (!IsValidChunkType(typeBytes))
                throw new ImageValidationException("PNG chunk type is invalid.");
            string type = Encoding.ASCII.GetString(typeBytes);
            if (firstChunk && type != "IHDR")
                throw new ImageValidationException("PNG IHDR was not the first chunk.");
            firstChunk = false;
            if (type is "acTL" or "fcTL" or "fdAT")
                throw new ImageValidationException("APNG is not supported.");
            if (type == "IHDR" && sawIhdr)
                throw new ImageValidationException("PNG contains multiple IHDR chunks.");
            if (type == "IEND" && length != 0)
                throw new ImageValidationException("PNG IEND chunk length is invalid.");
            if (type == "pHYs" && length != 9)
                throw new ImageValidationException("PNG pHYs chunk length is invalid.");

            long dataStart = stream.Position;
            long dataEnd = dataStart + length;
            if (dataEnd > fileLength)
                throw new ImageValidationException("PNG chunk extends past end of file.");
            var crc = new PngCrc32();
            crc.Append(typeBytes);
            byte[]? collected = null;
            if (type is "IHDR" or "pHYs" or "eXIf")
            {
                collected = new byte[(int)length];
                StreamIo.ReadExactly(stream, collected);
                crc.Append(collected);
            }
            else
            {
                long remaining = length;
                while (remaining > 0)
                {
                    int take = (int)Math.Min(transfer.Length, remaining);
                    int read = stream.Read(transfer, 0, take);
                    if (read == 0)
                        throw new ImageValidationException("PNG chunk data is truncated.");
                    crc.Append(transfer.AsSpan(0, read));
                    remaining -= read;
                }
            }
            byte[] crcBytes = new byte[4];
            StreamIo.ReadExactly(stream, crcBytes);
            if (crc.Finish() != StreamIo.ReadUInt32BE(crcBytes))
                throw new ImageValidationException($"PNG {type} chunk CRC is invalid.");

            if (type == "IHDR")
            {
                if (length != 13 || collected is null)
                    throw new ImageValidationException("PNG IHDR chunk length is invalid.");
                int width = (int)StreamIo.ReadUInt32BE(collected.AsSpan(0, 4));
                int height = (int)StreamIo.ReadUInt32BE(collected.AsSpan(4, 4));
                if (width <= 0 || height <= 0)
                    throw new ImageValidationException("PNG dimensions are invalid.");
                inspection.Width = width;
                inspection.Height = height;
                sawIhdr = true;
            }
            else if (type == "IDAT")
            {
                sawIdat = true;
            }
            else if (type == "pHYs")
            {
                inspection.PhysCount++;
                uint x = StreamIo.ReadUInt32BE(collected!.AsSpan(0, 4));
                uint y = StreamIo.ReadUInt32BE(collected.AsSpan(4, 4));
                byte unit = collected![8];
                if (unit == 1 && x == y && x > 0)
                {
                    double rawPpi = x * 0.0254;
                    if (rawPpi is > 0 and <= 65535)
                    {
                        inspection.HasValidPhys = true;
                        // A target of 1 PPI is stored as 39 pixels/metre, whose exact
                        // conversion is 0.9906. Treat that representable lower edge as 1 PPI.
                        inspection.PhysPpi ??= Math.Max(1.0, rawPpi);
                    }
                }
            }
            else if (type == "eXIf")
            {
                inspection.ExifChunkCount++;
                inspection.HasExif = true;
                if (collected is not null)
                {
                    try
                    {
                        var document = TiffDocument.Parse(collected);
                        if (!inspection.AnyExifParsed)
                        {
                            inspection.Orientation = document.Orientation;
                            inspection.ExifPpi = document.ResolutionPpi;
                        }
                        inspection.AnyExifParsed = true;
                        inspection.AnyExifResolutionTags |= document.HasAnyResolutionTag;
                    }
                    catch (FormatException)
                    {
                        inspection.AnyExifMalformed = true;
                    }
                }
            }
            else if (type == "IEND")
            {
                sawIend = true;
                if (stream.Position != fileLength)
                    throw new ImageValidationException("PNG contains trailing data after IEND.");
                break;
            }
        }

        return !sawIhdr
            ? throw new ImageValidationException("PNG IHDR chunk was not found.")
            : !sawIdat
            ? throw new ImageValidationException("PNG IDAT chunk was not found.")
            : !sawIend
            ? throw new ImageValidationException("PNG IEND chunk was not found.")
            : inspection;
    }

    private static bool IsValidChunkType(ReadOnlySpan<byte> type)
    {
        foreach (byte b in type)
        {
            if (b is not ((>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z')))
                return false;
        }
        return true;
    }

    public static async Task RewriteForSetPpiAsync(
        Stream input,
        Stream output,
        int targetPpi,
        CancellationToken cancellationToken)
    {
        input.Position = 0;
        byte[] signature = new byte[8];
        StreamIo.ReadExactly(input, signature);
        await output.WriteAsync(signature, cancellationToken).ConfigureAwait(false);
        bool wrotePhys = false;
        byte[] transfer = new byte[65536];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] header = new byte[8];
            StreamIo.ReadExactly(input, header);
            uint length = StreamIo.ReadUInt32BE(header.AsSpan(0, 4));
            string type = Encoding.ASCII.GetString(header.AsSpan(4, 4));

            if (type == "pHYs")
            {
                input.Position += (long)length + 4;
                continue;
            }
            if (type == "IHDR")
            {
                await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                await StreamIo.CopyExactlyAsync(input, output, (long)length + 4, transfer, cancellationToken).ConfigureAwait(false);
                uint ppm = checked((uint)Math.Round(targetPpi / 0.0254, MidpointRounding.AwayFromZero));
                byte[] physData = new byte[9];
                StreamIo.WriteUInt32BE(physData.AsSpan(0, 4), ppm);
                StreamIo.WriteUInt32BE(physData.AsSpan(4, 4), ppm);
                physData[8] = 1;
                await WriteChunkAsync(output, "pHYs", physData, cancellationToken).ConfigureAwait(false);
                wrotePhys = true;
                continue;
            }
            if (type == "eXIf")
            {
                byte[] data = new byte[checked((int)length)];
                StreamIo.ReadExactly(input, data);
                byte[] ignoredCrc = new byte[4];
                StreamIo.ReadExactly(input, ignoredCrc);
                byte[]? rewritten;
                try
                {
                    rewritten = TiffDocument.Rewrite(data, targetPpi: null, preserveValidOrientation: true);
                }
                catch (FormatException)
                {
                    // Corrupt legacy metadata cannot be preserved; dropping it must not block rewriting pHYs.
                    rewritten = null;
                }

                if (rewritten is not null)
                    await WriteChunkAsync(output, "eXIf", rewritten, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await StreamIo.CopyExactlyAsync(input, output, (long)length + 4, transfer, cancellationToken).ConfigureAwait(false);
            if (type == "IEND")
                break;
        }

        if (!wrotePhys)
            throw new ImageValidationException("PNG pHYs chunk was not written.");
    }

    private static async Task WriteChunkAsync(Stream output, string chunkType, byte[] data, CancellationToken cancellationToken)
    {
        byte[] header = new byte[8];
        StreamIo.WriteUInt32BE(header.AsSpan(0, 4), (uint)data.Length);
        StreamIo.WriteUInt32BE(header.AsSpan(4, 4), (uint)((chunkType[0] << 24) | (chunkType[1] << 16) | (chunkType[2] << 8) | chunkType[3]));
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        var crc = new PngCrc32();
        crc.Append(header.AsSpan(4, 4));
        crc.Append(data);
        byte[] crcBytes = new byte[4];
        StreamIo.WriteUInt32BE(crcBytes, crc.Finish());
        await output.WriteAsync(crcBytes, cancellationToken).ConfigureAwait(false);
    }
}
