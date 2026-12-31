using System.Buffers.Binary;
using System.Text;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace RanaImageTool.Tests.Imaging;

internal sealed record ExifSpec(
    ushort? Orientation = null,
    uint? XResolutionNumerator = null,
    uint? YResolutionNumerator = null,
    uint XResolutionDenominator = 1,
    uint YResolutionDenominator = 1,
    ushort? ResolutionUnit = null,
    string? Artist = null,
    string? ImageDescription = null);

internal static class ImageFixtureFactory
{
    public static async Task<byte[]> CreateJpegAsync(
        int width,
        int height,
        Func<int, int, Rgba32>? pixel = null,
        bool progressive = false)
    {
        using var image = CreateImage(width, height, pixel);
        using var stream = new MemoryStream();
        await image.SaveAsync(stream, new JpegEncoder { Quality = 100, Progressive = progressive });
        return stream.ToArray();
    }

    public static async Task<byte[]> CreatePngAsync(
        int width,
        int height,
        Func<int, int, Rgba32>? pixel = null)
    {
        using var image = CreateImage(width, height, pixel);
        using var stream = new MemoryStream();
        await image.SaveAsync(stream, new PngEncoder());
        return stream.ToArray();
    }

    public static async Task<byte[]> CreateWebpAsync(
        int width,
        int height,
        Func<int, int, Rgba32>? pixel = null)
    {
        using var image = CreateImage(width, height, pixel);
        using var stream = new MemoryStream();
        await image.SaveAsync(stream, new WebpEncoder { Quality = 100 });
        return stream.ToArray();
    }

