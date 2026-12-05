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

    public static Image DecodeToWidth(byte[] data, int width, DecodeStrategy strategy, Enums.FailOn failOn = Enums.FailOn.Error)
    {
        Image img = strategy switch
        {
            DecodeStrategy.Full => FullDecode(data, width, failOn),
            DecodeStrategy.ThumbnailLinear => Image.ThumbnailBuffer(data, width, height: Unbounded, size: Enums.Size.Down,
                linear: true, outputProfile: "srgb", failOn: failOn),
            DecodeStrategy.Thumbnail => Image.ThumbnailBuffer(data, width, height: Unbounded, size: Enums.Size.Down,
                linear: false, outputProfile: "srgb", failOn: failOn),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy)),
        };

        // Thumbnail output can still be 16-bit or grey; normalize is a no-op for 8-bit sRGB.
        using (img)
        {
            return ImageNormalizer.Normalize(img).CopyMemory();
        }
    }

    private static Image FullDecode(byte[] data, int width, Enums.FailOn failOn)
    {
        using var loaded = Image.NewFromBuffer(data, failOn: failOn);
        var normalized = ImageNormalizer.Normalize(loaded);
        return ImageNormalizer.ResizeToWidth(normalized, width);
    }
}
