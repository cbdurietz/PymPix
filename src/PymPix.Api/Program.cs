using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using NetVips;
using PymPix.Api;
using PymPix.Core.Diagnostics;
using PymPix.Core.Intake;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("PymPix").Get<ApiOptions>() ?? new ApiOptions();
builder.Services.Configure<ApiOptions>(builder.Configuration.GetSection("PymPix"));
builder.Services.AddSingleton<ImagePipeline>();
builder.Services.AddProblemDetails();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = ImageLimits.Default.MaxBytes + 1);

// One limiter for all image work: MaxJobs run, MaxQueue wait, the rest get 503.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status503ServiceUnavailable;
    o.AddConcurrencyLimiter("jobs", l =>
    {
        l.PermitLimit = options.MaxJobs;
        l.QueueLimit = options.MaxQueue;
        l.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    });
});

// Process-wide libvips settings, before the first request.
LoaderPolicy.ApplyDefault();
Cache.Max = options.VipsCacheMax;
if (options.VipsConcurrency is { } threads)
{
    NetVips.NetVips.Concurrency = threads;
}

var app = builder.Build();
app.UseRateLimiter();

var pipeline = app.Services.GetRequiredService<ImagePipeline>();
const double MB = 1024 * 1024;

app.MapGet("/healthz", () => "ok");

app.MapGet("/info", () => new
{
    libvips = $"{NetVips.NetVips.Version(0)}.{NetVips.NetVips.Version(1)}.{NetVips.NetVips.Version(2)}",
    vipsConcurrency = NetVips.NetVips.Concurrency,
    vipsCacheMax = Cache.Max,
    encoders = pipeline.Encoders,
    scorers = pipeline.Scorers,
    options.MaxJobs,
    options.MaxQueue,
    options.EnableAvif,
    processors = Environment.ProcessorCount,
    serverGc = GCSettings.IsServerGC,
    gcMemoryLimitMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / MB,
    os = RuntimeInformation.OSDescription,
    mallocArenaMax = Environment.GetEnvironmentVariable("MALLOC_ARENA_MAX"),
    ldPreload = Environment.GetEnvironmentVariable("LD_PRELOAD"),
});

app.MapGet("/stats", () => Stats());

// Diagnostics for the memory experiments: reset the peak, ask glibc to return free memory.
app.MapPost("/stats/reset-peak", () =>
{
    PeakMemory.Reset();
    return Stats();
});

app.MapPost("/stats/trim", () =>
{
    var before = PeakMemory.Current();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    var afterGc = PeakMemory.Current();
    var trimmed = OperatingSystem.IsLinux() && Glibc.TryTrim();
    return new { beforeMb = before / MB, afterGcMb = afterGc / MB, afterTrimMb = PeakMemory.Current() / MB, trimmed };
});

app.MapPost("/optimize", async (HttpContext http) =>
{
    var request = ImageRequest.Parse(http.Request.Query, out var error);
    if (request is null)
    {
        return Results.Problem(statusCode: 400, title: "Bad options", detail: error);
    }

    var data = await ReadBodyAsync(http.Request, pipeline.Limits.MaxBytes, http.RequestAborted);
    if (data is null)
    {
        return Results.Problem(statusCode: 413, title: "Too large", detail: $"over {pipeline.Limits.MaxBytes} bytes");
    }

    return Run(http, data, request, etag: null);
}).RequireRateLimiting("jobs");

// URL contract sketch: /img/{path}?w=800&fmt=auto, sources from a mounted folder.
app.MapGet("/img/{**path}", async (HttpContext http, string path) =>
{
    if (options.SourceDir is null)
    {
        return Results.NotFound();
    }

    var request = ImageRequest.Parse(http.Request.Query, out var error);
    if (request is null)
    {
        return Results.Problem(statusCode: 400, title: "Bad options", detail: error);
    }

    var root = Path.GetFullPath(options.SourceDir) + Path.DirectorySeparatorChar;
    var full = Path.GetFullPath(Path.Combine(root, path));
    if (!full.StartsWith(root, StringComparison.Ordinal) || !File.Exists(full))
    {
        return Results.NotFound();
    }

    var info = new FileInfo(full);
    if (info.Length > pipeline.Limits.MaxBytes)
    {
        return Results.Problem(statusCode: 413, title: "Too large", detail: $"over {pipeline.Limits.MaxBytes} bytes");
    }

    // Validator from source identity + options + negotiated input; the real cache key would hash the bytes.
    var accept = http.Request.Headers.Accept.ToString();
    var etag = "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{request.Key}|{(request.AutoFormat ? accept : "")}")))[..32] + "\"";
    if (http.Request.Headers.IfNoneMatch == etag)
    {
        return Results.StatusCode(304);
    }

    var data = await File.ReadAllBytesAsync(full, http.RequestAborted);
    return Run(http, data, request, etag);
}).RequireRateLimiting("jobs");

app.Run();

IResult Run(HttpContext http, byte[] data, ImageRequest request, string? etag)
{
    try
    {
        var output = pipeline.Process(data, request, http.Request.Headers.Accept.ToString());
        var headers = http.Response.Headers;
        headers["Server-Timing"] = output.ServerTiming;
        headers["X-PymPix-Encoder"] = output.Encoder;
        headers["X-PymPix-Size"] = $"{output.Width}x{output.Height}";
        headers["X-PymPix-Encodes"] = output.Encodes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (output.Quality is { } q)
        {
            headers["X-PymPix-Quality"] = q.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (output.Score is { } s)
        {
            headers["X-PymPix-Score"] = s.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
        }

        if (output.Passthrough is { } p)
        {
            headers["X-PymPix-Passthrough"] = p;
        }

        if (request.AutoFormat)
        {
            headers.Vary = "Accept";
        }

        if (etag is not null)
        {
            headers.ETag = etag;
            headers.CacheControl = "public, max-age=86400";
        }

        return Results.Bytes(output.Bytes, output.ContentType);
    }
    catch (PipelineException ex)
    {
        return Results.Problem(statusCode: ex.Status, title: ex.Title, detail: ex.Message);
    }
}

static async Task<byte[]?> ReadBodyAsync(HttpRequest request, long max, CancellationToken ct)
{
    if (request.ContentLength > max)
    {
        return null;
    }

    using var buffer = new MemoryStream(request.ContentLength is { } n ? (int)n : 64 * 1024);
    var chunk = new byte[81920];
    int read;
    while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
    {
        if (buffer.Length + read > max)
        {
            return null;
        }

        buffer.Write(chunk, 0, read);
    }

    return buffer.ToArray();
}

object Stats() => new
{
    rssMb = PeakMemory.Current() / MB,
    peakRssMb = PeakMemory.Peak() / MB,
    gcHeapMb = GC.GetTotalMemory(false) / MB,
    gcCommittedMb = GC.GetGCMemoryInfo().TotalCommittedBytes / MB,
    vipsMemMb = NetVips.Stats.Mem / MB,
    vipsMemHighwaterMb = NetVips.Stats.MemHighwater / MB,
    vipsAllocations = NetVips.Stats.Allocations,
    vipsFiles = NetVips.Stats.Files,
    pipeline = pipeline.Counters,
};

internal static class Glibc
{
    [DllImport("libc", EntryPoint = "malloc_trim")]
    private static extern int MallocTrim(nuint pad);

    public static bool TryTrim()
    {
        try
        {
            return MallocTrim(0) == 1;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
