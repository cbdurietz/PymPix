using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Core.Tests;

public class OrientationExifReaderTests
{
    // "Exif\0\0" + TIFF header + IFD0 with the given entries + next-IFD offset.
    private static byte[] Block(bool bigEndian, (ushort Tag, ushort Value)[] entries, uint nextIfd = 0)
    {
        var tiff = new List<byte>();
        void U16(ushort v) => tiff.AddRange(bigEndian ? [(byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8)]);
        void U32(uint v) => tiff.AddRange(bigEndian
            ? [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]
            : [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)]);

        tiff.AddRange(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
        U16(42);
        U32(8);
        U16((ushort)entries.Length);
        foreach (var (tag, value) in entries)
        {
            U16(tag);
            U16(3);
            U32(1);
            U16(value);
            U16(0);
        }

        U32(nextIfd);
        return [.. "Exif\0\0"u8, .. tiff];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Accepts_a_single_orientation_entry_in_either_byte_order(bool bigEndian) =>
        Assert.True(OrientationExif.IsOrientationOnly(Block(bigEndian, [(0x0112, 6)])));

    [Fact]
    public void Accepts_what_Insert_writes()
    {
        using var img = TestImages.Gradient(32, 32);
        var tagged = OrientationExif.Insert(img.JpegsaveBuffer(keep: Enums.ForeignKeep.None), 6);
        using var loaded = Image.NewFromBuffer(tagged);
        Assert.True(OrientationExif.IsOrientationOnly((byte[])loaded.Get("exif-data")));
    }

    [Fact]
    public void Rejects_a_second_entry() =>
        Assert.False(OrientationExif.IsOrientationOnly(Block(true, [(0x0112, 6), (0x010F, 1)])));   // + Make

    [Fact]
    public void Rejects_another_single_tag() =>
        Assert.False(OrientationExif.IsOrientationOnly(Block(true, [(0x8825, 1)])));                // GPS IFD pointer

    [Fact]
    public void Rejects_a_following_IFD() =>
        Assert.False(OrientationExif.IsOrientationOnly(Block(false, [(0x0112, 6)], nextIfd: 26)));  // thumbnail IFD1

    [Fact]
    public void Rejects_what_libvips_writes_for_a_full_block()
    {
        using var img = TestImages.Gradient(32, 32);
        using var tagged = img.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        using var loaded = Image.NewFromBuffer(tagged.JpegsaveBuffer(keep: Enums.ForeignKeep.Exif));
        Assert.False(OrientationExif.IsOrientationOnly((byte[])loaded.Get("exif-data")));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 })]
    [InlineData(new byte[] { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 200 })]   // IFD0 offset past the end
    [InlineData(new byte[] { (byte)'X', (byte)'X', 0, 42, 0, 0, 0, 8 })]     // no byte-order mark
    public void Rejects_what_it_cannot_parse(byte[] exif) =>
        Assert.False(OrientationExif.IsOrientationOnly(exif));
}
