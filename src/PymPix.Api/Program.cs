using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Azure.Storage.Blobs;
using NetVips;
using PymPix.Api;
using PymPix.Api.Storage;
using PymPix.Core.Diagnostics;
using PymPix.Core.Intake;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("PymPix").Get<ApiOptions>() ?? new ApiOptions();
builder.Services.Configure<ApiOptions>(builder.Configuration.GetSection("PymPix"));
builder.Services.AddSingleton<ImagePipeline>();
builder.Services.AddSingleton<JobLimiter>();
builder.Services.AddProblemDetails();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = ImageLimits.Default.MaxBytes + 1);

// Sources: a Blob container if configured, else a folder. Output cache: Blob, optional.
BlobServiceClient? blobs = options.BlobConnectionString is { } cs ? new BlobServiceClient(cs) : null;
ISourceStore? sources = (options.SourceContainer, blobs, options.SourceDir) switch
{
    ({ } name, { } b, _) => new BlobSourceStore(b.GetBlobContainerClient(name)),
    // A relative folder is relative to the content root (the project folder under dotnet run / F5).
    (_, _, { } dir) => new FileSourceStore(Path.Combine(builder.Environment.ContentRootPath, dir)),
    _ => null,
};
if (sources is not null)
{
    builder.Services.AddSingleton(sources);
    builder.Services.AddSingleton<ImageService>();
}

if (options.CacheContainer is { } cacheName && blobs is not null)
{
    var container = blobs.GetBlobContainerClient(cacheName);
    await container.CreateIfNotExistsAsync();
    builder.Services.AddSingleton(new BlobOutputCache(container));
}

// Process-wide libvips settings, before the first request.
LoaderPolicy.ApplyDefault();
Cache.Max = options.VipsCacheMax;
if (options.VipsConcurrency is { } threads)
{
    NetVips.NetVips.Concurrency = threads;
}

var app = builder.Build();

var pipeline = app.Services.GetRequiredService<ImagePipeline>();
var limiter = app.Services.GetRequiredService<JobLimiter>();
var images = app.Services.GetService<ImageService>();
const double MB = 1024 * 1024;

// wwwroot/demo.html: a page that shows what each URL option does, using /img on this API.
app.UseStaticFiles();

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
    source = sources?.GetType().Name,
    outputCache = options.CacheContainer is not null && blobs is not null,
    options.CollapseRequests,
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

    try
    {
        var accept = http.Request.Headers.Accept.ToString();
        var output = await limiter.RunAsync(() => pipeline.Process(data, request, accept), http.RequestAborted);
        var headers = http.Response.Headers;
        headers["Server-Timing"] = output.ServerTiming;
        headers["X-PymPix-Encoder"] = output.Encoder;
        headers["X-PymPix-Size"] = $"{output.Width}x{output.Height}";
        headers["X-PymPix-Encodes"] = output.Encodes.ToString(CultureInfo.InvariantCulture);
        if (output.Quality is { } q) headers["X-PymPix-Quality"] = q.ToString(CultureInfo.InvariantCulture);
        if (output.Score is { } s) headers["X-PymPix-Score"] = s.ToString("0.#####", CultureInfo.InvariantCulture);
        if (output.Passthrough is { } p) headers["X-PymPix-Passthrough"] = p;
        if (request.AutoFormat) headers.Vary = "Accept";
        return Results.Bytes(output.Bytes, output.ContentType);
    }
    catch (PipelineException ex)
    {
        return Results.Problem(statusCode: ex.Status, title: ex.Title, detail: ex.Message);
    }
});

// URL contract: /img/{path}?w=800&h=600&fit=fill&fmt=auto. Cached by source version + options + Accept class.
app.MapGet("/img/{**path}", async (HttpContext http, string path) =>
{
    if (images is null)
    {
        return Results.NotFound();
    }

    var request = ImageRequest.Parse(http.Request.Query, out var error);
    if (request is null)
    {
        return Results.Problem(statusCode: 400, title: "Bad options", detail: error);
    }

    var accept = http.Request.Headers.Accept.ToString();
    if (await images.ResolveAsync(path, request, accept, http.RequestAborted) is not ({ } source, { } key, { } resolved))
    {
        return Results.NotFound();
    }

    request = resolved;   // with the source's stored focal point, if any

    var headers = http.Response.Headers;
    headers.CacheControl = $"public, max-age={options.CacheMaxAgeSeconds}";
    headers.ETag = ImageService.ETagFor(key);
    if (request.AutoFormat)
    {
        headers.Vary = "Accept";
    }

    if (http.Request.Headers.IfNoneMatch == headers.ETag)
    {
        return Results.StatusCode(304);
    }

    try
    {
        var response = await images.GetAsync(path, source, key, request, accept, http.RequestAborted);
        headers["X-PymPix-Cache"] = response.Outcome.ToString().ToLowerInvariant();
        if (response.ServerTiming is { } timing)
        {
            headers["Server-Timing"] = timing;
        }

        foreach (var (name, value) in response.Image.Headers)
        {
            if (name != "timing")
            {
                headers["X-PymPix-" + char.ToUpperInvariant(name[0]) + name[1..]] = value;
            }
        }

        return Results.Bytes(response.Image.Bytes, response.Image.ContentType);
    }
    catch (PipelineException ex)
    {
        headers.Remove("Cache-Control");
        headers.Remove("ETag");
        return Results.Problem(statusCode: ex.Status, title: ex.Title, detail: ex.Message);
    }
});

app.Run();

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
    images = images?.Counters,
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
