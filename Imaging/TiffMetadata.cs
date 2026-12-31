using System.Buffers.Binary;

namespace RanaImageTool.Imaging;

internal sealed class TiffEntry
{
    public ushort Tag { get; init; }
    public ushort Type { get; init; }
    public uint Count { get; init; }
    public byte[] InlineValue { get; init; } = [];
   public byte[] Data { get; init; } = [];
    public bool IsNew { get; init; }
    public long DataSize => Data.LongLength;
}

internal sealed class TiffDocument
{
    public byte[] Bytes { get; init; } = [];
    public bool LittleEndian { get; init; }
    public int IfdOffset { get; init; }
    public uint NextIfdOffset { get; init; }
    public List<TiffEntry> Entries { get; init; } = [];

    private static readonly Dictionary<ushort, int> TypeSizes = new()
    {
        [1] = 1, [2] = 1, [3] = 2, [4] = 4, [5] = 8, [6] = 1, [7] = 1,
        [8] = 2, [9] = 4, [10] = 8, [11] = 4, [12] = 8,
    };

    public static TiffDocument Parse(byte[] bytes)
    {
        if (bytes.Length < 8)
            throw new FormatException("TIFF header is truncated.");

        bool little;
        if (bytes[0] == 'I' && bytes[1] == 'I')
            little = true;
        else if (bytes[0] == 'M' && bytes[1] == 'M')
            little = false;
        else
            throw new FormatException("TIFF byte order marker is invalid.");

        ushort magic = ReadUInt16(bytes.AsSpan(2, 2), little);
        if (magic != 42)
            throw new FormatException("TIFF magic number is invalid.");

        uint ifdOffset = ReadUInt32(bytes.AsSpan(4, 4), little);
        if (ifdOffset < 8 || ifdOffset > (uint)bytes.Length - 2)
            throw new FormatException("TIFF IFD offset is out of range.");

        int offset = (int)ifdOffset;
        ushort count = ReadUInt16(bytes.AsSpan(offset, 2), little);
        long tableEnd = (long)offset + 2 + (long)count * 12 + 4;
        if (tableEnd > bytes.Length)
            throw new FormatException("TIFF IFD is truncated.");

        var entries = new List<TiffEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int entryOffset = offset + 2 + i * 12;
            ushort tag = ReadUInt16(bytes.AsSpan(entryOffset, 2), little);
            ushort type = ReadUInt16(bytes.AsSpan(entryOffset + 2, 2), little);
            uint entryCount = ReadUInt32(bytes.AsSpan(entryOffset + 4, 4), little);
            if (!TypeSizes.TryGetValue(type, out int typeSize))
                throw new FormatException("TIFF field type is not supported.");

            long dataSizeLong = (long)entryCount * typeSize;
            if (dataSizeLong < 0 || dataSizeLong > int.MaxValue)
                throw new FormatException("TIFF field size is invalid.");
            int dataSize = (int)dataSizeLong;
            byte[] valueField = bytes.AsSpan(entryOffset + 8, 4).ToArray();
            byte[] data;
            if (dataSize <= 4)
            {
                data = valueField.AsSpan(0, dataSize).ToArray();
            }
            else
            {
                uint dataOffset = ReadUInt32(valueField, little);
                if ((long)dataOffset + dataSize > bytes.Length)
                    throw new FormatException("TIFF field data is out of range.");
                data = bytes.AsSpan((int)dataOffset, dataSize).ToArray();
            }

            entries.Add(new TiffEntry
            {
                Tag = tag,
                Type = type,
                Count = entryCount,
                InlineValue = valueField,
                Data = data,
            });
        }

