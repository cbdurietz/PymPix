using Microsoft.Extensions.Options;
using NetVips;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;

namespace PymPix.Api.Tests;

/// <summary>
/// "Never larger than the original": when re-encoding grows the file, the original is served,
/// but only if it carries no metadata, or (JPEG only) an EXIF block holding just the orientation.
/// </summary>
public class GuardrailTests
{
    private readonly ImagePipeline _pipeline;

    public GuardrailTests()
    {
        LoaderPolicy.ApplyDefault();
        _pipeline = new ImagePipeline(Options.Create(new ApiOptions()));
    }

    /// <summary>A noisy low-quality JPEG: re-encoding it at q100 is guaranteed to be larger.</summary>
    private static byte[] SmallJpeg(Func<Image, byte[]> save)
    {
        using var noise = Image.Gaussnoise(300, 200, mean: 128, sigma: 40);
        using var rgb = noise.Bandjoin(noise.Rot180(), noise.FlipHor()).Cast(Enums.BandFormat.Uchar)
            .Copy(interpretation: Enums.Interpretation.Srgb);
        return save(rgb);
    }

    private static byte[] Plain(Image img) => img.JpegsaveBuffer(q: 30, keep: Enums.ForeignKeep.None);

    // Same format, fixed q100, no resize: the encode is larger than the input.
    private PipelineOutput Run(byte[] input) =>
        _pipeline.Process(input, new ImageRequest(null, OutputFormat.Jpeg, 100, null, "dssim", null), "image/jpeg");

    [Fact]
    public void Serves_an_original_without_metadata()
    {
        var input = SmallJpeg(Plain);
        var output = Run(input);

        Assert.Equal("larger", output.Passthrough);
        Assert.Same(input, output.Bytes);
    }

    [Fact]
    public void Serves_an_original_with_orientation_only_exif_and_reports_rotated_size()
    {
        var input = OrientationExif.Insert(SmallJpeg(Plain), 6);
        var output = Run(input);

        Assert.Equal("larger", output.Passthrough);
        Assert.Same(input, output.Bytes);
        Assert.Equal((200, 300), (output.Width, output.Height));   // as displayed, after the tag is applied
    }

    [Fact]
    public void Re_encodes_an_original_with_full_exif()
    {
        var input = SmallJpeg(img =>
        {
            using var tagged = img.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
            return tagged.JpegsaveBuffer(q: 30, keep: Enums.ForeignKeep.Exif);
        });
        var output = Run(input);

        Assert.Null(output.Passthrough);
        using var served = Image.NewFromBuffer(output.Bytes);
        Assert.DoesNotContain("exif-data", served.GetFields());
        Assert.Equal((200, 300), (served.Width, served.Height));    // rotated by the pipeline instead
    }

    [Fact]
    public void Re_encodes_an_original_with_orientation_exif_plus_xmp()
    {
        var input = OrientationExif.Insert(SmallJpeg(img =>
        {
            using var withXmp = img.Mutate(m => m.Set(GValue.BlobType, "xmp-data",
                "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta>"u8.ToArray()));
            return withXmp.JpegsaveBuffer(q: 30, keep: Enums.ForeignKeep.Xmp);
        }), 6);
        using (var check = Image.NewFromBuffer(input))
        {
            Assert.Contains("xmp-data", check.GetFields());         // the test input really has both
        }

        Assert.Null(Run(input).Passthrough);
    }
}
