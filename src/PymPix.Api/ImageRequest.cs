using System.Globalization;
using Microsoft.Extensions.Primitives;
using PymPix.Core;
using PymPix.Core.Encoding;

namespace PymPix.Api;

/// <summary>
/// Options from the query string: w and h (box), fit (auto, fit, fill, exact), crop (attention,
/// entropy, centre; for fill), fp (focal point x,y in 0–1; overrides crop), fmt (auto, jpeg, webp, png, avif),
/// q (fixed quality), target + metric (quality search), encoder (override, e.g. cwebp).
/// </summary>
public sealed record ImageRequest(
    int? Width,
    OutputFormat? Format,
    int? Quality,
    double? Target,
    string Metric,
    string? Encoder,
    int? Height = null,
    FitMode Fit = FitMode.Auto,
    CropMode Crop = CropMode.Attention,
    FocalPoint? Focus = null)
{
    public bool AutoFormat => Format is null;

    public ResizeSpec Resize => new(Width, Height, Fit, Crop, Focus);

    /// <summary>Normalized options, for cache keys and ETags.</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture,
        $"w={Width};h={Height};fit={Fit};crop={Crop};fp={Focus};fmt={Format?.ToString() ?? "auto"};q={Quality};t={Target};m={Metric};e={Encoder}");

    public static ImageRequest? Parse(IQueryCollection query, out string? error)
    {
        error = null;
        try
        {
            var width = Int(query["w"], 1, 16_384);
            var height = Int(query["h"], 1, 16_384);
            var quality = Int(query["q"], 1, 100);
            double? target = query["target"] is { Count: > 0 } t
                ? double.Parse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture)
                : null;
            var metric = query["metric"] is { Count: > 0 } m ? m.ToString().ToLowerInvariant() : "dssim";
            var encoder = query["encoder"] is { Count: > 0 } e ? e.ToString() : null;

            OutputFormat? format = query["fmt"].ToString().ToLowerInvariant() switch
            {
                "" or "auto" => null,
                "jpeg" or "jpg" => OutputFormat.Jpeg,
                "webp" => OutputFormat.WebP,
                "png" => OutputFormat.Png,
                "avif" => OutputFormat.Avif,
                var other => throw new FormatException($"unknown format '{other}'"),
            };

            var fit = query["fit"].ToString().ToLowerInvariant() switch
            {
                "" or "auto" => FitMode.Auto,
                "fit" or "contain" => FitMode.Fit,
                "fill" or "cover" => FitMode.Fill,
                "exact" => FitMode.Exact,
                var other => throw new FormatException($"unknown fit '{other}'"),
            };

            var crop = query["crop"].ToString().ToLowerInvariant() switch
            {
                "" or "attention" or "smart" => CropMode.Attention,
                "entropy" => CropMode.Entropy,
                "centre" or "center" => CropMode.Centre,
                var other => throw new FormatException($"unknown crop '{other}'"),
            };

            FocalPoint? focus = query["fp"] is { Count: > 0 } fp
                ? FocalPoint.TryParse(fp.ToString()) ?? throw new FormatException($"fp must be x,y with both in 0–1, not '{fp}'")
                : null;

            return new ImageRequest(width, format, quality, target, metric, encoder, height, fit, crop, focus);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            error = ex.Message;
            return null;
        }
    }

    private static int? Int(StringValues value, int min, int max)
    {
        if (value.Count == 0)
        {
            return null;
        }

        var n = int.Parse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture);
        return n < min || n > max ? throw new FormatException($"{n} is outside {min}–{max}") : n;
    }
}
