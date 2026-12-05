namespace PymPix.Core.Intake;

public enum InputFormat
{
    Unknown,
    Jpeg,
    Png,
    Gif,
    WebP,
    Tiff,
    Heif,   // AVIF and HEIC (ISO BMFF "ftyp" container)
    Svg,
    Bmp,
    Other,  // recognised but never accepted (e.g. PDF, JPEG XL, JPEG 2000)
}

/// <summary>Identifies the container format from the first bytes, independent of file name or loader.</summary>
public static class FormatSniffer
{
    public static InputFormat Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
        {
            return InputFormat.Unknown;
        }

        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return InputFormat.Jpeg;
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return InputFormat.Png;
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return InputFormat.Gif;
        if (data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return InputFormat.WebP;
        if (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8)) return InputFormat.Tiff;
        if (data[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = data[8..12];
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8) || brand.SequenceEqual("heic"u8)
                || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8))
            {
                return InputFormat.Heif;
            }

            return InputFormat.Other; // e.g. Canon CR3 ("crx "), MP4
        }

        if (data.StartsWith("BM"u8)) return InputFormat.Bmp;
        if (data.StartsWith("%PDF"u8)) return InputFormat.Other;
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0x0A]) || data.StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 0x0C, (byte)'J', (byte)'X', (byte)'L', (byte)' '])) return InputFormat.Other;
        if (data.StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 0x0C, (byte)'j', (byte)'P', (byte)' ', (byte)' '])) return InputFormat.Other;

        // SVG: XML text with an <svg element near the start.
        var head = System.Text.Encoding.ASCII.GetString(data[..Math.Min(data.Length, 1024)]);
        if (head.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return InputFormat.Svg;

        return InputFormat.Unknown;
    }
}
