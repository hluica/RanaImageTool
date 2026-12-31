using System.Buffers.Binary;
using System.Text;

namespace RanaImageTool.Imaging;

internal sealed class JpegHeaderSegment
{
    public byte Marker { get; init; }
    public long Offset { get; init; }
    public long TotalLength { get; init; }
    public byte[]? Payload { get; init; }
}

internal sealed class JpegInspection
{
    public int Width { get; set; }
    public int Height { get; set; }
    public long FileLength { get; set; }
    public long FirstSosOffset { get; set; }
    public List<JpegHeaderSegment> Segments { get; } = [];
    public bool HasJfif { get; set; }
    public bool AllJfifNeutralized { get; set; } = true;
    public double? JfifPpi { get; set; }
    public bool HasExif { get; set; }
    public byte[]? ExifTiff { get; set; }
    public bool ExifParsed { get; set; }
    public bool ExifHasAllResolutionTags { get; set; }
    public double? ExifPpi { get; set; }
    public int Orientation { get; set; } = 1;

    public double EffectivePpi => ExifParsed && ExifPpi is not null
        ? ExifPpi.Value
        : JfifPpi ?? 72;

}

internal static class JpegCodec
{
    private static readonly byte[] ExifPrefix = "Exif\0\0"u8.ToArray();

    public static async Task<(int Width, int Height)> ReadDimensionsAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new ImageValidationException("JPEG input stream must be seekable.");
        stream.Position = 0;
        long fileLength = stream.Length;
        byte[] soi = new byte[2];
        StreamIo.ReadExactly(stream, soi);
        if (soi[0] != 0xFF || soi[1] != 0xD8)
            throw new ImageValidationException("Invalid JPEG SOI marker.");

        long position = 2;
        int? width = null;
        int? height = null;
        while (position < fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int first = stream.ReadByte();
            if (first < 0)
                break;
            position++;
            if (first != 0xFF)
                throw new ImageValidationException("Invalid JPEG marker structure.");
            int marker;
            do
            {
                marker = stream.ReadByte();
                if (marker < 0)
                    throw new ImageValidationException("Truncated JPEG header.");
                position++;
            }
            while (marker == 0xFF);

            if (marker == 0x00)
                throw new ImageValidationException("Invalid JPEG marker.");
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                continue;
            if (marker == 0xD8)
                throw new ImageValidationException("Unexpected duplicate JPEG SOI marker.");
            if (marker == 0xD9)
                throw new ImageValidationException("JPEG ended before SOF/SOS.");

            byte[] lengthBytes = new byte[2];
            StreamIo.ReadExactly(stream, lengthBytes);
            position += 2;
            int segmentLength = (lengthBytes[0] << 8) | lengthBytes[1];
            if (segmentLength < 2)
                throw new ImageValidationException("Invalid JPEG segment length.");
            long payloadLength = segmentLength - 2;
            long segmentEnd = position + payloadLength;
            if (segmentEnd > fileLength)
                throw new ImageValidationException("JPEG segment extends past end of file.");

            if (StreamIo.IsSofMarker((byte)marker))
            {
                if (!StreamIo.IsSupportedSofMarker((byte)marker))
                    throw new ImageValidationException("Unsupported JPEG SOF marker.");
                if (payloadLength < 6)
                    throw new ImageValidationException("Truncated JPEG SOF segment.");
                byte[] sof = new byte[6];
                StreamIo.ReadExactly(stream, sof);
                height = (sof[1] << 8) | sof[2];
                width = (sof[3] << 8) | sof[4];
                if (width <= 0 || height <= 0)
                    throw new ImageValidationException("JPEG dimensions are invalid.");
                break;
            }

            if (marker == 0xDA)
                throw new ImageValidationException("JPEG SOS appeared before SOF.");
            stream.Position = segmentEnd;
            position = segmentEnd;
        }

