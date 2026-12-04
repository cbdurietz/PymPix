using NetVips;
using PymPix.Core.Metrics;

namespace PymPix.Core.Tests;

public class SsimTests
{
    [Fact]
    public void Identical_images_score_one()
    {
        using var img = TestImages.Gradient();

        Assert.Equal(1.0, Ssim.Compute(img, img), precision: 6);
    }

    [Fact]
    public void Lower_jpeg_quality_scores_lower()
    {
        using var img = TestImages.Gradient();
        using var q90 = Image.NewFromBuffer(img.JpegsaveBuffer(q: 90));
        using var q20 = Image.NewFromBuffer(img.JpegsaveBuffer(q: 20));

        var s90 = Ssim.Compute(img, q90);
        var s20 = Ssim.Compute(img, q20);

        Assert.InRange(s90, 0.9, 1.0);
        Assert.True(s20 < s90, $"q20 {s20} should score below q90 {s90}");
    }

    [Fact]
    public void Size_mismatch_throws()
    {
        using var a = TestImages.Gradient(64, 64);
        using var b = TestImages.Gradient(32, 32);

        Assert.Throws<ArgumentException>(() => Ssim.Compute(a, b));
    }
}
