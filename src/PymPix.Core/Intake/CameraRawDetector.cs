using System.Buffers.Binary;

namespace PymPix.Core.Intake;

/// <summary>
/// Spots camera RAW files that libvips' TIFF loader would otherwise accept and
/// silently decode as their embedded thumbnail or preview (NEF came back as 160×120).
/// Reads only the TIFF header and the first IFD.
/// </summary>
public static class CameraRawDetector
{
    private const ushort TagNewSubfileType = 0x00FE;
    private const ushort TagPhotometric = 0x0106;
    private const ushort TagSubIfds = 0x014A;
    private const ushort TagDngVersion = 0xC612;
    private const uint PhotometricCfa = 32803;
    private const uint PhotometricLinearRaw = 34892;

    public static bool IsCameraRaw(ReadOnlySpan<byte> data, out string? reason)
    {
        reason = null;
        if (data.Length < 16)
        {
            return false;
        }

        // TIFF variants with their own magic: Olympus ORF, Panasonic RW2.
        if (data.StartsWith("IIRO"u8) || data.StartsWith("MMOR"u8) || data.StartsWith("IIRS"u8))
        {
            reason = "Olympus ORF";
            return true;
        }

        if (data.StartsWith("IIU\0"u8))
        {
            reason = "Panasonic RW2";
            return true;
        }

        if (data.StartsWith("FUJIFILMCCD-RAW"u8))
        {
            reason = "Fujifilm RAF";
            return true;
        }

        if (data[4..12].SequenceEqual("ftypcrx "u8))
        {
            reason = "Canon CR3";
            return true;
        }

        var little = data.StartsWith("II*\0"u8);
        if (!little && !data.StartsWith("MM\0*"u8))
        {
            return false;
        }

        // Canon CR2: "CR" + version right after the TIFF header.
        if (data[8] == (byte)'C' && data[9] == (byte)'R')
        {
            reason = "Canon CR2";
            return true;
        }

        var tags = ReadIfd0Tags(data, little);
        if (tags.ContainsKey(TagDngVersion))
        {
            reason = "DNG";
            return true;
        }

        // Raw sensor data stored directly in IFD0.
        if (tags.TryGetValue(TagPhotometric, out var photometric) && photometric is PhotometricCfa or PhotometricLinearRaw)
        {
            reason = "TIFF with CFA/LinearRaw sensor data";
            return true;
        }

        // IFD0 is a reduced-resolution preview and the real image sits in a sub-IFD: the NEF/ARW
        // pattern. "Maker + SubIFDs" alone is not enough: Photoshop and some phones write full-size
        // TIFFs with both (seen in the conformance set: Canon EOS 20D via Photoshop, Motorola).
        var ifd0IsReduced = tags.TryGetValue(TagNewSubfileType, out var subfile) && (subfile & 1) == 1;
        if (ifd0IsReduced && tags.ContainsKey(TagSubIfds))
        {
            reason = "TIFF-based camera RAW (thumbnail IFD0 + sub-IFDs)";
            return true;
        }

        return false;
    }

    /// <summary>Tag → first value (inline SHORT/LONG values only; otherwise the offset). Empty on a malformed header.</summary>
    private static Dictionary<ushort, uint> ReadIfd0Tags(ReadOnlySpan<byte> data, bool little)
    {
        var tags = new Dictionary<ushort, uint>();
        var offset = U32(data, 4, little);
        if (offset < 8 || offset > data.Length - 2)
        {
            return tags;
        }

        var count = U16(data, (int)offset, little);
        for (var i = 0; i < count && i < 1000; i++)
        {
            var entry = (int)offset + 2 + i * 12;
            if (entry + 12 > data.Length)
            {
                break;
            }

            var tag = U16(data, entry, little);
            var type = U16(data, entry + 2, little);
            tags[tag] = type == 3 ? U16(data, entry + 8, little) : U32(data, entry + 8, little);
        }

        return tags;
    }

    private static ushort U16(ReadOnlySpan<byte> d, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(d[at..]) : BinaryPrimitives.ReadUInt16BigEndian(d[at..]);

    private static uint U32(ReadOnlySpan<byte> d, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(d[at..]) : BinaryPrimitives.ReadUInt32BigEndian(d[at..]);
}
