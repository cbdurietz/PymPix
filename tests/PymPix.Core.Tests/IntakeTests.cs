using System.Buffers.Binary;
using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Core.Tests;

/// <summary>LoaderPolicy changes global libvips state: keep these tests out of parallel runs.</summary>
[CollectionDefinition("LoaderPolicy", DisableParallelization = true)]
public class LoaderPolicyCollection;

public class FormatSnifferTests
{
    [Fact]
    public void Detects_formats_from_bytes()
    {
        using var img = TestImages.Gradient(32, 32);

        Assert.Equal(InputFormat.Jpeg, FormatSniffer.Detect(img.JpegsaveBuffer()));
        Assert.Equal(InputFormat.Png, FormatSniffer.Detect(img.PngsaveBuffer()));
        Assert.Equal(InputFormat.WebP, FormatSniffer.Detect(img.WebpsaveBuffer()));
        Assert.Equal(InputFormat.Gif, FormatSniffer.Detect(img.GifsaveBuffer()));
        Assert.Equal(InputFormat.Tiff, FormatSniffer.Detect(img.TiffsaveBuffer()));
        Assert.Equal(InputFormat.Heif, FormatSniffer.Detect(img.HeifsaveBuffer(compression: Enums.ForeignHeifCompression.Av1)));
    }

    [Fact]
    public void Recognises_but_does_not_confuse_other_formats()
    {
        Assert.Equal(InputFormat.Svg, FormatSniffer.Detect("<?xml version=\"1.0\"?><svg width=\"100000\" height=\"100000\"></svg>"u8));
        Assert.Equal(InputFormat.Other, FormatSniffer.Detect("%PDF-1.7 0000000000000"u8));
        Assert.Equal(InputFormat.Unknown, FormatSniffer.Detect("just some text here"u8));
        Assert.Equal(InputFormat.Unknown, FormatSniffer.Detect([0xFF, 0xD8]));
    }
}

public class CameraRawDetectorTests
{
    /// <summary>Little-endian TIFF with one IFD holding the given SHORT/LONG tags; optional bytes 8–9 marker.</summary>
    private static byte[] Tiff((ushort Tag, ushort Type, uint Value)[] tags, string? marker = null)
    {
        var ifdOffset = 16;
        var data = new byte[ifdOffset + 2 + tags.Length * 12 + 4];
        "II*\0"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)ifdOffset);
        if (marker is not null)
        {
            System.Text.Encoding.ASCII.GetBytes(marker).CopyTo(data, 8);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(ifdOffset), (ushort)tags.Length);
        for (var i = 0; i < tags.Length; i++)
        {
            var e = ifdOffset + 2 + i * 12;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e), tags[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e + 2), tags[i].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(e + 4), 1);
            if (tags[i].Type == 3)
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e + 8), (ushort)tags[i].Value);
            else
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(e + 8), tags[i].Value);
        }

        return data;
    }

    [Fact]
    public void Flags_canon_cr2_marker() =>
        Assert.True(CameraRawDetector.IsCameraRaw(Tiff([(0x0100, 3, 100)], marker: "CR\u0002\0"), out _));

    [Fact]
    public void Flags_dng() =>
        Assert.True(CameraRawDetector.IsCameraRaw(Tiff([(0x0100, 3, 100), (0xC612, 1, 0x01040000)]), out _));

    [Fact]
    public void Flags_thumbnail_ifd0_with_sub_ifds_like_nef() =>
        Assert.True(CameraRawDetector.IsCameraRaw(Tiff([(0x00FE, 4, 1), (0x010F, 2, 200), (0x014A, 4, 300)]), out _));

    [Fact]
    public void Flags_cfa_sensor_data_in_ifd0() =>
        Assert.True(CameraRawDetector.IsCameraRaw(Tiff([(0x0100, 3, 100), (0x0106, 3, 32803)]), out _));

    [Fact]
    public void Photoshop_tiff_with_maker_and_sub_ifds_is_not_raw() =>
        // Full-size IFD0 (NewSubfileType 0): the Canon-via-Photoshop and Motorola TIFFs in the conformance set.
        Assert.False(CameraRawDetector.IsCameraRaw(Tiff([(0x00FE, 4, 0), (0x010F, 2, 200), (0x014A, 4, 300)]), out _));

    [Fact]
    public void Flags_other_raw_magics()
    {
        Assert.True(CameraRawDetector.IsCameraRaw("IIRO\b\0\0\0........"u8, out var orf));
        Assert.Equal("Olympus ORF", orf);
        Assert.True(CameraRawDetector.IsCameraRaw("FUJIFILMCCD-RAW 0201"u8, out _));
        Assert.True(CameraRawDetector.IsCameraRaw("\0\0\0\u0018ftypcrx \0\0\0\u0001"u8, out _));
    }

    [Fact]
    public void Plain_tiffs_are_not_raw()
    {
        using var img = TestImages.Gradient(32, 32);
        Assert.False(CameraRawDetector.IsCameraRaw(img.TiffsaveBuffer(), out _));
        Assert.False(CameraRawDetector.IsCameraRaw(img.TiffsaveBuffer(bigtiff: false, compression: Enums.ForeignTiffCompression.Lzw, tile: true, pyramid: true), out _));
        // A scanner TIFF with a Make tag but no sub-IFDs is fine.
        Assert.False(CameraRawDetector.IsCameraRaw(Tiff([(0x0100, 3, 100), (0x010F, 2, 200)]), out _));
    }

    [Fact]
    public void Malformed_headers_do_not_throw()
    {
        Assert.False(CameraRawDetector.IsCameraRaw("II*\0\xff\xff\xff\x7f........"u8.ToArray(), out _));
        Assert.False(CameraRawDetector.IsCameraRaw("II*\0\x10\0\0\0\0\0\0\0\0\0\0\0\xff\xff"u8.ToArray(), out _));
    }
}

