using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NetVips;
using PymPix.Core;
using PymPix.Core.Intake;

namespace PymPix.Api.Tests;

/// <summary>w, h, fit and crop from the query string to the output size.</summary>
public class ResizeRequestTests
{
    private readonly ImagePipeline _pipeline;

    public ResizeRequestTests()
    {
        LoaderPolicy.ApplyDefault();
        _pipeline = new ImagePipeline(Options.Create(new ApiOptions()));
    }

    private static ImageRequest? Parse(string query, out string? error) =>
        ImageRequest.Parse(new QueryCollection(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query)
            .ToDictionary(kv => kv.Key, kv => kv.Value)), out error);

    private static byte[] Photo()
    {
        using var noise = Image.Gaussnoise(600, 300, mean: 128, sigma: 30);
        using var rgb = noise.Bandjoin(noise.Rot180(), noise.FlipHor()).Cast(Enums.BandFormat.Uchar)
            .Copy(interpretation: Enums.Interpretation.Srgb);
        return rgb.JpegsaveBuffer(q: 90);
    }

    [Theory]
    [InlineData("w=200&h=200", 200, 200)]                  // auto with both sides = fill
    [InlineData("w=200&h=200&fit=fit", 200, 100)]
    [InlineData("w=200&h=200&fit=cover&crop=entropy", 200, 200)]
    [InlineData("h=150", 300, 150)]
    [InlineData("w=200&h=50&fit=exact", 200, 50)]
    [InlineData("w=1200&h=1200&fit=fill", 300, 300)]      // too small: shape kept, no upscale
    public void Returns_the_requested_box(string query, int width, int height)
    {
        var request = Parse(query + "&fmt=jpeg", out var error);
        Assert.Null(error);
        var output = _pipeline.Process(Photo(), request!, "image/jpeg");
        Assert.Equal((width, height), (output.Width, output.Height));
        using var decoded = Image.NewFromBuffer(output.Bytes);
        Assert.Equal((width, height), (decoded.Width, decoded.Height));
    }

    [Theory]
    [InlineData("fit=sideways", "unknown fit")]
    [InlineData("crop=faces", "unknown crop")]
    [InlineData("h=0", "outside")]
    public void Rejects_bad_options(string query, string message)
    {
        Assert.Null(Parse(query, out var error));
        Assert.Contains(message, error);
    }

    [Fact]
    public void Fill_without_both_sides_is_a_400()
    {
        var request = Parse("w=200&fit=fill", out _)!;
        var ex = Assert.Throws<PipelineException>(() => _pipeline.Process(Photo(), request, "image/jpeg"));
        Assert.Equal(400, ex.Status);
    }

    [Theory]
    [InlineData("fp=0.5", "fp must be")]
    [InlineData("fp=2,0.5", "fp must be")]
    public void Rejects_bad_focal_points(string query, string message)
    {
        Assert.Null(Parse(query, out var error));
        Assert.Contains(message, error);
    }

    [Fact]
    public void Focal_point_is_part_of_the_cache_key()
    {
        Assert.NotEqual(Parse("w=200&h=200&fp=0.2,0.5", out _)!.Key, Parse("w=200&h=200&fp=0.8,0.5", out _)!.Key);
        Assert.NotEqual(Parse("w=200&h=200", out _)!.Key, Parse("w=200&h=200&fp=0.5,0.5", out _)!.Key);
        Assert.Equal(Parse("w=200&h=200&fp=0.2,0.5", out _)!.Key, Parse("w=200&h=200&fp=0.2000,0.50", out _)!.Key);
    }

    [Fact]
    public void Options_are_part_of_the_cache_key()
    {
        var keys = new[] { "w=200&h=200", "w=200&h=200&fit=fit", "w=200&h=200&crop=centre", "w=200&h=100" }
            .Select(q => Parse(q, out _)!.Key).ToHashSet();
        Assert.Equal(4, keys.Count);
        Assert.Equal(Parse("w=200&h=200&fit=cover&crop=smart", out _)!.Key, Parse("w=200&h=200&fit=fill", out _)!.Key);
    }
}
