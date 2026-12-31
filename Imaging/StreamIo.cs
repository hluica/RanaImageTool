using System.Buffers.Binary;

namespace RanaImageTool.Imaging;

internal static class StreamIo
{
    public static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer[offset..]);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of stream.");
            offset += read;
        }
    }

    public static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of stream.");
            offset += read;
        }
    }

    public static async Task CopyExactlyAsync(
        Stream source,
        Stream destination,
        long count,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        long remaining = count;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int want = (int)Math.Min(buffer.Length, remaining);
            int read = await source.ReadAsync(buffer.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of stream.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            remaining -= read;
        }
    }

    public static ushort ReadUInt16BE(ReadOnlySpan<byte> span) => BinaryPrimitives.ReadUInt16BigEndian(span);
    public static uint ReadUInt32BE(ReadOnlySpan<byte> span) => BinaryPrimitives.ReadUInt32BigEndian(span);
    public static ushort ReadUInt16LE(ReadOnlySpan<byte> span) => BinaryPrimitives.ReadUInt16LittleEndian(span);
    public static uint ReadUInt32LE(ReadOnlySpan<byte> span) => BinaryPrimitives.ReadUInt32LittleEndian(span);

   public static void WriteUInt32BE(Span<byte> span, uint value) => BinaryPrimitives.WriteUInt32BigEndian(span, value);
    public static void WriteUInt32LE(Span<byte> span, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(span, value);

    public static bool IsSofMarker(byte marker)
        => marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

    public static bool IsSupportedSofMarker(byte marker) => marker is 0xC0 or 0xC1 or 0xC2;
}

internal sealed class BufferedReader
{
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[65536];
    private int _offset;
    private int _count;

    public BufferedReader(Stream stream)
    {
        _stream = stream;
        Position = stream.Position;
    }

    public long Position { get; private set; }

    private bool Fill()
    {
        _count = _stream.Read(_buffer, 0, _buffer.Length);
        _offset = 0;
        return _count > 0;
    }

    public int ReadByte()
    {
        if (_offset >= _count && !Fill())
            return -1;
        Position++;
        return _buffer[_offset++];
    }

    public void ReadExactly(Span<byte> destination)
    {
        int written = 0;
        while (written < destination.Length)
        {
            if (_offset >= _count && !Fill())
                throw new EndOfStreamException("Unexpected end of stream.");
            int available = _count - _offset;
            int take = Math.Min(available, destination.Length - written);
            _buffer.AsSpan(_offset, take).CopyTo(destination[written..]);
            _offset += take;
            Position += take;
            written += take;
        }
    }

    public void SkipExactly(long count)
    {
        long remaining = count;
        while (remaining > 0)
        {
            if (_offset >= _count && !Fill())
                throw new EndOfStreamException("Unexpected end of stream.");
            int available = _count - _offset;
            int take = (int)Math.Min(available, remaining);
            _offset += take;
            Position += take;
            remaining -= take;
        }
    }

    public void CopyExactlyTo(Stream destination, long count, byte[] transferBuffer)
    {
        long remaining = count;
        while (remaining > 0)
        {
            if (_offset >= _count && !Fill())
                throw new EndOfStreamException("Unexpected end of stream.");
            int available = _count - _offset;
            int take = (int)Math.Min(available, remaining);
            destination.Write(_buffer, _offset, take);
            _offset += take;
            Position += take;
            remaining -= take;
        }
    }
}

internal sealed class PngCrc32
{
    private static readonly uint[] Table = CreateTable();
    private uint _crc = 0xFFFFFFFFu;

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            _crc = Table[(_crc ^ b) & 0xFF] ^ (_crc >> 8);
    }

    public uint Finish() => _crc ^ 0xFFFFFFFFu;

    public static uint Hash(ReadOnlySpan<byte> data)
    {
        var crc = new PngCrc32();
        crc.Append(data);
        return crc.Finish();
    }
}
