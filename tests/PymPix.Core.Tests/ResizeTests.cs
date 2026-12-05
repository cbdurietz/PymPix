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
