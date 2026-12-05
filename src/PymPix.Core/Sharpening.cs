using NetVips;

namespace PymPix.Core;

/// <summary>
/// libvips <c>sharpen</c> parameters. It sharpens lightness only: <see cref="Sigma"/> is the size of
/// the blur it subtracts, <see cref="M1"/> the slope in flat areas (0 leaves smooth areas and noise
/// alone), <see cref="M2"/> the slope on edges. Overshoot is capped at 10 levels brighter, 20 darker.
/// </summary>
public sealed record SharpenSettings(double Sigma, double M1, double M2)
{
    public static SharpenSettings Off { get; } = new(0, 0, 0);

    public bool Enabled => Sigma > 0 && (M1 > 0 || M2 > 0);

    /// <summary>Culture-independent, for cache keys: "sharpen=0.5/0/3" or "sharpen=off".</summary>
    public override string ToString() => Enabled
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"sharpen={Sigma}/{M1}/{M2}")
        : "sharpen=off";
}

/// <summary>Light sharpening after a downscale, to restore the crispness resampling takes away.</summary>
public static class Sharpening
{
    /// <summary>Returns a sharpened 8-bit sRGB copy; alpha is passed through untouched.</summary>
    public static Image Apply(Image img, SharpenSettings settings)
    {
        if (!settings.Enabled)
        {
            return img.Copy();
        }

        using var colour = img.HasAlpha() ? img.ExtractBand(0, n: img.Bands - 1) : img.Copy();
        using var sharp = colour.Sharpen(sigma: settings.Sigma, m1: settings.M1, m2: settings.M2);
        using var srgb = sharp.Interpretation == Enums.Interpretation.Srgb ? sharp.Copy() : sharp.Colourspace(Enums.Interpretation.Srgb);
        using var u8 = srgb.Format == Enums.BandFormat.Uchar ? srgb.Copy() : srgb.Cast(Enums.BandFormat.Uchar);
        if (!img.HasAlpha())
        {
            return u8.Copy();
        }

        using var alpha = img.ExtractBand(img.Bands - 1);
        return u8.Bandjoin(alpha);
    }
}
