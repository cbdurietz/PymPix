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

/// <summary>The requested output box. Null sides are unconstrained; nothing but <see cref="FitMode.Exact"/> upscales.</summary>
public sealed record ResizeSpec(int? Width, int? Height, FitMode Fit = FitMode.Auto, CropMode Crop = CropMode.Attention)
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
