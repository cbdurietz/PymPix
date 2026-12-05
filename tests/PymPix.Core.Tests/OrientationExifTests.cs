using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Core.Tests;

public class OrientationExifTests
{
    private static byte[] PlainJpeg(int width = 48, int height = 32)
    {
        using var img = TestImages.Gradient(width, height);
        return img.JpegsaveBuffer(q: 90, keep: Enums.ForeignKeep.None);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Libvips_reads_the_orientation_and_nothing_else(int orientation)
    {
        var tagged = OrientationExif.Insert(PlainJpeg(), orientation);

        using var img = Image.NewFromBuffer(tagged);
        Assert.Equal(orientation, (int)img.Get("orientation"));
        Assert.DoesNotContain("xmp-data", img.GetFields());

        // libvips' exif-* fields include defaults its EXIF parser fills in, so check the raw block:
        // "Exif\0\0", big-endian TIFF header, one IFD0 entry (Orientation, SHORT, 1), no next IFD.
        byte[] expected =
        [
            .. "Exif\0\0"u8, .. "MM"u8, 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0,
        ];
        Assert.Equal(expected, (byte[])img.Get("exif-data"));
    }

    [Fact]
    public void Autorotate_applies_it()
    {
        var plain = PlainJpeg(48, 32);
        using var img = Image.NewFromBuffer(OrientationExif.Insert(plain, 6));
        using var rotated = img.Autorot();
        using var expected = Image.NewFromBuffer(plain).Rot90();

        Assert.Equal((32, 48), (rotated.Width, rotated.Height));
        Assert.Equal(0, (rotated - expected).Abs().Max());
    }

    /// <summary>libvips writes no JFIF segment with keep: None; jpegtran does. Add a standard one.</summary>
    private static byte[] WithJfif(byte[] jpeg) =>
        [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0, .. jpeg[2..]];

    [Fact]
    public void Adds_36_bytes_after_the_JFIF_segment_and_leaves_the_rest_untouched()
    {
        var plain = WithJfif(PlainJpeg());
        var app0End = 4 + 16;

        var tagged = OrientationExif.Insert(plain, 6);

        Assert.Equal(plain.Length + 36, tagged.Length);
        Assert.Equal(plain[..app0End], tagged[..app0End]);
        Assert.Equal(new byte[] { 0xFF, 0xE1 }, tagged[app0End..(app0End + 2)]);
        Assert.Equal(plain[app0End..], tagged[(app0End + 36)..]);
    }

    [Fact]
    public void Goes_right_after_SOI_without_JFIF()
    {
        var noJfif = PlainJpeg();
        Assert.NotEqual((byte)0xE0, noJfif[3]);

        var tagged = OrientationExif.Insert(noJfif, 8);

        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xE1 }, tagged[..4]);
        using var img = Image.NewFromBuffer(tagged);
        Assert.Equal(8, (int)img.Get("orientation"));
    }

    [Fact]
    public void Orientation_1_returns_the_input()
    {
        var plain = PlainJpeg();
        Assert.Same(plain, OrientationExif.Insert(plain, 1));
    }

    [Fact]
    public void Rejects_bad_input()
    {
        var plain = PlainJpeg();
        Assert.Throws<ArgumentOutOfRangeException>(() => OrientationExif.Insert(plain, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrientationExif.Insert(plain, 9));
        Assert.Throws<ArgumentException>(() => OrientationExif.Insert([0x89, 0x50, 0x4E, 0x47], 6));

        var withExif = OrientationExif.Insert(plain, 6);
        Assert.Throws<ArgumentException>(() => OrientationExif.Insert(withExif, 3));
    }
}
