using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Core.Tests;

public class ResizeTests
{
    private static byte[] Jpeg(int width, int height, int orientation = 1)
    {
        using var source = TestImages.Gradient(width, height);
        using var tagged = source.Mutate(m => m.Set(GValue.GIntType, "orientation", orientation));
        return tagged.JpegsaveBuffer(q: 95, keep: Enums.ForeignKeep.Exif);
    }

    private static (int, int) Size(byte[] data, ResizeSpec spec)
    {
        using var img = ImageDecoder.Decode(data, spec);
        return (img.Width, img.Height);
    }

    [Theory]
    [InlineData(100, 100, FitMode.Fit, 100, 50)]       // contain
    [InlineData(100, null, FitMode.Fit, 100, 50)]
    [InlineData(null, 50, FitMode.Fit, 100, 50)]
    [InlineData(100, 100, FitMode.Fill, 100, 100)]     // cover + crop
    [InlineData(100, 100, FitMode.Exact, 100, 100)]    // stretch
    [InlineData(100, 100, FitMode.Auto, 100, 100)]     // both sides: fill
    [InlineData(100, null, FitMode.Auto, 100, 50)]     // one side: fit
    [InlineData(null, null, FitMode.Auto, 400, 200)]   // original size
    public void Fits_the_box(int? w, int? h, FitMode fit, int expectedW, int expectedH) =>
        Assert.Equal((expectedW, expectedH), Size(Jpeg(400, 200), new ResizeSpec(w, h, fit)));

    [Theory]
    [InlineData(800, 800, FitMode.Fit, 400, 200)]
    [InlineData(800, 800, FitMode.Auto, 200, 200)]     // fill: box shrunk to fit, shape kept
    [InlineData(800, 800, FitMode.Fill, 200, 200)]
    [InlineData(1000, 250, FitMode.Fill, 400, 100)]
    [InlineData(300, 300, FitMode.Fill, 200, 200)]     // one side too big is enough
    public void Never_upscales_except_exact(int w, int h, FitMode fit, int expectedW, int expectedH) =>
        Assert.Equal((expectedW, expectedH), Size(Jpeg(400, 200), new ResizeSpec(w, h, fit)));

    [Fact]
    public void Small_source_fill_uses_upright_size() =>
        // Upright 200x400: an 800x800 box shrinks to 200x200, not 400x400.
        Assert.Equal((200, 200), Size(Jpeg(400, 200, orientation: 6), new ResizeSpec(800, 800, FitMode.Fill)));

    [Fact]
    public void Exact_upscales() =>
        Assert.Equal((800, 800), Size(Jpeg(400, 200), new ResizeSpec(800, 800, FitMode.Exact)));

    [Fact]
    public void Box_refers_to_the_upright_image()
    {
        // 400x200 stored, orientation 6: upright it is 200x400.
        Assert.Equal((50, 100), Size(Jpeg(400, 200, orientation: 6), new ResizeSpec(100, 100, FitMode.Fit)));
        Assert.Equal((100, 50), Size(Jpeg(400, 200, orientation: 6), new ResizeSpec(100, 50, FitMode.Fill)));
    }

    [Theory]
    [InlineData(CropMode.Attention, true)]
    [InlineData(CropMode.Entropy, true)]
    [InlineData(CropMode.Centre, false)]
    public void Smart_crop_finds_the_subject(CropMode crop, bool keepsSubject)
    {
        // Flat grey 400x200 with a saturated, detailed patch near the right edge.
        using var grey = Image.Black(400, 200, bands: 3) + 128;
        using var noise = Image.Gaussnoise(60, 60, sigma: 60, mean: 128);
        using var patch = noise.Bandjoin(noise * 0.3, noise * 0.3).Cast(Enums.BandFormat.Uchar);
        using var scene = grey.Cast(Enums.BandFormat.Uchar).Insert(patch, 320, 70).Copy(interpretation: Enums.Interpretation.Srgb);
        var data = scene.JpegsaveBuffer(q: 95);

        using var img = ImageDecoder.Decode(data, new ResizeSpec(100, 100, FitMode.Fill, crop));

        // Red minus green is about 0 for grey and high on the patch.
        using var redness = img[0].Cast(Enums.BandFormat.Int) - img[1].Cast(Enums.BandFormat.Int);
        Assert.Equal(keepsSubject, redness.Max() > 40);
    }

