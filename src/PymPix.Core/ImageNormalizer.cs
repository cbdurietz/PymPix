using NetVips;

namespace PymPix.Core;

/// <summary>
/// Pipeline step 2: bring any decoded input into one canonical form
/// (upright, 8-bit sRGB, alpha kept) before resizing or encoding.
/// Metadata is not stripped here; encoders save with keep=None.
/// </summary>
public static class ImageNormalizer
{
    /// <param name="input">The decoded image.</param>
    /// <param name="applyOrientation">
    /// False leaves the pixels as stored, for formats whose EXIF orientation browsers ignore
    /// (see <see cref="Intake.ImageDecoder.AppliesOrientation"/>).
    /// </param>
    public static Image Normalize(Image input, bool applyOrientation = true)
    {
        // EXIF orientation first, so later crop coordinates refer to what the viewer sees.
        // Always a new image (Copy is lazy): callers dispose the input.
        var img = applyOrientation ? input.Autorot() : input.Copy();

        if (img.Interpretation == Enums.Interpretation.Cmyk || img.Contains("icc-profile-data"))
        {
            // Embedded profile wins; CMYK without one falls back to libvips' built-in CMYK profile.
            img = img.IccTransform("srgb", embedded: true, inputProfile: "cmyk", intent: Enums.Intent.Perceptual);
        }
        else if (img.Interpretation != Enums.Interpretation.Srgb)
        {
            img = img.Colourspace(Enums.Interpretation.Srgb);
        }

        if (img.Format != Enums.BandFormat.Uchar)
        {
            img = img.Cast(Enums.BandFormat.Uchar);
        }

        return img;
    }

    /// <summary>Downscale to <paramref name="width"/> in linear light; never upscales.</summary>
    /// <remarks>
    /// The height must be given explicitly: without it, libvips' thumbnail_image fits the image
    /// into a width × width square, so portrait images would come out narrower than asked.
    /// </remarks>
    public static Image ResizeToWidth(Image img, int width) =>
        img.Width <= width ? img : img.ThumbnailImage(width, height: 10_000_000, size: Enums.Size.Down, linear: true);

    /// <summary>
    /// Form used for quality metrics: alpha flattened onto white, 3-band 8-bit sRGB.
    /// Alpha differences are deliberately ignored by the metrics.
    /// </summary>
    public static Image ForMetric(Image img)
    {
        if (img.HasAlpha())
        {
            img = img.Flatten(background: [255, 255, 255]);
        }

        if (img.Bands < 3)
        {
            img = img.Colourspace(Enums.Interpretation.Srgb);
        }

        if (img.Format != Enums.BandFormat.Uchar)
        {
            img = img.Cast(Enums.BandFormat.Uchar);
        }

        return img;
    }
}
