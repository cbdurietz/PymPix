namespace PymPix.Core.Metrics;

/// <summary>A full-reference quality metric: compares a distorted image with its reference.</summary>
public interface IQualityScorer
{
    string Name { get; }

    /// <summary>SSIM and SSIMULACRA2: higher is better. DSSIM: lower is better.</summary>
    bool HigherIsBetter { get; }

    double Score(MetricImage reference, MetricImage distorted);

    /// <summary>True when <paramref name="score"/> is at least as good as <paramref name="target"/>.</summary>
    bool Meets(double score, double target) => HigherIsBetter ? score >= target : score <= target;
}

public sealed class SsimScorer : IQualityScorer
{
    public string Name => "ssim";

    public bool HigherIsBetter => true;

    public double Score(MetricImage reference, MetricImage distorted) =>
        Ssim.Compute(reference.Image, distorted.Image);
}

public sealed class Ssimulacra2Scorer(Ssimulacra2 tool) : IQualityScorer
{
    public string Name => "ssimulacra2";

    public bool HigherIsBetter => true;

    public double Score(MetricImage reference, MetricImage distorted) =>
        tool.Score(reference.PngPath, distorted.PngPath);

    public static Ssimulacra2Scorer? TryCreate() =>
        Ssimulacra2.TryCreate() is { } tool ? new Ssimulacra2Scorer(tool) : null;
}
