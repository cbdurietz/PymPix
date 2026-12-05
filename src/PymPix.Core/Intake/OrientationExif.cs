using System.Buffers.Binary;

namespace PymPix.Core.Intake;

/// <summary>
/// Writes a minimal EXIF block into a JPEG that holds nothing but the orientation tag.
/// Used when stripping a stored original: if jpegtran can't rotate losslessly (image size
/// not a multiple of the JPEG block), the original stays unrotated and keeps only this tag,
/// which browsers and libvips' autorotate apply.
/// </summary>
public static class OrientationExif
{
    // APP1 "Exif\0\0", big-endian TIFF header, IFD0 with one entry, no next IFD.
    private const int PayloadLength = 6 + 8 + 2 + 12 + 4;
    private const int SegmentLength = 2 + 2 + PayloadLength;   // marker + length field + payload = 36

    /// <summary>
    /// Returns a copy of <paramref name="jpeg"/> with an orientation-only APP1 segment, placed
    /// after a JFIF APP0 segment if there is one, else right after SOI. Orientation 1 returns
    /// the input unchanged. The input must not already carry EXIF.
    /// </summary>
    public static byte[] Insert(byte[] jpeg, int orientation)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        ArgumentOutOfRangeException.ThrowIfLessThan(orientation, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(orientation, 8);

        var insertAt = FindInsertionPoint(jpeg);
        if (orientation == 1)
        {
            return jpeg;
        }

        var output = new byte[jpeg.Length + SegmentLength];
        jpeg.AsSpan(0, insertAt).CopyTo(output);
        WriteSegment(output.AsSpan(insertAt, SegmentLength), (ushort)orientation);
        jpeg.AsSpan(insertAt).CopyTo(output.AsSpan(insertAt + SegmentLength));
        return output;
    }

    /// <summary>
    /// True when an EXIF block (as libvips' "exif-data": "Exif\0\0" + TIFF structure) holds nothing
    /// but IFD0 Orientation: one IFD0 entry, no further IFDs, no thumbnail. Either byte order.
    /// Anything else, including blocks this can't parse, counts as "may carry personal data".
    /// </summary>
    public static bool IsOrientationOnly(ReadOnlySpan<byte> exif)
    {
        if (exif.StartsWith("Exif\0\0"u8))
        {
            exif = exif[6..];
        }

        if (exif.Length < 8)
        {
            return false;
        }

        bool bigEndian;
        if (exif.StartsWith("MM"u8))
        {
            bigEndian = true;
        }
        else if (exif.StartsWith("II"u8))
        {
            bigEndian = false;
        }
        else
        {
            return false;
        }

        if (U16(exif, 2, bigEndian) != 42)
        {
            return false;
        }

        var ifd0 = U32(exif, 4, bigEndian);
        if (ifd0 < 8 || ifd0 > exif.Length - 18)   // count + one entry + next-IFD offset
        {
            return false;
        }

        var at = (int)ifd0;
        return U16(exif, at, bigEndian) == 1                // exactly one entry
            && U16(exif, at + 2, bigEndian) == 0x0112       // Orientation
            && U32(exif, at + 14, bigEndian) == 0;          // no IFD1 (thumbnail)
    }

    private static ushort U16(ReadOnlySpan<byte> s, int at, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(s[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(s[at..]);

    private static uint U32(ReadOnlySpan<byte> s, int at, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(s[at..]);

    private static void WriteSegment(Span<byte> s, ushort orientation)
    {
        s[0] = 0xFF;
        s[1] = 0xE1;                                                    // APP1
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], 2 + PayloadLength); // length counts itself
        "Exif\0\0"u8.CopyTo(s[4..]);

        var tiff = s[10..];                                             // offsets below are relative to here
        "MM"u8.CopyTo(tiff);                                            // big-endian
        BinaryPrimitives.WriteUInt16BigEndian(tiff[2..], 42);
        BinaryPrimitives.WriteUInt32BigEndian(tiff[4..], 8);            // IFD0 right after the header

        BinaryPrimitives.WriteUInt16BigEndian(tiff[8..], 1);            // one entry
        BinaryPrimitives.WriteUInt16BigEndian(tiff[10..], 0x0112);      // Orientation
        BinaryPrimitives.WriteUInt16BigEndian(tiff[12..], 3);           // SHORT
        BinaryPrimitives.WriteUInt32BigEndian(tiff[14..], 1);           // count
        BinaryPrimitives.WriteUInt16BigEndian(tiff[18..], orientation); // value, left-justified
        BinaryPrimitives.WriteUInt16BigEndian(tiff[20..], 0);           // padding
        BinaryPrimitives.WriteUInt32BigEndian(tiff[22..], 0);           // no IFD1
    }

    /// <summary>Walks the header segments up to SOS; rejects files that already have EXIF.</summary>
    private static int FindInsertionPoint(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            throw new ArgumentException("not a JPEG (no SOI marker)", nameof(jpeg));
        }

        var insertAt = 2;
        var pos = 2;
        while (pos + 4 <= jpeg.Length)
        {
            if (jpeg[pos] != 0xFF)
            {
                throw new ArgumentException($"expected a marker at offset {pos}", nameof(jpeg));
            }

            var marker = jpeg[pos + 1];
            if (marker == 0xFF)
            {
                pos++;                                                  // fill byte
                continue;
            }

            if (marker is 0xDA or 0xD9)
            {
                break;                                                  // start of scan or end of image
            }

            if (marker is 0x01 or >= 0xD0 and <= 0xD7)
            {
                pos += 2;                                               // standalone markers carry no length
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(pos + 2));
            if (length < 2 || pos + 2 + length > jpeg.Length)
            {
                throw new ArgumentException($"bad segment length at offset {pos}", nameof(jpeg));
            }

            var payload = jpeg.AsSpan(pos + 4, length - 2);
            if (marker == 0xE1 && payload.StartsWith("Exif\0"u8))
            {
                throw new ArgumentException("the JPEG already carries EXIF; strip it first", nameof(jpeg));
            }

            if (marker == 0xE0 && pos == insertAt && payload.StartsWith("JFIF\0"u8))
            {
                insertAt = pos + 2 + length;                            // EXIF goes after a leading JFIF segment
            }

            pos += 2 + length;
        }

        return insertAt;
    }
}
