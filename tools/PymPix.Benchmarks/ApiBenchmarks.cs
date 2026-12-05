using System.Security.Cryptography;
using System.Text;
using BenchmarkDotNet.Attributes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using PymPix.Api;

namespace PymPix.Benchmarks;

/// <summary>
/// One request through <see cref="ImagePipeline.Process"/>, as <c>/optimize</c> runs it: intake, decode,
/// resize, sharpen, encode (or quality search) and the guardrail. No HTTP, no storage, no cache.
/// </summary>
[BenchmarkCategory("api")]
public class PipelineBenchmarks
{
    private const string BrowserAccept = "image/avif,image/webp,image/apng,image/*,*/*;q=0.8";
    private ImagePipeline _pipeline = null!;
    private byte[] _data = [];
    private ImageRequest _request = null!;

    [Params(Samples.Kodak, Samples.Phone)]
    public string Source { get; set; } = Samples.Kodak;

    /// <summary>Typical requests: a responsive width, a square thumbnail, a forced JPEG, and an SSIM quality search.</summary>
    [Params("w=600", "w=400&h=400", "w=1200&fmt=jpeg", "w=600&fmt=webp&target=0.95&metric=ssim")]
    public string Query { get; set; } = "w=600";

    [GlobalSetup]
    public void Setup()
    {
        Samples.Setup();
        _pipeline = new ImagePipeline(Options.Create(new ApiOptions()));
        _data = Samples.Get(Source);
        _request = ImageRequest.Parse(new QueryCollection(QueryHelpers.ParseQuery(Query)), out var error)
            ?? throw new InvalidOperationException(error);
    }

    [Benchmark(Description = "ImagePipeline.Process")]
    public int Process() => _pipeline.Process(_data, _request, BrowserAccept).Bytes.Length;
}

/// <summary>The per-request work around the pipeline: parsing the query and hashing the cache key. Should be negligible.</summary>
[BenchmarkCategory("api")]
public class RequestBenchmarks
{
    private QueryCollection _query = null!;
    private ImageRequest _request = null!;

    [GlobalSetup]
    public void Setup()
    {
        _query = new QueryCollection(QueryHelpers.ParseQuery("w=600&h=400&fit=fill&crop=entropy&fp=0.3,0.5&fmt=webp&q=75"));
        _request = ImageRequest.Parse(_query, out _)!;
    }

    [Benchmark(Description = "ImageRequest.Parse")]
    public ImageRequest? Parse() => ImageRequest.Parse(_query, out _);

    [Benchmark(Description = "Cache key (SHA-256)")]
    public string CacheKey() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"v1|kodak/kodim23.png|\"0x8DD1234567890AB\"|{_request.Key}|webp|sharpen=0.5/0/1")));
}
