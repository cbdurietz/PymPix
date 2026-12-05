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
    /// see (design decision). Other formats follow the tag, as browsers do.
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

    /// <summary>
    /// The request path: one gamma-space <c>thumbnail</c> call (shrink-on-load) that also fits or
    /// crops to the box, so smart crop runs on the already shrunk image. Orientation is applied
    /// first (see <see cref="AppliesOrientation"/>), so the box and any focal point refer to the
    /// upright image. With a focal point, thumbnail only scales to cover the box and the window
    /// is cut around the point. <paramref name="sharpen"/> is applied only when the image was
    /// shrunk by at least <see cref="SharpenMinShrink"/>.
    /// </summary>
    public static Image Decode(byte[] data, ResizeSpec spec, Enums.FailOn failOn = Enums.FailOn.Error, SharpenSettings? sharpen = null)
    {
        var rotate = AppliesOrientation(FormatSniffer.Detect(data));
        var fit = spec.EffectiveFit;
        var (width, height) = (spec.Width ?? Unbounded, spec.Height ?? Unbounded);

        int srcW, srcH;
        using (var header = Image.NewFromBuffer(data, access: Enums.Access.Sequential, failOn: failOn))
        {
            var swap = rotate && header.Contains("orientation") && (int)header.Get("orientation") is >= 5 and <= 8;
            (srcW, srcH) = swap ? (header.Height, header.Width) : (header.Width, header.Height);
        }

        var (thumbW, thumbH) = (width, height);
        if (fit == FitMode.Fill)
        {
            // Cover keeps the box's shape even when the source is smaller than the box: shrink the
            // box proportionally until it fits, instead of upscaling or returning the wrong shape.
            var shrinkBox = Math.Min(1.0, Math.Min((double)srcW / width, (double)srcH / height));
            (width, height) = (Math.Max(1, (int)Math.Round(width * shrinkBox)), Math.Max(1, (int)Math.Round(height * shrinkBox)));
            (thumbW, thumbH) = (width, height);

            if (spec.Focus is not null)
            {
                // Scale so the binding side matches the box and the other overflows.
                var sourceWider = (long)srcW * height > (long)srcH * width;
                (thumbW, thumbH) = sourceWider ? (Unbounded, height) : (width, Unbounded);
            }
        }

        using var img = Image.ThumbnailBuffer(data,
            width: thumbW,
            height: thumbH,
            size: fit == FitMode.Exact ? Enums.Size.Force : Enums.Size.Down,
            crop: fit == FitMode.Fill && spec.Focus is null ? spec.Interesting : Enums.Interesting.None,
            noRotate: !rotate,
            linear: false,
            outputProfile: "srgb",
            failOn: failOn);
        using var normalized = ImageNormalizer.Normalize(img, rotate);

        // How much the pixels were scaled: for fill, the cover scale (the crop itself doesn't scale);
        // otherwise the larger of the two axis scales, so exact only counts as a shrink on both axes.
        var scale = fit == FitMode.Fill
            ? Math.Max((double)width / srcW, (double)height / srcH)
            : Math.Max((double)normalized.Width / srcW, (double)normalized.Height / srcH);

        Image result;
        if (fit == FitMode.Fill && spec.Focus is { } focus)
        {
            var (w, h) = (Math.Min(width, normalized.Width), Math.Min(height, normalized.Height));
            var left = Math.Clamp((int)Math.Round(focus.X * normalized.Width - w / 2.0), 0, normalized.Width - w);
            var top = Math.Clamp((int)Math.Round(focus.Y * normalized.Height - h / 2.0), 0, normalized.Height - h);
            result = normalized.Crop(left, top, w, h);
        }
        else
        {
            result = normalized.Copy();
        }

        using (result)
        {
            if (sharpen is { Enabled: true } && scale <= 1 / SharpenMinShrink)
            {
                using var sharpened = Sharpening.Apply(result, sharpen);
                return sharpened.CopyMemory();
            }

            return result.CopyMemory();
        }
    }

    /// <summary>
    /// Sharpen only when the image was shrunk at least this much (linear). Below it, sharpening
    /// mostly re-sharpens an original that resampling barely softened. A guess, not measured.
    /// </summary>
    public const double SharpenMinShrink = 1.2;

    private static Image FullDecode(byte[] data, int width, Enums.FailOn failOn, bool rotate)
    {
        using var loaded = Image.NewFromBuffer(data, failOn: failOn);
        var normalized = ImageNormalizer.Normalize(loaded, rotate);
        return ImageNormalizer.ResizeToWidth(normalized, width);
    }
}