        if (width is null || height is null)
            throw new ImageValidationException("JPEG SOF segment was not found.");
        await Task.CompletedTask.ConfigureAwait(false);
        return (width.Value, height.Value);
    }

    public static JpegInspection Inspect(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new ImageValidationException("JPEG input stream must be seekable.");
        stream.Position = 0;
        long fileLength = stream.Length;
        byte[] soi = new byte[2];
        StreamIo.ReadExactly(stream, soi);
        if (soi[0] != 0xFF || soi[1] != 0xD8)
            throw new ImageValidationException("Invalid JPEG SOI marker.");

        var inspection = new JpegInspection { FileLength = fileLength };
        long position = 2;
        bool sawSof = false;
        bool sawSos = false;
        while (position < fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long markerStart = position;
            int first = stream.ReadByte();
            if (first < 0)
                throw new ImageValidationException("JPEG ended before image data.");
            position++;
            if (first != 0xFF)
                throw new ImageValidationException("Invalid JPEG marker structure.");
            int marker;
            do
            {
                marker = stream.ReadByte();
                if (marker < 0)
                    throw new ImageValidationException("Truncated JPEG header.");
                position++;
            }
            while (marker == 0xFF);

            if (marker == 0x00)
                throw new ImageValidationException("Invalid JPEG marker.");
            if (marker == 0x01)
                continue;
            if (marker >= 0xD0 && marker <= 0xD7)
                throw new ImageValidationException("JPEG restart marker appeared outside entropy data.");
            if (marker == 0xD8)
                throw new ImageValidationException("Unexpected duplicate JPEG SOI marker.");
            if (marker == 0xD9)
                throw new ImageValidationException("JPEG EOI appeared before image data.");

            byte[] lengthBytes = new byte[2];
            StreamIo.ReadExactly(stream, lengthBytes);
            position += 2;
            int segmentLength = (lengthBytes[0] << 8) | lengthBytes[1];
            if (segmentLength < 2)
                throw new ImageValidationException("Invalid JPEG segment length.");
            int payloadLength = segmentLength - 2;
            long payloadStart = position;
            long segmentEnd = payloadStart + payloadLength;
            if (segmentEnd > fileLength)
                throw new ImageValidationException("JPEG segment extends past end of file.");

            if (marker == 0xDA)
            {
                if (!sawSof)
                    throw new ImageValidationException("JPEG SOS appeared before SOF.");
                sawSos = true;
                inspection.FirstSosOffset = markerStart;
                stream.Position = segmentEnd;
                ScanEntropy(stream, segmentEnd, fileLength, cancellationToken);
                break;
            }

            byte[]? payload = null;
            if (marker == 0xE0 || marker == 0xE1)
            {
                payload = new byte[payloadLength];
                StreamIo.ReadExactly(stream, payload);
                if (marker == 0xE0)
                    InspectJfif(inspection, payload);
                else
                    InspectExif(inspection, payload);
            }
            else if (StreamIo.IsSofMarker((byte)marker))
            {
                if (!StreamIo.IsSupportedSofMarker((byte)marker))
                    throw new ImageValidationException("Unsupported JPEG SOF marker.");
                if (sawSof)
                    throw new ImageValidationException("JPEG contains multiple SOF segments.");
                if (payloadLength < 6)
                    throw new ImageValidationException("Truncated JPEG SOF segment.");
                sawSof = true;
                byte[] sof = new byte[6];
                StreamIo.ReadExactly(stream, sof);
                inspection.Height = (sof[1] << 8) | sof[2];
                inspection.Width = (sof[3] << 8) | sof[4];
                if (inspection.Width <= 0 || inspection.Height <= 0)
                    throw new ImageValidationException("JPEG dimensions are invalid.");
            }

            inspection.Segments.Add(new JpegHeaderSegment
            {
                Marker = (byte)marker,
                Offset = markerStart,
                TotalLength = segmentEnd - markerStart,
                Payload = payload,
            });

            stream.Position = segmentEnd;
            position = segmentEnd;
        }

        if (!sawSof)
            throw new ImageValidationException("JPEG SOF segment was not found.");
        if (!sawSos)
            throw new ImageValidationException("JPEG SOS segment was not found.");
        if (inspection.Width <= 0 || inspection.Height <= 0)
            throw new ImageValidationException("JPEG dimensions are invalid.");
        return inspection;
    }

    private static void ScanEntropy(Stream stream, long start, long fileLength, CancellationToken cancellationToken)
    {
        var reader = new BufferedReader(stream);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int b = reader.ReadByte();
            if (b < 0)
                throw new ImageValidationException("JPEG is truncated before EOI.");
            if (b != 0xFF)
                continue;
            int marker = reader.ReadByte();
            if (marker < 0)
                throw new ImageValidationException("JPEG is truncated before EOI.");
            while (marker == 0xFF)
            {
                marker = reader.ReadByte();
                if (marker < 0)
                    throw new ImageValidationException("JPEG is truncated before EOI.");
            }

            if (marker == 0x00)
                continue;
            if (marker >= 0xD0 && marker <= 0xD7)
                continue;
            if (marker == 0xD9)
            {
                if (reader.Position != fileLength)
                    throw new ImageValidationException("JPEG contains trailing data after EOI.");
                return;
            }
            if (marker == 0x01)
                continue;
            if (marker == 0xD8)
                throw new ImageValidationException("Unexpected JPEG SOI within scan data.");

            int hi = reader.ReadByte();
            if (hi < 0)
                throw new ImageValidationException("JPEG marker segment is truncated.");
            int lo = reader.ReadByte();
            if (lo < 0)
                throw new ImageValidationException("JPEG marker segment is truncated.");
            int segmentLength = (hi << 8) | lo;
            if (segmentLength < 2)
                throw new ImageValidationException("Invalid JPEG marker segment length.");
            if (StreamIo.IsSofMarker((byte)marker))
                throw new ImageValidationException("JPEG contains multiple SOF segments.");
            reader.SkipExactly(segmentLength - 2);
        }
    }

    private static void InspectJfif(JpegInspection inspection, byte[] payload)
    {
        if (payload.Length < 5 || !payload.AsSpan(0, 5).SequenceEqual("JFIF\0"u8))
            return;
        if (payload.Length < 12)
            throw new ImageValidationException("JPEG JFIF APP0 segment is truncated.");
        inspection.HasJfif = true;
        byte units = payload[7];
        int x = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(8, 2));
        int y = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(10, 2));
        if (!(units == 0 && x == 1 && y == 1))
            inspection.AllJfifNeutralized = false;
        if (units is 1 or 2 && x > 0 && x == y)
        {
            double ppi = units == 1 ? x : x / 2.54;
            if (ppi >= 1 && ppi <= 65535)
                inspection.JfifPpi = ppi;
        }
    }

    private static void InspectExif(JpegInspection inspection, byte[] payload)
    {
        if (payload.Length < ExifPrefix.Length || !payload.AsSpan(0, ExifPrefix.Length).SequenceEqual(ExifPrefix))
            return;
        inspection.HasExif = true;
        byte[] tiff = payload.AsSpan(ExifPrefix.Length).ToArray();
        if (inspection.ExifTiff is not null)
            return; // A single canonical EXIF block is kept.
        inspection.ExifTiff = tiff;
        try
        {
            TiffDocument document = TiffDocument.Parse(tiff);
            inspection.ExifParsed = true;
            inspection.Orientation = document.Orientation;
            inspection.ExifPpi = document.ResolutionPpi;
            inspection.ExifHasAllResolutionTags = document.HasAllResolutionTags;
        }
        catch (FormatException)
        {
            inspection.ExifParsed = false;
            inspection.ExifPpi = null;
            inspection.Orientation = 1;
        }
    }

    public static async Task RewriteMetadataAsync(
        Stream input,
        Stream output,
        int targetPpi,
        CancellationToken cancellationToken)
    {
        JpegInspection inspection = Inspect(input, cancellationToken);
        bool hasUsableExif = inspection.HasExif && inspection.ExifParsed && inspection.ExifTiff is not null;

        input.Position = 0;
        byte[] soi = new byte[2];
        StreamIo.ReadExactly(input, soi);
        await output.WriteAsync(soi, cancellationToken).ConfigureAwait(false);

        bool exifWritten = false;
        bool needsNewExif = !hasUsableExif;
        byte[] tiffForNewExif = needsNewExif ? TiffDocument.CreateWithResolution(targetPpi) : [];

        byte[] copyBuffer = new byte[65536];
        foreach (JpegHeaderSegment segment in inspection.Segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isJfif = segment.Marker == 0xE0 && segment.Payload is not null &&
                segment.Payload.Length >= 5 && segment.Payload.AsSpan(0, 5).SequenceEqual("JFIF\0"u8);
            if (needsNewExif && !exifWritten && !isJfif)
            {
                await WriteExifAsync(output, tiffForNewExif, cancellationToken).ConfigureAwait(false);
                exifWritten = true;
            }

            if (isJfif)
            {
                byte[] payload = segment.Payload!.ToArray();
                if (payload.Length < 12)
                    throw new ImageValidationException("JPEG JFIF APP0 segment is truncated.");
                payload[7] = 0;
                payload[8] = 0;
                payload[9] = 1;
                payload[10] = 0;
                payload[11] = 1;
                await WriteSegmentAsync(output, 0xE0, payload, cancellationToken).ConfigureAwait(false);
                if (needsNewExif && !exifWritten)
                {
                    await WriteExifAsync(output, tiffForNewExif, cancellationToken).ConfigureAwait(false);
                    exifWritten = true;
                }
                continue;
            }
            else if (segment.Marker == 0xE1 && segment.Payload is not null &&
                     segment.Payload.Length >= ExifPrefix.Length &&
                     segment.Payload.AsSpan(0, ExifPrefix.Length).SequenceEqual(ExifPrefix))
            {
                if (!exifWritten && hasUsableExif)
                {
                    byte[]? rewritten = TiffDocument.Rewrite(inspection.ExifTiff!, targetPpi, preserveValidOrientation: true);
                    if (rewritten is null)
                        throw new ImageValidationException("JPEG EXIF metadata rewrite failed.");
                    await WriteExifAsync(output, rewritten, cancellationToken).ConfigureAwait(false);
                    exifWritten = true;
                }
                continue;
            }

            input.Position = segment.Offset;
            await StreamIo.CopyExactlyAsync(input, output, segment.TotalLength, copyBuffer, cancellationToken).ConfigureAwait(false);
        }

        if (needsNewExif && !exifWritten)
        {
            await WriteExifAsync(output, tiffForNewExif, cancellationToken).ConfigureAwait(false);
        }

        input.Position = inspection.FirstSosOffset;
        await StreamIo.CopyExactlyAsync(
            input,
            output,
            inspection.FileLength - inspection.FirstSosOffset,
            copyBuffer,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteSegmentAsync(Stream output, byte marker, byte[] payload, CancellationToken cancellationToken)
    {
        int length = payload.Length + 2;
        if (length > 65535)
            throw new ImageValidationException("JPEG metadata segment is too large.");
        byte[] header = new byte[4 + payload.Length];
        header[0] = 0xFF;
        header[1] = marker;
        header[2] = (byte)(length >> 8);
        header[3] = (byte)length;
        payload.CopyTo(header, 4);
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteExifAsync(Stream output, byte[] tiff, CancellationToken cancellationToken)
    {
        byte[] payload = new byte[ExifPrefix.Length + tiff.Length];
        ExifPrefix.CopyTo(payload, 0);
        tiff.CopyTo(payload, ExifPrefix.Length);
        if (payload.Length + 2 > 65535)
            throw new ImageValidationException("JPEG EXIF metadata is too large.");
        await WriteSegmentAsync(output, 0xE1, payload, cancellationToken).ConfigureAwait(false);
    }

    public static byte[] NeutralizeJfifForValidation(byte[] payload)
    {
        byte[] copy = payload.ToArray();
        if (copy.Length < 12)
            throw new ImageValidationException("JPEG JFIF APP0 segment is truncated.");
        copy[7] = 0;
        copy[8] = 0;
        copy[9] = 1;
        copy[10] = 0;
        copy[11] = 1;
        return copy;
    }

    public static bool IsExifPayload(byte[] payload)
        => payload.Length >= ExifPrefix.Length && payload.AsSpan(0, ExifPrefix.Length).SequenceEqual(ExifPrefix);

    public static bool IsJfifPayload(byte[] payload)
        => payload.Length >= 5 && payload.AsSpan(0, 5).SequenceEqual("JFIF\0"u8);
}
