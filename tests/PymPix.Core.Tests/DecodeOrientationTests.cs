using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Core.Tests;

/// <summary>EXIF orientation is applied for JPEG but not for WebP, whose tag browsers ignore.</summary>
public class DecodeOrientationTests
{
    private static byte[] Tagged(string format)
    {
        using var source = TestImages.Gradient(200, 100);
        using var tagged = source.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        return format == "jpeg"
            ? tagged.JpegsaveBuffer(q: 95, keep: Enums.ForeignKeep.Exif)
            : tagged.WebpsaveBuffer(q: 95, keep: Enums.ForeignKeep.Exif);
    }

    [Theory]
    [InlineData(DecodeStrategy.Full)]
    [InlineData(DecodeStrategy.ThumbnailLinear)]
    [InlineData(DecodeStrategy.Thumbnail)]
    public void Jpeg_follows_the_orientation_tag(DecodeStrategy strategy)
    {
        using var image = ImageDecoder.DecodeToWidth(Tagged("jpeg"), 200, strategy);
        Assert.Equal((100, 200), (image.Width, image.Height));   // orientation 6 = rotate 90°
    }

    [Theory]
    [InlineData(DecodeStrategy.Full)]
    [InlineData(DecodeStrategy.ThumbnailLinear)]
    [InlineData(DecodeStrategy.Thumbnail)]
    public void Webp_ignores_the_orientation_tag_as_browsers_do(DecodeStrategy strategy)
    {
        var webp = Tagged("webp");
        using (var header = Image.NewFromBuffer(webp))
        {
            Assert.Equal(6, (int)header.Get("orientation"));   // the tag is there; libvips would apply it
        }

        using var image = ImageDecoder.DecodeToWidth(webp, 200, strategy);
        Assert.Equal((200, 100), (image.Width, image.Height));
    }

    [Fact]
    public void Webp_pixels_stay_as_stored()
    {
        var webp = Tagged("webp");
        using var stored = Image.NewFromBuffer(webp);
        using var image = ImageDecoder.DecodeToWidth(webp, 200, DecodeStrategy.Full);
        using var diff = (stored.Cast(Enums.BandFormat.Int) - image.Cast(Enums.BandFormat.Int)).Abs();
        Assert.Equal(0, diff.Max());
    }

    [Theory]
    [InlineData(InputFormat.Jpeg, true)]
    [InlineData(InputFormat.Png, true)]
    [InlineData(InputFormat.Tiff, true)]
    [InlineData(InputFormat.WebP, false)]
    public void Orientation_policy(InputFormat format, bool applies) =>
        Assert.Equal(applies, ImageDecoder.AppliesOrientation(format));
}
