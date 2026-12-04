namespace PymPix.Core.Encoding;

public static class EncoderCatalog
{
    /// <summary>All known encoders, built-in first, then the external tool for the same format.</summary>
    public static IReadOnlyList<IImageEncoder> All() =>
    [
        new VipsJpegEncoder(),
        new MozjpegEncoder(),
        new VipsWebpEncoder(),
        new CwebpEncoder(),
        new VipsAvifEncoder(),
        new AvifencEncoder(),
        new VipsPngPaletteEncoder(),
        new PngquantOxipngEncoder(),
        new VipsWebpLosslessEncoder(),
        new VipsPngLosslessEncoder(),
        new OxipngEncoder(),
    ];

    /// <summary>The external tool each format is judged against in the benchmark summary.</summary>
    public static string BaselineFor(OutputFormat format) => format switch
    {
        OutputFormat.Jpeg => "mozjpeg",
        OutputFormat.WebP => "cwebp",
        OutputFormat.Avif => "avifenc",
        OutputFormat.Png => "pngquant+oxipng",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}
