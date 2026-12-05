using NetVips;

namespace PymPix.Core.Encoding;

/// <summary>
/// Encoders built into libvips (via NetVips.Native). Each one probes itself once,
/// because the bundled libvips may lack a codec (e.g. AV1 encoding).
/// </summary>
public abstract class VipsEncoder : IImageEncoder
{
    private readonly Lazy<string?> _unavailable;

    protected VipsEncoder()
    {
        _unavailable = new Lazy<string?>(Probe);
    }

    public abstract string Name { get; }

    public abstract OutputFormat Format { get; }

    public string? UnavailableReason => _unavailable.Value;

    public virtual bool IsLossless => false;

    public byte[] Encode(Image image, int quality) => EncodeCore(image, quality);

    protected abstract byte[] EncodeCore(Image image, int quality);

    private string? Probe()
    {
        try
        {
            using var probe = Image.Black(16, 16, bands: 3);
            EncodeCore(probe, 75);
            return null;
        }
        catch (VipsException ex)
        {
            return $"libvips: {ex.Message.Split('\n')[0]}";
        }
    }

    protected static Image WithoutAlpha(Image image) =>
        image.HasAlpha() ? image.Flatten(background: [255, 255, 255]) : image;
}

/// <summary>JPEG via libvips' libjpeg, which is mozjpeg in NetVips.Native: trellis, optimized scans, quant table 3.</summary>
public sealed class VipsJpegEncoder : VipsEncoder
{
    public override string Name => "vips-jpeg";

    public override OutputFormat Format => OutputFormat.Jpeg;

    protected override byte[] EncodeCore(Image image, int quality) =>
        WithoutAlpha(image).JpegsaveBuffer(
            q: quality,
            optimizeCoding: true,
            interlace: true,
            trellisQuant: true,
            overshootDeringing: true,
            optimizeScans: true,
            quantTable: 3,
            subsampleMode: Enums.ForeignSubsample.On,
            keep: Enums.ForeignKeep.None);
}

/// <summary>Lossy WebP via libwebp, effort 6, sharp YUV (smart_subsample).</summary>
public sealed class VipsWebpEncoder : VipsEncoder
{
    public override string Name => "vips-webp";

    public override OutputFormat Format => OutputFormat.WebP;

    protected override byte[] EncodeCore(Image image, int quality) =>
        image.WebpsaveBuffer(
            q: quality,
            effort: 6,
            smartSubsample: true,
            keep: Enums.ForeignKeep.None);
}

/// <summary>AVIF via libheif + AV1 encoder, effort 4 (aom speed 5), 4:2:0.</summary>
public sealed class VipsAvifEncoder : VipsEncoder
{
    public override string Name => "vips-avif";

    public override OutputFormat Format => OutputFormat.Avif;

    protected override byte[] EncodeCore(Image image, int quality) =>
        image.HeifsaveBuffer(
            q: quality,
            compression: Enums.ForeignHeifCompression.Av1,
            effort: 4,
            subsampleMode: Enums.ForeignSubsample.On,
            keep: Enums.ForeignKeep.None);
}

/// <summary>Lossless WebP, effort 6. Often the smallest option for flat graphics and screenshots.</summary>
public sealed class VipsWebpLosslessEncoder : VipsEncoder
{
    public override string Name => "vips-webp-lossless";

    public override OutputFormat Format => OutputFormat.WebP;

    public override bool IsLossless => true;

    protected override byte[] EncodeCore(Image image, int quality) =>
        image.WebpsaveBuffer(lossless: true, effort: 6, keep: Enums.ForeignKeep.None);
}

/// <summary>Truecolour lossless PNG, zlib level 9 with adaptive filtering.</summary>
public sealed class VipsPngLosslessEncoder : VipsEncoder
{
    public override string Name => "vips-png";

    public override OutputFormat Format => OutputFormat.Png;

    public override bool IsLossless => true;

    protected override byte[] EncodeCore(Image image, int quality) =>
        image.PngsaveBuffer(compression: 9, filter: Enums.ForeignPngFilter.All, keep: Enums.ForeignKeep.None);
}

/// <summary>Palette PNG via libvips' built-in quantizer (libimagequant or quantizr), max zlib compression.</summary>
public sealed class VipsPngPaletteEncoder : VipsEncoder
{
    public override string Name => "vips-png8";

    public override OutputFormat Format => OutputFormat.Png;

    protected override byte[] EncodeCore(Image image, int quality) =>
        image.PngsaveBuffer(
            compression: 9,
            palette: true,
            q: quality,
            // Quantisation effort: 7 (libvips' default) matched 10 in bytes and score at about half the time
            // (FINDINGS, palette PNG effort); 1–5 gave worse quality and larger files.
            effort: 7,
            keep: Enums.ForeignKeep.None);
}
