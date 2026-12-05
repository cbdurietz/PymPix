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

    /// <summary>Offer AVIF in format negotiation. Off in v1 (Handover decision).</summary>
    public bool EnableAvif { get; set; }

    /// <summary>libvips operation cache size. 0: buffers from requests are never reused, so caching only holds memory.</summary>
    public int VipsCacheMax { get; set; }

    /// <summary>libvips worker threads per operation; null keeps the libvips default (CPU count or VIPS_CONCURRENCY).</summary>
    public int? VipsConcurrency { get; set; }
}