[Collection("LoaderPolicy")]
public class ImageIntakeTests : IDisposable
{
    public ImageIntakeTests() => LoaderPolicy.ApplyDefault();

    public void Dispose() => LoaderPolicy.Reset();

    [Fact]
    public void Accepts_a_normal_jpeg()
    {
        using var img = TestImages.Gradient(200, 100);

        var result = ImageIntake.Check(img.JpegsaveBuffer(), ImageLimits.Default);

        Assert.True(result.Accepted, result.Detail);
        Assert.Equal((200, 100, 1), (result.Width, result.Height, result.Frames));
    }

    [Fact]
    public void Rejects_oversized_files_before_parsing()
    {
        var result = ImageIntake.Check(new byte[2048], ImageLimits.Default with { MaxBytes = 1024 });

        Assert.Equal(IntakeError.TooLarge, result.Error);
    }

    [Fact]
    public void Rejects_too_many_pixels_from_the_header()
    {
        using var img = TestImages.Gradient(200, 100);

        var result = ImageIntake.Check(img.PngsaveBuffer(), ImageLimits.Default with { MaxPixels = 10_000 });

        Assert.Equal(IntakeError.TooManyPixels, result.Error);
    }

    [Fact]
    public void Rejects_too_many_frames()
    {
        // Frames must differ: the GIF writer merges identical consecutive frames.
        var frames = Enumerable.Range(0, 10)
            .Select(i => (Image.Black(20, 20, bands: 3) + i * 20).Cast(Enums.BandFormat.Uchar))
            .ToArray();
        using var strip = Image.Arrayjoin(frames, across: 1)
            .Mutate(m => m.Set(GValue.GIntType, "page-height", 20));
        var gif = strip.GifsaveBuffer();

        var result = ImageIntake.Check(gif, ImageLimits.Default with { MaxFrames = 5 });

        Assert.Equal(IntakeError.TooManyFrames, result.Error);
        Assert.Equal(10, result.Frames);
    }

    [Fact]
    public void Rejects_blocked_and_unknown_formats()
    {
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>"u8.ToArray();

        Assert.Equal(IntakeError.UnsupportedFormat, ImageIntake.Check(svg, ImageLimits.Default).Error);
        Assert.Equal(IntakeError.UnsupportedFormat, ImageIntake.Check("hello world, not an image"u8.ToArray(), ImageLimits.Default).Error);
    }

    [Fact]
    public void Blocked_loader_cannot_be_reached_even_directly()
    {
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>"u8.ToArray();

        Assert.ThrowsAny<VipsException>(() => Image.NewFromBuffer(svg));
    }

    [Fact]
    public void Reports_truncated_header_as_corrupt()
    {
        using var img = TestImages.Gradient(200, 100);
        var png = img.PngsaveBuffer();

        var result = ImageIntake.Check(png[..40], ImageLimits.Default);

        Assert.Equal(IntakeError.Corrupt, result.Error);
    }

    [Fact]
    public void Truncated_pixel_data_fails_at_decode_not_silently()
    {
        using var img = TestImages.Gradient(400, 300);
        var jpeg = img.JpegsaveBuffer(q: 90);
        var truncated = jpeg[..(jpeg.Length / 2)];

        Assert.True(ImageIntake.Check(truncated, ImageLimits.Default).Accepted);   // header is intact
        Assert.ThrowsAny<VipsException>(() => ImageDecoder.DecodeToWidth(truncated, 200, DecodeStrategy.Full));
    }

    [Theory]
    [InlineData(DecodeStrategy.Full)]
    [InlineData(DecodeStrategy.ThumbnailLinear)]
    [InlineData(DecodeStrategy.Thumbnail)]
    public void All_strategies_rotate_and_downscale(DecodeStrategy strategy)
    {
        using var source = TestImages.Gradient(400, 200);
        var jpeg = source.Mutate(m => m.Set(GValue.GIntType, "orientation", 6)).JpegsaveBuffer(q: 95, keep: Enums.ForeignKeep.All);

        using var result = ImageDecoder.DecodeToWidth(jpeg, 100, strategy);

        Assert.Equal(100, result.Width);    // rotated: 200x400 → 100x200
        Assert.Equal(200, result.Height);
        Assert.Equal(Enums.Interpretation.Srgb, result.Interpretation);
    }
}
