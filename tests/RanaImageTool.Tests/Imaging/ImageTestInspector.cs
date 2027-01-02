using System.Buffers.Binary;
using System.Text;

namespace RanaImageTool.Tests.Imaging;

/// <summary>Read-only binary parsers used to verify production output independently.</summary>
internal static class ImageTestInspector
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public sealed record JfifInfo(byte Units, ushort XDensity, ushort YDensity);

    public sealed class JpegInfo
    {
        public JfifInfo? Jfif { get; set; }
        public List<byte[]> ExifTiffs { get; } = [];
        public List<(byte Marker, byte[] Payload)> Segments { get; } = [];
        public int SosOffset { get; set; }
        public int EoiOffset { get; set; }
        public bool EndsWithEoi => EoiOffset == RawLength - 2;
        public int RawLength { get; set; }
    }

    public sealed record PngChunk(string Type, byte[] Data, uint StoredCrc, uint ComputedCrc)
    {
        public bool CrcValid => StoredCrc == ComputedCrc;
    }

    public sealed class PngInfo
    {
        public List<PngChunk> Chunks { get; } = [];
        public List<(uint X, uint Y, byte Unit)> Phys { get; } = [];
        public List<byte[]> ExifTiffs { get; } = [];
        public byte[] Idat { get; set; } = [];
        public List<(string Key, string Value)> Texts { get; } = [];
        public List<string> ChunkTypes => [.. Chunks.Select(chunk => chunk.Type)];
    }

    public sealed class WebpInfo
    {
        public List<(string FourCc, byte[] Data)> Chunks { get; } = [];
        public List<byte[]> ExifTiffs { get; } = [];
        public int Vp8xFlags { get; set; }
    }

    public sealed class TiffInfo
    {
        public bool LittleEndian { get; set; }
        public Dictionary<ushort, TiffValue> Entries { get; } = [];

        public bool Has(ushort tag) => Entries.ContainsKey(tag);

        public ushort? GetShort(ushort tag)
            => Entries.TryGetValue(tag, out var value) && value.UnsignedNumbers.Count > 0
                ? (ushort)value.UnsignedNumbers[0]
                : null;

        public (uint Numerator, uint Denominator)? GetRational(ushort tag)
            => Entries.TryGetValue(tag, out var value) && value.Rationals.Count > 0
                ? value.Rationals[0]
                : null;

        public string? GetAscii(ushort tag)
            => Entries.TryGetValue(tag, out var value) ? value.Ascii : null;
    }

    public sealed class TiffValue
    {
        public ushort Tag { get; init; }
        public ushort Type { get; init; }
        public uint Count { get; init; }
        public List<ulong> UnsignedNumbers { get; } = [];
        public List<(uint Numerator, uint Denominator)> Rationals { get; } = [];
        public string? Ascii { get; set; }
    }

    public const ushort TAG_ORIENTATION = 0x0112;
    public const ushort TAG_X_RESOLUTION = 0x011A;
    public const ushort TAG_Y_RESOLUTION = 0x011B;
    public const ushort TAG_RESOLUTION_UNIT = 0x0128;
    public const ushort TAG_ARTIST = 0x013B;
    public const ushort TAG_IMAGE_DESCRIPTION = 0x010E;

    public static JpegInfo InspectJpeg(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
            throw new InvalidDataException("Missing JPEG SOI.");

        var info = new JpegInfo { RawLength = bytes.Length };
        int i = 2;
        while (i < bytes.Length)
        {
            if (bytes[i] != 0xFF)
                throw new InvalidDataException($"Expected JPEG marker at {i}.");
            while (i < bytes.Length && bytes[i] == 0xFF)
                i++;
            if (i >= bytes.Length)
                throw new InvalidDataException("Truncated JPEG marker.");
            byte marker = bytes[i++];
            if (marker == 0xD9)
            {
                info.EoiOffset = i - 2;
                break;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
                continue;
            if (marker == 0xDA)
            {
                int sos = i - 2;
                if (i + 2 > bytes.Length)
                    throw new InvalidDataException("Truncated SOS length.");
                int sosLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i, 2));
                if (sosLength < 2 || i + sosLength > bytes.Length)
                    throw new InvalidDataException("SOS length out of bounds.");
                byte[] sosHeader = bytes.AsSpan(i + 2, sosLength - 2).ToArray();
                info.Segments.Add((marker, sosHeader));
                info.SosOffset = sos;
                int eoi = bytes.Length - 2;
                while (eoi >= i && !(bytes[eoi] == 0xFF && bytes[eoi + 1] == 0xD9))
                    eoi--;
                if (eoi < i)
                    throw new InvalidDataException("JPEG EOI was not found.");
                info.EoiOffset = eoi;
                break;
            }

            if (i + 2 > bytes.Length)
                throw new InvalidDataException("Truncated JPEG segment length.");
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i, 2));
            if (length < 2 || i + length > bytes.Length)
                throw new InvalidDataException("JPEG segment length out of bounds.");
            byte[] payload = bytes.AsSpan(i + 2, length - 2).ToArray();
            info.Segments.Add((marker, payload));
            if (marker == 0xE0 && payload.Length >= 14 && payload.AsSpan(0, 5).SequenceEqual("JFIF\0"u8))
            {
                info.Jfif = new JfifInfo(payload[7], BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(8, 2)), BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(10, 2)));
            }
            else if (marker == 0xE1 && payload.Length >= 6 && payload.AsSpan(0, 6).SequenceEqual("Exif\0\0"u8))
            {
                info.ExifTiffs.Add(payload[6..]);
            }
            i += length;
        }

        return info.SosOffset == 0 || info.EoiOffset == 0 ? throw new InvalidDataException("JPEG SOS/EOI was not found.") : info;
    }

    public static PngInfo InspectPng(byte[] bytes, bool validateCrc = true)
    {
        var info = new PngInfo();
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(signature))
            throw new InvalidDataException("Invalid PNG signature.");
        var idat = new MemoryStream();
        int position = 8;
        while (position + 12 <= bytes.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position, 4));
            if (length > int.MaxValue || position + 12L + length > bytes.Length)
                throw new InvalidDataException("PNG chunk out of bounds.");
            string type = Encoding.ASCII.GetString(bytes, position + 4, 4);
            byte[] data = bytes.AsSpan(position + 8, (int)length).ToArray();
            uint stored = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + 8 + (int)length, 4));
            uint computed = Crc32(bytes.AsSpan(position + 4, 4 + (int)length));
            var chunk = new PngChunk(type, data, stored, computed);
            if (validateCrc && stored != computed)
                throw new InvalidDataException($"PNG CRC mismatch in {type}.");
            info.Chunks.Add(chunk);
            switch (type)
            {
                case "pHYs" when data.Length == 9:
                    info.Phys.Add((BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(0, 4)), BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4)), data[8]));
                    break;
                case "eXIf":
                    info.ExifTiffs.Add(data);
                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
                case "tEXt":
                    int zero = Array.IndexOf(data, (byte)0);
                    if (zero > 0)
                        info.Texts.Add((Encoding.Latin1.GetString(data, 0, zero), Encoding.Latin1.GetString(data, zero + 1, data.Length - zero - 1)));
                    break;
                case "zTXt":
                case "iTXt":
                    break;
            }
            position += 12 + (int)length;
            if (type == "IEND")
                break;
        }
        if (position != bytes.Length)
            throw new InvalidDataException("PNG has trailing bytes.");
        info.Idat = idat.ToArray();
        return info;
    }

    public static WebpInfo InspectWebp(byte[] bytes, bool validateRiffSize = true)
    {
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            throw new InvalidDataException("Invalid WebP header.");
        var info = new WebpInfo();
        int declared = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) + 8;
        if (validateRiffSize && declared != bytes.Length)
            throw new InvalidDataException("WebP RIFF size mismatch.");
        int position = 12;
        while (position + 8 <= bytes.Length)
        {
            string fourcc = Encoding.ASCII.GetString(bytes, position, 4);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 4, 4));
            if (size < 0 || position + 8L + size > bytes.Length)
                throw new InvalidDataException($"WebP chunk {fourcc} out of bounds.");
            byte[] data = bytes.AsSpan(position + 8, size).ToArray();
            info.Chunks.Add((fourcc, data));
            if (fourcc == "EXIF")
                info.ExifTiffs.Add(data.AsSpan(0, 6).SequenceEqual("Exif\0\0"u8) ? data[6..] : data);
            if (fourcc == "VP8X" && data.Length >= 1)
                info.Vp8xFlags = data[0];
            position += 8 + size + (size & 1);
        }
        return info;
    }

    public static TiffInfo ParseTiff(byte[] tiff)
    {
        if (tiff.Length < 8)
            throw new InvalidDataException("TIFF header is truncated.");
        bool little = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        bool big = tiff[0] == (byte)'M' && tiff[1] == (byte)'M';
        if (!little && !big)
            throw new InvalidDataException("Unknown TIFF byte order.");
        ushort magic = ReadUInt16(tiff.AsSpan(2, 2), little);
        if (magic != 42)
            throw new InvalidDataException("Invalid TIFF magic.");
        uint ifdOffset = ReadUInt32(tiff.AsSpan(4, 4), little);
        if (ifdOffset + 2 > tiff.Length)
            throw new InvalidDataException("TIFF IFD offset out of bounds.");
        ushort count = ReadUInt16(tiff.AsSpan((int)ifdOffset, 2), little);
        if (ifdOffset + 2 + (count * 12L) + 4 > tiff.Length)
            throw new InvalidDataException("TIFF IFD is truncated.");
        var info = new TiffInfo { LittleEndian = little };
        for (int index = 0; index < count; index++)
        {
            int entryOffset = (int)ifdOffset + 2 + (index * 12);
            ushort tag = ReadUInt16(tiff.AsSpan(entryOffset, 2), little);
            ushort type = ReadUInt16(tiff.AsSpan(entryOffset + 2, 2), little);
            uint valueCount = ReadUInt32(tiff.AsSpan(entryOffset + 4, 4), little);
            byte[] raw = new byte[12];
            Array.Copy(tiff, entryOffset, raw, 0, 12);
            int unitSize = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 => 4, 5 or 10 => 8, _ => 1 };
            long dataSize = (long)unitSize * valueCount;
            byte[] data;
            if (dataSize <= 4)
            {
                data = raw.AsSpan(8, (int)dataSize).ToArray();
            }
            else
            {
                uint offset = ReadUInt32(raw.AsSpan(8, 4), little);
                if (offset + dataSize > tiff.Length)
                    throw new InvalidDataException($"TIFF tag 0x{tag:X4} data out of bounds.");
                data = tiff.AsSpan((int)offset, (int)dataSize).ToArray();
            }

            var value = new TiffValue { Tag = tag, Type = type, Count = valueCount };
            switch (type)
            {
                case 2:
                    int zero = Array.IndexOf(data, (byte)0);
                    value.Ascii = Encoding.ASCII.GetString(data, 0, zero >= 0 ? zero : data.Length);
                    break;
                case 3:
                    for (int n = 0; n < valueCount; n++)
                        value.UnsignedNumbers.Add(ReadUInt16(data.AsSpan(n * 2, 2), little));
                    break;
                case 4:
                    for (int n = 0; n < valueCount; n++)
                        value.UnsignedNumbers.Add(ReadUInt32(data.AsSpan(n * 4, 4), little));
                    break;
                case 5:
                    for (int n = 0; n < valueCount; n++)
                        value.Rationals.Add((ReadUInt32(data.AsSpan(n * 8, 4), little), ReadUInt32(data.AsSpan((n * 8) + 4, 4), little)));
                    break;
            }
            info.Entries[tag] = value;
        }
        return info;
    }

    public static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in bytes)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> span, bool little)
        => little ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);

    private static uint ReadUInt32(ReadOnlySpan<byte> span, bool little)
        => little ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);
}
