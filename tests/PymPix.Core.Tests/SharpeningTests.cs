using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Core.Tests;

public class SharpeningTests
{
    private static readonly SharpenSettings Default = new(0.5, 0, 3);

    /// <summary>
    /// Fine detail, as in a photo: noise with a slight blur. libvips sharpen with sigma 0.5 only acts on
    /// detail this fine; an edge blurred by 1.5 px or more is left unchanged.
    /// </summary>
    private static Image SoftEdge(int width = 400, int height = 200)
    {
        using var noise = Image.Gaussnoise(width, height, sigma: 40, mean: 128);
        using var rgb = noise.Bandjoin(noise.Rot180(), noise.FlipHor());
        return rgb.Gaussblur(0.6).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb);
    }

    private static double Gradient(Image img)
    {
        using var grey = img.Colourspace(Enums.Interpretation.Bw)[0];
        using var sobel = grey.Sobel();
        return sobel.Avg();   // mean: the maximum saturates on noise
    }

    private static double Diff(Image a, Image b)
    {
        using var d = (a.Cast(Enums.BandFormat.Int) - b.Cast(Enums.BandFormat.Int)).Abs();
        return d.Max();
    }

    [Fact]
    public void Adds_contrast_to_fine_detail_and_keeps_the_format()
    {
        using var soft = SoftEdge();
        using var sharp = Sharpening.Apply(soft, Default);
        Assert.True(Gradient(sharp) > Gradient(soft) * 1.05, $"gradient {Gradient(soft)} -> {Gradient(sharp)}");
        Assert.Equal((soft.Width, soft.Height, 3), (sharp.Width, sharp.Height, sharp.Bands));
        Assert.Equal(Enums.BandFormat.Uchar, sharp.Format);
        Assert.Equal(Enums.Interpretation.Srgb, sharp.Interpretation);
    }

    [Fact]
    public void Leaves_alpha_untouched()
    {
        using var soft = SoftEdge();
        using var alpha = (Image.Xyz(soft.Width, soft.Height)[0] * (255.0 / soft.Width)).Cast(Enums.BandFormat.Uchar);
        using var withAlpha = soft.Bandjoin(alpha);
        using var sharp = Sharpening.Apply(withAlpha, Default);
        Assert.Equal(4, sharp.Bands);
        using var outAlpha = sharp.ExtractBand(3);
        Assert.Equal(0, Diff(alpha, outAlpha));
    }

    [Fact]
    public void Off_changes_nothing()
    {
        using var soft = SoftEdge();
        using var same = Sharpening.Apply(soft, SharpenSettings.Off);
        Assert.Equal(0, Diff(soft, same));
    }

    [Theory]
    [InlineData(100, null, FitMode.Fit, true)]       // 4x shrink
    [InlineData(380, null, FitMode.Fit, false)]      // 1.05x: below the threshold
    [InlineData(null, null, FitMode.Auto, false)]    // original size
    [InlineData(100, 100, FitMode.Fill, true)]       // cover scale 0.5
    [InlineData(800, 800, FitMode.Fill, false)]      // small source: cropped, not scaled
    [InlineData(800, 400, FitMode.Exact, false)]     // upscaled
    public void Sharpens_only_after_a_real_shrink(int? w, int? h, FitMode fit, bool sharpened)
    {
        using var soft = SoftEdge();
        var data = soft.PngsaveBuffer();
        var spec = new ResizeSpec(w, h, fit);
        using var plain = ImageDecoder.Decode(data, spec);
        using var sharp = ImageDecoder.Decode(data, spec, sharpen: Default);
        Assert.Equal(sharpened, Diff(plain, sharp) > 0);
    }

    [Fact]
    public void Focal_crops_are_sharpened_too()
    {
        using var soft = SoftEdge();
        var data = soft.PngsaveBuffer();
        var spec = new ResizeSpec(100, 100, FitMode.Fill, Focus: new FocalPoint(0.5, 0.5));
        using var plain = ImageDecoder.Decode(data, spec);
        using var sharp = ImageDecoder.Decode(data, spec, sharpen: Default);
        Assert.True(Diff(plain, sharp) > 0);
    }

    [Fact]
    public void Settings_string_is_culture_independent()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("sv-SE");
            Assert.Equal("sharpen=0.5/0/3", Default.ToString());
            Assert.Equal("sharpen=off", SharpenSettings.Off.ToString());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }
}