    /// <summary>400x200: left half red, right half blue.</summary>
    private static byte[] RedBlue(int orientation = 1)
    {
        using var red = Image.Black(200, 200, bands: 3).NewFromImage(220, 30, 30);
        using var blue = Image.Black(200, 200, bands: 3).NewFromImage(30, 30, 220);
        using var both = red.Join(blue, Enums.Direction.Horizontal).Copy(interpretation: Enums.Interpretation.Srgb);
        using var tagged = both.Mutate(m => m.Set(GValue.GIntType, "orientation", orientation));
        return tagged.JpegsaveBuffer(q: 95, keep: Enums.ForeignKeep.Exif);
    }

    /// <summary>Mean red minus mean blue: positive = red, negative = blue.</summary>
    private static double Redness(Image img) => img[0].Avg() - img[2].Avg();

    [Theory]
    [InlineData(0.1, 0.5, true)]
    [InlineData(0.9, 0.5, false)]
    [InlineData(0.0, 0.0, true)]     // clamped to the top-left corner
    [InlineData(1.0, 1.0, false)]    // clamped to the bottom-right corner
    public void Focal_point_decides_the_crop(double x, double y, bool red)
    {
        // Cover scale 0.5: 200x100, so a 100x100 window has 100 px of horizontal slack.
        using var img = ImageDecoder.Decode(RedBlue(), new ResizeSpec(100, 100, FitMode.Fill, Focus: new FocalPoint(x, y)));
        Assert.Equal((100, 100), (img.Width, img.Height));
        Assert.Equal(red, Redness(img) > 150);
        Assert.Equal(!red, Redness(img) < -150);
    }

    [Fact]
    public void Focal_point_overrides_the_crop_mode()
    {
        foreach (var crop in Enum.GetValues<CropMode>())
        {
            using var img = ImageDecoder.Decode(RedBlue(), new ResizeSpec(100, 100, FitMode.Fill, crop, new FocalPoint(0.9, 0.5)));
            Assert.True(Redness(img) < -150, crop.ToString());
        }
    }

    [Fact]
    public void Focal_point_refers_to_the_upright_image()
    {
        // Orientation 6 turns stored left (red) into upright top: 200x400, red above blue.
        using var top = ImageDecoder.Decode(RedBlue(orientation: 6), new ResizeSpec(100, 100, FitMode.Fill, Focus: new FocalPoint(0.5, 0.1)));
        using var bottom = ImageDecoder.Decode(RedBlue(orientation: 6), new ResizeSpec(100, 100, FitMode.Fill, Focus: new FocalPoint(0.5, 0.9)));
        Assert.True(Redness(top) > 150);
        Assert.True(Redness(bottom) < -150);
    }

    [Theory]
    [InlineData(800, 800, 200, 200)]   // source too small: box shrunk, shape kept
    [InlineData(100, 50, 100, 50)]     // same aspect as the source: no slack
    [InlineData(30, 200, 30, 200)]
    public void Focal_point_keeps_the_box_size(int w, int h, int expectedW, int expectedH)
    {
        using var img = ImageDecoder.Decode(RedBlue(), new ResizeSpec(w, h, FitMode.Fill, Focus: new FocalPoint(0.2, 0.7)));
        Assert.Equal((expectedW, expectedH), (img.Width, img.Height));
    }

    [Fact]
    public void Focal_point_is_ignored_by_fit() =>
        Assert.Equal((100, 50), Size(RedBlue(), new ResizeSpec(100, 100, FitMode.Fit, Focus: new FocalPoint(0.1, 0.1))));

    [Theory]
    [InlineData("0.25,0.75", 0.25, 0.75)]
    [InlineData(" 0 , 1 ", 0.0, 1.0)]
    [InlineData("0.12345,0.5", 0.123, 0.5)]    // rounded to the precision of the cache key
    public void Parses_focal_points(string text, double x, double y) =>
        Assert.Equal(new FocalPoint(x, y), FocalPoint.TryParse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.5")]
    [InlineData("0.5,0.5,0.5")]
    [InlineData("1.2,0.5")]
    [InlineData("-0.1,0.5")]
    [InlineData("a,b")]
    [InlineData("0,5;0,5")]
    public void Rejects_bad_focal_points(string? text) => Assert.Null(FocalPoint.TryParse(text));

    [Theory]
    [InlineData(100, 100, FitMode.Fill, null)]
    [InlineData(100, null, FitMode.Fill, "needs both")]
    [InlineData(null, 100, FitMode.Exact, "needs both")]
    [InlineData(100, null, FitMode.Auto, null)]
    [InlineData(10_000, 10_000, FitMode.Fit, "more than")]
    public void Validates(int? w, int? h, FitMode fit, string? error)
    {
        var result = new ResizeSpec(w, h, fit).Validate(40_000_000);
        if (error is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Contains(error, result);
        }
    }
}
