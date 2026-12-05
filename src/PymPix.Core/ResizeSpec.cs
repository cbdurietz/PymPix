using NetVips;

namespace PymPix.Core;

/// <summary>How the image is fitted to the requested box.</summary>
public enum FitMode
{
    /// <summary><see cref="Fill"/> when both width and height are given, otherwise <see cref="Fit"/>.</summary>
    Auto,

    /// <summary>Contain: scale to fit inside the box, keeping the aspect ratio. Either side may be omitted.</summary>
    Fit,

    /// <summary>Cover: scale to cover the box, then crop the overflow (see <see cref="CropMode"/>). Needs both sides.</summary>
    Fill,

    /// <summary>Stretch to exactly the box, ignoring the aspect ratio; the only mode that may upscale. Needs both sides.</summary>
    Exact,
}

/// <summary>Which part of the image <see cref="FitMode.Fill"/> keeps.</summary>
public enum CropMode
{
    /// <summary>libvips attention: skin tones, saturated colour and edges (the default).</summary>
    Attention,

    /// <summary>libvips entropy: the busiest part of the image.</summary>
    Entropy,

    Centre,
}

/// <summary>
/// The point a <see cref="FitMode.Fill"/> crop is centred on, as fractions (0–1) of the upright
/// image's width and height. Set per image by an editor; the crop is clamped to the image edges.
/// </summary>
public readonly record struct FocalPoint(double X, double Y)
{
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{X:0.###},{Y:0.###}");

    /// <summary>Parses "x,y" with both in 0–1; null for anything else.</summary>
    public static FocalPoint? TryParse(string? text)
    {
        var parts = text?.Split(',', StringSplitOptions.TrimEntries);
        if (parts is not { Length: 2 }
            || !double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
            || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
            || x is < 0 or > 1 || y is < 0 or > 1)
        {
            return null;
        }

        // Rounded to what the cache key shows, so equal keys always mean equal crops.
        return new FocalPoint(Math.Round(x, 3), Math.Round(y, 3));
    }
}

/// <summary>
/// The requested output box. Null sides are unconstrained; nothing but <see cref="FitMode.Exact"/> upscales.
/// A <see cref="Focus"/> point, when set, decides a <see cref="FitMode.Fill"/> crop instead of <see cref="Crop"/>.
/// </summary>
public sealed record ResizeSpec(int? Width, int? Height, FitMode Fit = FitMode.Auto, CropMode Crop = CropMode.Attention, FocalPoint? Focus = null)
{
    public static ResizeSpec Original { get; } = new(null, null);

    /// <summary><see cref="FitMode.Auto"/> resolved against the given sides.</summary>
    public FitMode EffectiveFit => Fit switch
    {
        FitMode.Auto => Width is not null && Height is not null ? FitMode.Fill : FitMode.Fit,
        _ => Fit,
    };

    /// <summary>Null when valid; otherwise why not.</summary>
    public string? Validate(long maxPixels)
    {
        if (Fit is FitMode.Fill or FitMode.Exact && (Width is null || Height is null))
        {
            return $"fit={Fit.ToString().ToLowerInvariant()} needs both w and h";
        }

        if (Width is { } w && Height is { } h && (long)w * h > maxPixels)
        {
            return $"{w}x{h} is more than {maxPixels:N0} pixels";
        }

        return null;
    }

    internal Enums.Interesting Interesting => Crop switch
    {
        CropMode.Entropy => Enums.Interesting.Entropy,
        CropMode.Centre => Enums.Interesting.Centre,
        _ => Enums.Interesting.Attention,
    };
}
