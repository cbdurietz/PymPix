using NetVips;

namespace PymPix.Core.Tests;

public class NormalizerTests
{
    [Fact]
    public void Applies_exif_orientation_and_removes_the_tag()
    {
        using var source = TestImages.Gradient(200, 100);
        var buffer = source.Mutate(m => m.Set(GValue.GIntType, "orientation", 6))
            .JpegsaveBuffer(q: 95, keep: Enums.ForeignKeep.All);

        using var loaded = Image.NewFromBuffer(buffer);
        using var normalized = ImageNormalizer.Normalize(loaded);

        Assert.Equal(100, normalized.Width);   // orientation 6 = rotate 90°: 200x100 becomes 100x200
        Assert.Equal(200, normalized.Height);
        Assert.True(normalized.GetTypeOf("orientation") == 0 || (int)normalized.Get("orientation") == 1);
    }

    [Fact]
    public void Converts_cmyk_to_srgb()
    {
        using var source = TestImages.Gradient();
        using var cmyk = source.IccTransform("cmyk", inputProfile: "srgb");
        Assert.Equal(Enums.Interpretation.Cmyk, cmyk.Interpretation);

        using var normalized = ImageNormalizer.Normalize(cmyk);

        Assert.Equal(Enums.Interpretation.Srgb, normalized.Interpretation);
        Assert.Equal(3, normalized.Bands);
        Assert.Equal(Enums.BandFormat.Uchar, normalized.Format);
    }

    [Fact]
    public void Converts_16_bit_grey_to_8_bit_srgb()
    {
        using var grey16 = (Image.Xyz(64, 64)[0] * 1000).Cast(Enums.BandFormat.Ushort)
            .Copy(interpretation: Enums.Interpretation.Grey16);

        using var normalized = ImageNormalizer.Normalize(grey16);

        Assert.Equal(Enums.Interpretation.Srgb, normalized.Interpretation);
        Assert.Equal(Enums.BandFormat.Uchar, normalized.Format);
    }

    [Fact]
    public void Resize_never_upscales()
    {
        using var source = TestImages.Gradient(100, 50);

        Assert.Equal(100, ImageNormalizer.ResizeToWidth(source, 400).Width);
        Assert.Equal(40, ImageNormalizer.ResizeToWidth(source, 40).Width);
    }

    [Fact]
    public void Resize_targets_width_for_portrait_images()
    {
        using var portrait = TestImages.Gradient(100, 300);

        using var resized = ImageNormalizer.ResizeToWidth(portrait, 50);

        Assert.Equal(50, resized.Width);
        Assert.Equal(150, resized.Height);
    }
}
