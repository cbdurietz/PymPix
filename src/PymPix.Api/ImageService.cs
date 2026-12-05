using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using PymPix.Api.Storage;

namespace PymPix.Api;

/// <summary>How a response was produced, for the X-PymPix-Cache header.</summary>
public enum CacheOutcome
{
    /// <summary>Found in the Blob output cache.</summary>
    Hit,

    /// <summary>Rendered by this request.</summary>
    Miss,

    /// <summary>Waited for an identical request that was already rendering.</summary>
    Shared,

    /// <summary>No output cache configured.</summary>
    Off,
}

public sealed record ImageResponse(CachedImage Image, string ETag, CacheOutcome Outcome, string? ServerTiming);

/// <summary>Limits how many image jobs run at once. Cache hits never take a slot.</summary>
public sealed class JobLimiter(IOptions<ApiOptions> options)
{
    private readonly ConcurrencyLimiter _limiter = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = options.Value.MaxJobs,
        QueueLimit = options.Value.MaxQueue,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken ct)
    {
        using var lease = await _limiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired)
        {
            throw new PipelineException(503, "Busy", "too many image jobs waiting");
        }

        return work();
    }
}

/// <summary>
/// GET /img/{path}: source lookup → cache key → Blob output cache → render on a miss.
/// The cache key is a hash of the source version, the normalized options, the server's sharpening
/// settings and, for fmt=auto, the Accept class (avif, webp or legacy) rather than the raw Accept header.
/// </summary>
public sealed class ImageService(
    ImagePipeline pipeline,
    JobLimiter limiter,
    ISourceStore sources,
    IOptions<ApiOptions> options,
    BlobOutputCache? cache = null)
{
    private readonly ApiOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, Task<CachedImage>> _inflight = new();
    private long _renders;
    private long _hits;
    private long _shared;

    public object Counters => new { renders = Interlocked.Read(ref _renders), hits = Interlocked.Read(ref _hits), shared = Interlocked.Read(ref _shared) };

    /// <summary>The only Accept distinction the output depends on.</summary>
    public string AcceptClass(string? accept) =>
        _options.EnableAvif && ImagePipeline.Accepts(accept, "image/avif") ? "avif"
        : ImagePipeline.Accepts(accept, "image/webp") ? "webp"
        : "legacy";

    /// <summary>
    /// Returns null when the source doesn't exist. The returned request carries the focal point that
    /// applies: the query's fp if given, else the one stored with the source; the key includes it.
    /// </summary>
    public async Task<(SourceInfo Source, string Key, ImageRequest Request)?> ResolveAsync(string path, ImageRequest request, string? accept, CancellationToken ct)
    {
        if (!ISourceStore.IsSafe(path) || await sources.GetInfoAsync(path, ct) is not { } source)
        {
            return null;
        }

        request = request.Focus is null && source.Focus is { } stored ? request with { Focus = stored } : request;
        var acceptClass = request.AutoFormat ? AcceptClass(accept) : "-";
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"v1|{path}|{source.Version}|{request.Key}|{acceptClass}|{_options.Sharpen}")));
        return (source, key, request);
    }

    public static string ETagFor(string key) => $"\"{key[..32]}\"";

    public async Task<ImageResponse> GetAsync(string path, SourceInfo source, string key, ImageRequest request, string? accept, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (source.Length > pipeline.Limits.MaxBytes)
        {
            throw new PipelineException(413, "Too large", $"over {pipeline.Limits.MaxBytes} bytes");
        }

        if (cache is not null && await cache.TryGetAsync(key, ct) is { } hit)
        {
            Interlocked.Increment(ref _hits);
            return new ImageResponse(hit, ETagFor(key), CacheOutcome.Hit, Timing("cache", sw));
        }

        // Identical misses that arrive together render once.
        var mine = new TaskCompletionSource<CachedImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = _options.CollapseRequests ? _inflight.GetOrAdd(key, mine.Task) : mine.Task;
        if (running != mine.Task)
        {
            Interlocked.Increment(ref _shared);
            return new ImageResponse(await running.WaitAsync(ct), ETagFor(key), CacheOutcome.Shared, Timing("shared", sw));
        }

        try
        {
            // Not cancelled by this client: others may be waiting for the same result.
            var image = await RenderAsync(path, request, accept, CancellationToken.None);
            mine.SetResult(image);
            return new ImageResponse(image, ETagFor(key), cache is null ? CacheOutcome.Off : CacheOutcome.Miss,
                image.Headers.GetValueOrDefault("timing") + ", " + Timing("total", sw));

            async Task<CachedImage> RenderAsync(string p, ImageRequest r, string? a, CancellationToken token)
            {
                var data = await sources.ReadAsync(p, token);
                var canonicalAccept = r.AutoFormat ? CanonicalAccept(AcceptClass(a)) : null;
                var output = await limiter.RunAsync(() => pipeline.Process(data, r, canonicalAccept), token);
                Interlocked.Increment(ref _renders);

                var headers = new Dictionary<string, string>
                {
                    ["encoder"] = output.Encoder,
                    ["size"] = $"{output.Width}x{output.Height}",
                    ["encodes"] = output.Encodes.ToString(CultureInfo.InvariantCulture),
                };
                if (output.Quality is { } q) headers["quality"] = q.ToString(CultureInfo.InvariantCulture);
                if (output.Score is { } s) headers["score"] = s.ToString("0.#####", CultureInfo.InvariantCulture);
                if (output.Passthrough is { } pt) headers["passthrough"] = pt;

                var result = new CachedImage(output.Bytes, output.ContentType, headers);
                if (cache is not null)
                {
                    var upload = Stopwatch.StartNew();
                    await cache.PutAsync(key, result, token);
                    headers["timing"] = output.ServerTiming + ", " + Timing("store", upload);
                }
                else
                {
                    headers["timing"] = output.ServerTiming;
                }

                return result with { Headers = headers };
            }
        }
        catch (Exception ex)
        {
            mine.SetException(ex);
            _ = mine.Task.Exception; // observed: waiters rethrow it themselves
            throw;
        }
        finally
        {
            _inflight.TryRemove(new KeyValuePair<string, Task<CachedImage>>(key, mine.Task));
        }
    }

    /// <summary>The Accept header the pipeline sees: one fixed value per class, so output depends on the class only.</summary>
    private static string CanonicalAccept(string acceptClass) => acceptClass switch
    {
        "avif" => "image/avif,image/webp",
        "webp" => "image/webp",
        _ => "image/jpeg,image/png",
    };

    private static string Timing(string name, Stopwatch sw) =>
        string.Create(CultureInfo.InvariantCulture, $"{name};dur={sw.Elapsed.TotalMilliseconds:0.0}");
}
