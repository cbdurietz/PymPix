using NetVips;

namespace PymPix.Core.Intake;

public enum DecodeStrategy
{
    /// <summary>Decode at full size, rotate, convert to sRGB, then downscale in linear light (step 1 pipeline).</summary>
    Full,

    /// <summary>libvips thumbnail in linear light: rotation and colour handled inside, no shrink-on-load.</summary>
    ThumbnailLinear,

    /// <summary>libvips thumbnail in gamma space: allows shrink-on-load (JPEG decoded at 1/2, 1/4 or 1/8 size).</summary>
    Thumbnail,
}

/// <summary>Turns accepted bytes into a normalized, downscaled image, strictly: corrupt pixel data throws.</summary>
public static class ImageDecoder
{
    private const int Unbounded = 10_000_000; // VIPS_MAX_COORD: no height constraint

    /// <summary>
    /// Whether the EXIF orientation tag is applied. Not for WebP: browsers ignore it there (Chrome
    /// draws WebP as stored) and RFC 9649 doesn't define it, so outputs follow what users already
    /// see (Handover decision). Other formats follow the tag, as browsers do.
    /// </summary>
    public static bool AppliesOrientation(InputFormat format) => format != InputFormat.WebP;

    public static Image DecodeToWidth(byte[] data, int width, DecodeStrategy strategy, Enums.FailOn failOn = Enums.FailOn.Error)
    {
        var rotate = AppliesOrientation(FormatSniffer.Detect(data));
        Image img = strategy switch
        {
            DecodeStrategy.Full => FullDecode(data, width, failOn, rotate),
            DecodeStrategy.ThumbnailLinear => Image.ThumbnailBuffer(data, width, height: Unbounded, size: Enums.Size.Down,
                noRotate: !rotate, linear: true, outputProfile: "srgb", failOn: failOn),
            DecodeStrategy.Thumbnail => Image.ThumbnailBuffer(data, width, height: Unbounded, size: Enums.Size.Down,
                noRotate: !rotate, linear: false, outputProfile: "srgb", failOn: failOn),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy)),
        };

        // Thumbnail output can still be 16-bit or grey; normalize is a no-op for 8-bit sRGB.
        // With noRotate the orientation tag survives, so normalize must not apply it either.
        using (img)
        {
            return ImageNormalizer.Normalize(img, rotate).CopyMemory();
        }
    }

    private static Image FullDecode(byte[] data, int width, Enums.FailOn failOn, bool rotate)
    {
        using var loaded = Image.NewFromBuffer(data, failOn: failOn);
        var normalized = ImageNormalizer.Normalize(loaded, rotate);
        return ImageNormalizer.ResizeToWidth(normalized, width);
    }
}
