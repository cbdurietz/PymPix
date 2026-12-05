using NetVips;
using PymPix.Core.Encoding;
using PymPix.Core.Search;

namespace PymPix.Core.Tests;

public class QualitySearchTests
{
    /// <summary>Fake encoder: the "file" is q bytes long, and its first byte carries q for the fake scorer.</summary>
    private sealed class FakeEncoder : IImageEncoder
    {
        public string Name => "fake";
        public OutputFormat Format => OutputFormat.Jpeg;
        public string? UnavailableReason => null;
        public bool IsLossless => false;
        public List<int> Calls { get; } = [];

        public byte[] Encode(Image image, int quality)
        {
            Calls.Add(quality);
            var bytes = new byte[quality];
            bytes[0] = (byte)quality;
            return bytes;
        }
    }

    private static readonly Image Dummy = Image.Black(1, 1);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Finds_lowest_passing_quality_within_tolerance(int tolerance)
    {
        var encoder = new FakeEncoder();

        var result = QualitySearch.Bisect(encoder, Dummy, b => b[0], s => s >= 71, 40, 95, tolerance);

        Assert.True(result.Reached);
        Assert.InRange(result.Quality, 71, 71 + tolerance);
        Assert.Equal(result.Quality, result.Bytes.Length);
        Assert.True(result.Encodes <= (int)Math.Ceiling(Math.Log2(55.0 / tolerance)) + 1, $"{result.Encodes} encodes");
    }

    [Fact]
    public void Reports_unreached_target_with_highest_quality()
    {
        var result = QualitySearch.Bisect(new FakeEncoder(), Dummy, b => b[0], s => s >= 200, 40, 95, 3);

        Assert.False(result.Reached);
        Assert.Equal(95, result.Quality);
    }

    [Fact]
    public void Lowest_quality_passing_converges_to_bottom()
    {
        var result = QualitySearch.Bisect(new FakeEncoder(), Dummy, b => b[0], s => s >= 0, 40, 95, 3);

        Assert.True(result.Reached);
        Assert.InRange(result.Quality, 40, 43);
    }

    [Fact]
    public void Never_encodes_the_same_quality_twice()
    {
        var encoder = new FakeEncoder();

        QualitySearch.Bisect(encoder, Dummy, b => b[0], s => s >= 90, 40, 95, 1);

        Assert.Equal(encoder.Calls.Count, encoder.Calls.Distinct().Count());
    }

    [Fact]
    public void Picks_smallest_passing_file_when_score_is_not_monotonic()
    {
        // Score dips at q 61–67 although files keep growing: a later probe passes at higher q,
        // but the earlier smaller passing probe must win.
        static double Score(byte[] b) => b[0] is >= 61 and <= 67 ? 0 : b[0];

        var result = QualitySearch.Bisect(new FakeEncoder(), Dummy, Score, s => s >= 55, 40, 95, 1);

        Assert.True(result.Reached);
        Assert.Equal(result.Probes.Where(p => p.Score >= 55).Min(p => p.Bytes), result.Bytes.Length);
    }
}