        uint nextIfd = ReadUInt32(bytes.AsSpan((int)tableEnd - 4, 4), little);
        return new TiffDocument
        {
            Bytes = bytes,
            LittleEndian = little,
            IfdOffset = offset,
            NextIfdOffset = nextIfd,
            Entries = entries,
        };
    }

    public ushort? GetShort(ushort tag)
    {
        TiffEntry? entry = Entries.FirstOrDefault(e => e.Tag == tag);
        if (entry is null || entry.Type != 3 || entry.Count < 1 || entry.Data.Length < 2)
            return null;
        return ReadUInt16(entry.Data.AsSpan(0, 2), LittleEndian);
    }

    public (uint Numerator, uint Denominator)? GetRational(ushort tag)
    {
        TiffEntry? entry = Entries.FirstOrDefault(e => e.Tag == tag);
        if (entry is null || entry.Type != 5 || entry.Count < 1 || entry.Data.Length < 8)
            return null;
        return (ReadUInt32(entry.Data.AsSpan(0, 4), LittleEndian),
                ReadUInt32(entry.Data.AsSpan(4, 4), LittleEndian));
    }

    public bool HasTag(ushort tag) => Entries.Any(e => e.Tag == tag);

    public bool HasAnyResolutionTag => HasTag(0x011A) || HasTag(0x011B) || HasTag(0x0128);

    public bool HasAllResolutionTags => HasTag(0x011A) && HasTag(0x011B) && HasTag(0x0128);

    public int Orientation
    {
        get
        {
            ushort? value = GetShort(0x0112);
            return value is >= 1 and <= 8 ? value.Value : 1;
        }
    }

    public bool HasValidOrientationTag
    {
        get
        {
            TiffEntry? entry = Entries.FirstOrDefault(e => e.Tag == 0x0112);
            return entry is { Type: 3, Count: 1 } && GetShort(0x0112) is >= 1 and <= 8;
        }
    }

    public double? ResolutionPpi
    {
        get
        {
            ushort? unit = GetShort(0x0128);
            var x = GetRational(0x011A);
            var y = GetRational(0x011B);
            if (unit is not (2 or 3) || x is null || y is null)
                return null;
            if (x.Value.Denominator == 0 || y.Value.Denominator == 0)
                return null;

            double xv = (double)x.Value.Numerator / x.Value.Denominator;
            double yv = (double)y.Value.Numerator / y.Value.Denominator;
            if (!double.IsFinite(xv) || !double.IsFinite(yv) || xv <= 0 || yv <= 0)
                return null;
            if (Math.Abs(xv - yv) > 1e-9 * Math.Max(1.0, Math.Abs(xv)))
                return null;

            double ppi = unit == 3 ? xv / 2.54 : xv;
            return ppi is >= 1 and <= 65535 ? ppi : null;
        }
    }

    public static TiffDocument ParseWithExifPrefix(byte[] bytes, out bool hadPrefix)
    {
        if (bytes.Length >= 6 && bytes[0] == 'E' && bytes[1] == 'x' && bytes[2] == 'i' && bytes[3] == 'f' && bytes[4] == 0 && bytes[5] == 0)
        {
            hadPrefix = true;
            return Parse(bytes.AsSpan(6).ToArray());
        }

        hadPrefix = false;
        return Parse(bytes);
    }

    public static byte[]? Rewrite(byte[] bytes, int? targetPpi, bool preserveValidOrientation)
    {
        TiffDocument document = Parse(bytes);
        bool little = document.LittleEndian;
        var retained = new List<TiffEntry>();
        foreach (TiffEntry entry in document.Entries)
        {
            if (entry.Tag is 0x011A or 0x011B or 0x0128)
                continue;

            if (entry.Tag == 0x0112)
            {
                bool valid = entry.Type == 3 && entry.Count == 1 && entry.Data.Length >= 2 &&
                    ReadUInt16(entry.Data, little) is >= 1 and <= 8;
                if (!preserveValidOrientation || !valid)
                    continue;
            }

            retained.Add(entry);
        }

        if (targetPpi.HasValue)
        {
            retained.Add(CreateRationalEntry(0x011A, targetPpi.Value, little));
            retained.Add(CreateRationalEntry(0x011B, targetPpi.Value, little));
            retained.Add(CreateUnitEntry(2, little));
        }

        if (retained.Count == 0)
            return null;

        retained.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        int entryCount = retained.Count;
        int tableSize = 2 + entryCount * 12 + 4;
        int newIfdOffset = (bytes.Length + 1) & ~1;
        int dataStart = (newIfdOffset + tableSize + 1) & ~1;

        var dataOffsets = new int[entryCount];
        int dataEnd = dataStart;
        for (int i = 0; i < entryCount; i++)
        {
            TiffEntry entry = retained[i];
            if (entry.DataSize > 4 && entry.IsNew)
            {
                dataEnd = (dataEnd + 1) & ~1;
                dataOffsets[i] = dataEnd;
                dataEnd += (int)entry.DataSize;
            }
            else
            {
                dataOffsets[i] = -1;
            }
        }

        byte[] result = new byte[dataEnd];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        WriteUInt32(result.AsSpan(4, 4), (uint)newIfdOffset, little);
        WriteUInt16(result.AsSpan(newIfdOffset, 2), (ushort)entryCount, little);
        int entryBase = newIfdOffset + 2;
        for (int i = 0; i < entryCount; i++)
        {
            TiffEntry entry = retained[i];
            int offset = entryBase + i * 12;
            WriteUInt16(result.AsSpan(offset, 2), entry.Tag, little);
            WriteUInt16(result.AsSpan(offset + 2, 2), entry.Type, little);
            WriteUInt32(result.AsSpan(offset + 4, 4), entry.Count, little);
            if (entry.DataSize > 4 && entry.IsNew)
            {
                WriteUInt32(result.AsSpan(offset + 8, 4), (uint)dataOffsets[i], little);
                Buffer.BlockCopy(entry.Data, 0, result, dataOffsets[i], (int)entry.DataSize);
            }
            else if (entry.InlineValue.Length == 4)
            {
                Buffer.BlockCopy(entry.InlineValue, 0, result, offset + 8, 4);
            }
            else
            {
                Buffer.BlockCopy(entry.Data, 0, result, offset + 8, (int)entry.DataSize);
            }
        }
        WriteUInt32(result.AsSpan(entryBase + entryCount * 12, 4), document.NextIfdOffset, little);
        return result;
    }

    public static byte[] CreateWithResolution(int targetPpi)
    {
        const int ifdOffset = 8;
        const int entryCount = 3;
        int tableSize = 2 + entryCount * 12 + 4;
        int dataStart = (ifdOffset + tableSize + 1) & ~1;
        const int rationalSize = 16;
        byte[] result = new byte[dataStart + rationalSize];
        result[0] = (byte)'I';
        result[1] = (byte)'I';
        WriteUInt16(result.AsSpan(2, 2), 42, true);
        WriteUInt32(result.AsSpan(4, 4), ifdOffset, true);
        WriteUInt16(result.AsSpan(ifdOffset, 2), entryCount, true);
        int entryBase = ifdOffset + 2;
        WriteUInt16(result.AsSpan(entryBase, 2), 0x011A, true);
        WriteUInt16(result.AsSpan(entryBase + 2, 2), 5, true);
        WriteUInt32(result.AsSpan(entryBase + 4, 4), 1, true);
        WriteUInt32(result.AsSpan(entryBase + 8, 4), (uint)dataStart, true);

        WriteUInt16(result.AsSpan(entryBase + 12, 2), 0x011B, true);
        WriteUInt16(result.AsSpan(entryBase + 14, 2), 5, true);
        WriteUInt32(result.AsSpan(entryBase + 16, 4), 1, true);
        WriteUInt32(result.AsSpan(entryBase + 20, 4), (uint)(dataStart + 8), true);

        WriteUInt16(result.AsSpan(entryBase + 24, 2), 0x0128, true);
        WriteUInt16(result.AsSpan(entryBase + 26, 2), 3, true);
        WriteUInt32(result.AsSpan(entryBase + 28, 4), 1, true);
        WriteUInt16(result.AsSpan(entryBase + 32, 2), 2, true);

        WriteUInt32(result.AsSpan(dataStart, 4), (uint)targetPpi, true);
        WriteUInt32(result.AsSpan(dataStart + 4, 4), 1, true);
        WriteUInt32(result.AsSpan(dataStart + 8, 4), (uint)targetPpi, true);
        WriteUInt32(result.AsSpan(dataStart + 12, 4), 1, true);
        return result;
    }

    private static TiffEntry CreateRationalEntry(ushort tag, int value, bool little)
    {
        byte[] data = new byte[8];
        WriteUInt32(data.AsSpan(0, 4), (uint)value, little);
        WriteUInt32(data.AsSpan(4, 4), 1, little);
        return new TiffEntry { Tag = tag, Type = 5, Count = 1, Data = data, IsNew = true };
    }

    private static TiffEntry CreateUnitEntry(ushort value, bool little)
    {
        byte[] inlineBytes = new byte[4];
        WriteUInt16(inlineBytes.AsSpan(0, 2), value, little);
        return new TiffEntry { Tag = 0x0128, Type = 3, Count = 1, InlineValue = inlineBytes, Data = inlineBytes.AsSpan(0, 2).ToArray(), IsNew = true };
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> span, bool little)
        => little ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);

    private static uint ReadUInt32(ReadOnlySpan<byte> span, bool little)
        => little ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);

    private static void WriteUInt16(Span<byte> span, ushort value, bool little)
    {
        if (little)
            BinaryPrimitives.WriteUInt16LittleEndian(span, value);
        else
            BinaryPrimitives.WriteUInt16BigEndian(span, value);
    }

    private static void WriteUInt32(Span<byte> span, uint value, bool little)
    {
        if (little)
            BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        else
            BinaryPrimitives.WriteUInt32BigEndian(span, value);
    }
}
