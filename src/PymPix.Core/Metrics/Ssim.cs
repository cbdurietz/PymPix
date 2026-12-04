using NetVips;

namespace PymPix.Core.Metrics;

/// <summary>
/// Classic single-scale SSIM (Wang et al. 2004) on luma, Gaussian window σ = 1.5,
/// computed with libvips operations. Built in, so a quality number exists even
/// when no external scorer is installed. Not the same as the dssim tool, which is
/// multi-scale in Lab; step 2 compares the metrics.
/// </summary>
public static class Ssim
{
    private const double C1 = 6.5025;   // (0.01 * 255)^2
    private const double C2 = 58.5225;  // (0.03 * 255)^2
    private const double Sigma = 1.5;

    public static double Compute(Image reference, Image distorted)
    {
        if (reference.Width != distorted.Width || reference.Height != distorted.Height)
        {
            throw new ArgumentException(
                $"Size mismatch: {reference.Width}x{reference.Height} vs {distorted.Width}x{distorted.Height}");
        }

        using var x = Luma(reference);
        using var y = Luma(distorted);

        var mx = Blur(x);
        var my = Blur(y);
        var mxx = mx * mx;
        var myy = my * my;
        var mxy = mx * my;

        var sxx = Blur(x * x) - mxx;
        var syy = Blur(y * y) - myy;
        var sxy = Blur(x * y) - mxy;

        var numerator = (mxy * 2 + C1) * (sxy * 2 + C2);
        var denominator = (mxx + myy + C1) * (sxx + syy + C2);

        return (numerator / denominator).Avg();
    }

    /// <summary>DSSIM in the usual 1/SSIM − 1 form; 0 = identical.</summary>
    public static double ToDssim(double ssim) => 1.0 / ssim - 1.0;

    private static Image Luma(Image img) =>
        img.Colourspace(Enums.Interpretation.Bw).Cast(Enums.BandFormat.Float).CopyMemory();

    private static Image Blur(Image img) =>
        img.Gaussblur(Sigma, precision: Enums.Precision.Float);
}