    private static Image<Rgba32> CreateImage(int width, int height, Func<int, int, Rgba32>? pixel)
    {
        var image = new Image<Rgba32>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                image[x, y] = pixel is null ? new Rgba32(40, 120, 210, 255) : pixel(x, y);
        }
        return image;
    }

    public static byte[] BuildTiff(ExifSpec spec)
    {
        var entries = new List<(ushort Tag, ushort Type, uint Count, byte[]? Data, byte[]? Inline)>();
        if (spec.Orientation is ushort orientation)
            entries.Add((ImageTestInspector.TagOrientation, 3, 1, null, ShortInline(orientation)));
        if (spec.XResolutionNumerator is uint xNumerator)
            entries.Add((ImageTestInspector.TagXResolution, 5, 1, RationalData(xNumerator, spec.XResolutionDenominator), null));
        if (spec.YResolutionNumerator is uint yNumerator)
            entries.Add((ImageTestInspector.TagYResolution, 5, 1, RationalData(yNumerator, spec.YResolutionDenominator), null));
        if (spec.ResolutionUnit is ushort unit)
            entries.Add((ImageTestInspector.TagResolutionUnit, 3, 1, null, ShortInline(unit)));
        if (spec.Artist is not null)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(spec.Artist + "\0");
            entries.Add((ImageTestInspector.TagArtist, 2, (uint)ascii.Length, ascii, null));
        }
        if (spec.ImageDescription is not null)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(spec.ImageDescription + "\0");
            entries.Add((ImageTestInspector.TagImageDescription, 2, (uint)ascii.Length, ascii, null));
        }

        entries.Sort((left, right) => left.Tag.CompareTo(right.Tag));
        int ifdSize = 2 + entries.Count * 12 + 4;
        int dataOffset = 8 + ifdSize;
        using var data = new MemoryStream();
        var offsets = new Dictionary<ushort, int>();
        foreach (var entry in entries)
        {
            if (entry.Data is null) continue;
            if (data.Length % 2 != 0) data.WriteByte(0);
            offsets[entry.Tag] = dataOffset + (int)data.Length;
            data.Write(entry.Data);
        }

        using var tiff = new MemoryStream();
        tiff.Write("II"u8);
        tiff.WriteByte(42);
        tiff.WriteByte(0);
        WriteUInt32(tiff, 8);
        WriteUInt16(tiff, (ushort)entries.Count);
        foreach (var entry in entries)
        {
            WriteUInt16(tiff, entry.Tag);
            WriteUInt16(tiff, entry.Type);
            WriteUInt32(tiff, entry.Count);
            if (entry.Inline is not null)
            {
                tiff.Write(entry.Inline);
                tiff.Write(new byte[4 - entry.Inline.Length]);
            }
            else
            {
                WriteUInt32(tiff, (uint)offsets[entry.Tag]);
            }
        }
        WriteUInt32(tiff, 0);
        tiff.Write(data.ToArray());
        return tiff.ToArray();
    }

    private static byte[] ShortInline(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] RationalData(uint numerator, uint denominator)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), numerator);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), denominator);
        return bytes;
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    public static byte[] WithJpegExif(byte[] jpeg, byte[] tiff)
    {
        byte[] payload = new byte[6 + tiff.Length];
        payload[0] = (byte)'E'; payload[1] = (byte)'x'; payload[2] = (byte)'i'; payload[3] = (byte)'f';
        Array.Copy(tiff, 0, payload, 6, tiff.Length);
        byte[] segment = new byte[4 + payload.Length];
        segment[0] = 0xFF; segment[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2, 2), (ushort)(payload.Length + 2));
        Array.Copy(payload, 0, segment, 4, payload.Length);
        return InsertJpegSegment(jpeg, segment);
    }

    public static byte[] AddJpegComment(byte[] jpeg, string comment)
    {
        byte[] payload = Encoding.UTF8.GetBytes(comment);
        byte[] segment = new byte[4 + payload.Length];
        segment[0] = 0xFF; segment[1] = 0xFE;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2, 2), (ushort)(payload.Length + 2));
        Array.Copy(payload, 0, segment, 4, payload.Length);
        return InsertJpegSegment(jpeg, segment);
    }

    public static byte[] AddJpegApp2(byte[] jpeg, byte[] payload)
    {
        byte[] segment = new byte[4 + payload.Length];
        segment[0] = 0xFF; segment[1] = 0xE2;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2, 2), (ushort)(payload.Length + 2));
        Array.Copy(payload, 0, segment, 4, payload.Length);
        return InsertJpegSegment(jpeg, segment);
    }

    private static byte[] InsertJpegSegment(byte[] jpeg, byte[] segment)
    {
        int insertAt = 2;
        if (jpeg.Length >= 6 && jpeg[2] == 0xFF && jpeg[3] == 0xE0)
        {
            int app0Length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(4, 2));
            if (4 + app0Length <= jpeg.Length) insertAt = 4 + app0Length;
        }
        byte[] result = new byte[jpeg.Length + segment.Length];
        Array.Copy(jpeg, 0, result, 0, insertAt);
        Array.Copy(segment, 0, result, insertAt, segment.Length);
        Array.Copy(jpeg, insertAt, result, insertAt + segment.Length, jpeg.Length - insertAt);
        return result;
    }

    public static byte[] SetJfif(byte[] jpeg, byte units, ushort xDensity, ushort yDensity)
    {
        int i = 2;
        while (i + 4 <= jpeg.Length)
        {
            if (jpeg[i] != 0xFF) break;
            byte marker = jpeg[i + 1];
            if (marker == 0xDA) break;
            if (marker == 0xD8 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(i + 2, 2));
            int payloadAt = i + 4;
            if (marker == 0xE0 && length >= 16 && jpeg.AsSpan(payloadAt, 5).SequenceEqual("JFIF\0"u8))
            {
                byte[] copy = (byte[])jpeg.Clone();
                copy[payloadAt + 7] = units;
                BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(payloadAt + 8, 2), xDensity);
                BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(payloadAt + 10, 2), yDensity);
                return copy;
            }
            i += 2 + length;
        }
        throw new InvalidOperationException("JPEG JFIF APP0 segment was not found.");
    }

    public static byte[] BuildPngChunk(string type, byte[] data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(0, 4), (uint)data.Length);
        Encoding.ASCII.GetBytes(type, chunk.AsSpan(4, 4));
        Array.Copy(data, 0, chunk, 8, data.Length);
        uint crc = ImageTestInspector.Crc32(chunk.AsSpan(4, 4 + data.Length));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length, 4), crc);
        return chunk;
    }

    public static byte[] PngWithMetadata(
        byte[] png,
        byte[]? exifTiff = null,
        (uint X, uint Y, byte Unit)? phys = null)
    {
        ImageTestInspector.PngInfo info = ImageTestInspector.InspectPng(png);
        var chunks = new List<(string Type, byte[] Data)>();
        foreach (ImageTestInspector.PngChunk chunk in info.Chunks)
        {
            if (chunk.Type == "pHYs" || chunk.Type == "eXIf") continue;
            chunks.Add((chunk.Type, chunk.Data));
        }
        int insertAt = 1; // after IHDR
        if (phys is not null)
        {
            byte[] data = new byte[9];
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0, 4), phys.Value.X);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), phys.Value.Y);
            data[8] = phys.Value.Unit;
            chunks.Insert(insertAt++, ("pHYs", data));
        }
        if (exifTiff is not null)
            chunks.Insert(insertAt, ("eXIf", exifTiff));
        return RebuildPng(chunks);
    }

    public static byte[] RebuildPng(IEnumerable<(string Type, byte[] Data)> chunks)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        foreach (var chunk in chunks)
            output.Write(BuildPngChunk(chunk.Type, chunk.Data));
        return output.ToArray();
    }

    public static byte[] InsertPngChunkAfterIhdr(byte[] png, string type, byte[] data)
    {
        ImageTestInspector.PngInfo info = ImageTestInspector.InspectPng(png);
        var chunks = info.Chunks.Select(chunk => (chunk.Type, chunk.Data)).ToList();
        chunks.Insert(1, (type, data));
        return RebuildPng(chunks);
    }

    public static byte[] RemovePngChunk(byte[] png, string type)
    {
        ImageTestInspector.PngInfo info = ImageTestInspector.InspectPng(png);
        return RebuildPng(info.Chunks.Where(chunk => chunk.Type != type).Select(chunk => (chunk.Type, chunk.Data)));
    }

    public static byte[] MutatePngChunk(byte[] png, string type, Func<byte[], byte[]> mutation, bool fixCrc)
    {
        ImageTestInspector.PngInfo info = ImageTestInspector.InspectPng(png);
        var chunks = new List<(string Type, byte[] Data)>();
        bool mutated = false;
        foreach (ImageTestInspector.PngChunk chunk in info.Chunks)
        {
            if (!mutated && chunk.Type == type)
            {
                chunks.Add((chunk.Type, mutation((byte[])chunk.Data.Clone())));
                mutated = true;
            }
            else
            {
                chunks.Add((chunk.Type, chunk.Data));
            }
        }
        if (!mutated) throw new InvalidOperationException($"PNG chunk {type} not found.");
        byte[] rebuilt = RebuildPng(chunks);
        if (fixCrc) return rebuilt;
        // Corrupt the CRC of the first mutated chunk.
        int position = 8;
        while (position + 12 <= rebuilt.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(rebuilt.AsSpan(position, 4));
            string chunkType = Encoding.ASCII.GetString(rebuilt, position + 4, 4);
            if (chunkType == type)
            {
                rebuilt[position + 8 + (int)length] ^= 0xFF;
                return rebuilt;
            }
            position += 12 + (int)length;
        }
        throw new InvalidOperationException("Mutated chunk was not located for CRC corruption.");
    }

    public static byte[] Truncate(byte[] bytes, int count) => bytes[..^count];

    public static byte[] CreateAnimatedWebpContainer(byte[] staticWebp)
    {
        ImageTestInspector.WebpInfo info = ImageTestInspector.InspectWebp(staticWebp);
        var chunks = info.Chunks.ToList();
        chunks.Add(("ANIM", new byte[] { 0, 0, 0, 0, 100, 0 }));
        return BuildWebp(chunks);
    }

    public static byte[] AddWebpExif(byte[] webp, byte[] tiff, int width, int height)
    {
        ImageTestInspector.WebpInfo info = ImageTestInspector.InspectWebp(webp);
        var chunks = info.Chunks.Where(chunk => chunk.FourCc is not "VP8X" and not "EXIF").ToList();
        int flags = 0x08 | (chunks.Any(chunk => chunk.FourCc == "ALPH") ? 0x10 : 0);
        byte[] vp8x = new byte[10];
        vp8x[0] = (byte)flags;
        Write24LittleEndian(vp8x.AsSpan(4, 3), (uint)(width - 1));
        Write24LittleEndian(vp8x.AsSpan(7, 3), (uint)(height - 1));
        chunks.Insert(0, ("VP8X", vp8x));
        chunks.Add(("EXIF", tiff));
        return BuildWebp(chunks);
    }

    public static byte[] BuildWebp(IEnumerable<(string FourCc, byte[] Data)> chunks)
    {
        using var body = new MemoryStream();
        foreach (var chunk in chunks)
        {
            body.Write(Encoding.ASCII.GetBytes(chunk.FourCc));
            byte[] size = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)chunk.Data.Length);
            body.Write(size);
            body.Write(chunk.Data);
            if ((chunk.Data.Length & 1) != 0) body.WriteByte(0);
        }
        byte[] payload = body.ToArray();
        using var output = new MemoryStream();
        output.Write("RIFF"u8);
        Span<byte> riffSize = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(riffSize, (uint)(4 + payload.Length));
        output.Write(riffSize);
        output.Write("WEBP"u8);
        output.Write(payload);
        return output.ToArray();
    }

    public static byte[] MutateWebpRiffSize(byte[] webp, int delta)
    {
        byte[] copy = (byte[])webp.Clone();
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(4, 4), (uint)(size + delta));
        return copy;
    }

    public static uint PpmForPpi(int ppi) => (uint)Math.Round(ppi / 0.0254);

    private static void Write24LittleEndian(Span<byte> span, uint value)
    {
        span[0] = (byte)(value & 0xFF);
        span[1] = (byte)((value >> 8) & 0xFF);
        span[2] = (byte)((value >> 16) & 0xFF);
    }
}

internal sealed class ShortReadStream : Stream
{
    private readonly byte[] _data;
    private int _position;
    private readonly int _maxRead;

    public ShortReadStream(byte[] data, int maxRead)
    {
        _data = data;
        _maxRead = maxRead;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _data.Length;
    public override long Position { get => _position; set => _position = checked((int)value); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int allowed = Math.Min(Math.Min(count, _maxRead), _data.Length - _position);
        if (allowed <= 0) return 0;
        Array.Copy(_data, _position, buffer, offset, allowed);
        _position += allowed;
        return allowed;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int allowed = Math.Min(Math.Min(buffer.Length, _maxRead), _data.Length - _position);
        if (allowed <= 0) return ValueTask.FromResult(0);
        _data.AsSpan(_position, allowed).CopyTo(buffer.Span);
        _position += allowed;
        return ValueTask.FromResult(allowed);
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin)
    {
        long next = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _data.Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (next < 0 || next > _data.Length) throw new IOException("Seek outside the stream.");
        _position = (int)next;
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
