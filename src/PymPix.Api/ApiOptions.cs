using PymPix.Core;

namespace PymPix.Api;

/// <summary>Bound from the "PymPix" configuration section (env: PymPix__MaxJobs=4 and so on).</summary>
public sealed class ApiOptions
{
    /// <summary>Folder served by GET /img/{path}; null disables that endpoint.</summary>
    public string? SourceDir { get; set; }

    /// <summary>Image jobs running at once. Size it from memory per job, not CPU count (step 3).</summary>
    public int MaxJobs { get; set; } = Environment.ProcessorCount;

    /// <summary>Requests waiting for a job slot before the service answers 503.</summary>
    public int MaxQueue { get; set; } = 64;

    /// <summary>Offer AVIF in format negotiation. Off in v1 (design decision).</summary>
    public bool EnableAvif { get; set; }

    /// <summary>libvips operation cache size. 0: buffers from requests are never reused, so caching only holds memory.</summary>
    public int VipsCacheMax { get; set; }

    /// <summary>libvips worker threads per operation; null keeps the libvips default (CPU count or VIPS_CONCURRENCY).</summary>
    public int? VipsConcurrency { get; set; }

    /// <summary>Azure Storage connection string (Azurite locally). Needed for the two containers below.</summary>
    public string? BlobConnectionString { get; set; }

    /// <summary>Blob container with the originals; when set it replaces <see cref="SourceDir"/>.</summary>
    public string? SourceContainer { get; set; }

    /// <summary>Blob container for finished outputs, keyed by the cache key; null disables the output cache.</summary>
    public string? CacheContainer { get; set; }

    /// <summary>Cache-Control max-age for /img responses.</summary>
    public int CacheMaxAgeSeconds { get; set; } = 86_400;

    /// <summary>Let identical concurrent misses wait for one render instead of each rendering.</summary>
    public bool CollapseRequests { get; set; } = true;

    /// <summary>
    /// Light sharpening after a downscale (libvips sharpen on lightness): blur radius. 0 turns it off.
    /// Defaults are the "light" setting (sigma 0.5, m1 0, m2 1): about 3–4% more bytes under quality search,
    /// against 9–16% for libvips' own defaults (m2 3), which are visibly crisper (design decision).
    /// </summary>
    public double SharpenSigma { get; set; } = 0.5;

    /// <summary>Sharpening slope in flat areas; 0 leaves smooth areas and noise alone.</summary>
    public double SharpenM1 { get; set; }

    /// <summary>Sharpening slope on edges.</summary>
    public double SharpenM2 { get; set; } = 1;

    public SharpenSettings Sharpen => new(SharpenSigma, SharpenM1, SharpenM2);
}
