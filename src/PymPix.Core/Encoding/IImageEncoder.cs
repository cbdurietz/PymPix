using NetVips;

namespace PymPix.Core.Encoding;

public enum OutputFormat
{
    Jpeg,
    WebP,
    Avif,
    Png,
}

/// <summary>
/// Encodes a normalized image at a given quality (1–100). The quality scale is
/// encoder-specific; compare encoders at equal perceptual score, not equal quality.
/// </summary>
public interface IImageEncoder
{
    string Name { get; }

    OutputFormat Format { get; }

    /// <summary>Null when usable; otherwise why not (missing tool, libvips built without the codec).</summary>
    string? UnavailableReason { get; }

    /// <summary>True for lossless encoders: quality is ignored, so one encode per image is enough.</summary>
    bool IsLossless { get; }

    byte[] Encode(Image image, int quality);
}
