using NetVips;
using PymPix.Core.Encoding;

namespace PymPix.Core.Tests;

public class VipsEncoderTests
{
    public static TheoryData<string> BuiltIn => new(EncoderCatalog.All().OfType<VipsEncoder>().Select(e => e.Name));

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Encodes_and_decodes_at_same_size(string name)
    {
        var encoder = EncoderCatalog.All().Single(e => e.Name == name);
        Assert.SkipWhen(encoder.UnavailableReason is not null, $"{name}: {encoder.UnavailableReason}");

        using var img = TestImages.Gradient();
        var bytes = encoder.Encode(img, 75);
        using var decoded = Image.NewFromBuffer(bytes);

        Assert.Equal(img.Width, decoded.Width);
        Assert.Equal(img.Height, decoded.Height);
    }

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Strips_metadata(string name)
    {
        var encoder = EncoderCatalog.All().Single(e => e.Name == name);
        Assert.SkipWhen(encoder.UnavailableReason is not null, $"{name}: {encoder.UnavailableReason}");

        using var img = TestImages.Gradient().Mutate(m => m.Set(GValue.GStrType, "exif-ifd0-Artist", "someone"));
        using var decoded = Image.NewFromBuffer(encoder.Encode(img, 75));

        Assert.DoesNotContain(decoded.GetFields(), f => f.StartsWith("exif-", StringComparison.Ordinal));
    }
}
