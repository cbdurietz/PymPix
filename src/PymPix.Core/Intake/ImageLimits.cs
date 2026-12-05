namespace PymPix.Core.Intake;

/// <summary>
/// Limits checked before any pixel is decoded. Defaults are a starting point for the
/// pre-study, to be tuned from the step 3 memory measurements.
/// </summary>
public sealed record ImageLimits
{
    public long MaxBytes { get; init; } = 50L * 1024 * 1024;

    /// <summary>Pixels of one frame. 40 MP covers phone and most camera JPEGs.</summary>
    public long MaxPixels { get; init; } = 40_000_000;

    public int MaxDimension { get; init; } = 16_384;

    public int MaxFrames { get; init; } = 300;

    /// <summary>Pixels summed over all frames of an animation or multi-page file.</summary>
    public long MaxTotalPixels { get; init; } = 100_000_000;

    /// <summary>
    /// How strictly loaders treat damaged data. Error: reject on any decoder error (no grey
    /// half-images). Truncated: reject only cut-off files. None: decode whatever is readable.
    /// </summary>
    public NetVips.Enums.FailOn FailOn { get; init; } = NetVips.Enums.FailOn.Error;

    public static ImageLimits Default { get; } = new();
}
