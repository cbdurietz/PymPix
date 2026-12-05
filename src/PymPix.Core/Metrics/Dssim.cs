using System.Globalization;
using System.Text.RegularExpressions;
using PymPix.Core.Tools;

namespace PymPix.Core.Metrics;

/// <summary>
/// DSSIM via the kornelski/dssim CLI: multi-scale SSIM in a Lab-like colour space,
/// reported as 1/SSIM − 1. 0 = identical; lower is better. Unlike the built-in
/// luma SSIM it sees colour, so it should catch chroma-subsampling damage.
/// </summary>
public sealed partial class DssimScorer : IQualityScorer
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);
    private readonly string _exe;

    private DssimScorer(string exe) => _exe = exe;

    public string Name => "dssim";

    public bool HigherIsBetter => false;

    public static DssimScorer? TryCreate() =>
        ToolLocator.Find("dssim") is { } exe ? new DssimScorer(exe) : null;

    public double Score(MetricImage reference, MetricImage distorted)
    {
        // Output: "<score>\t<distorted path>"
        var result = ProcessRunner.RunChecked(_exe, [reference.PngPath, distorted.PngPath], Timeout);
        var match = LeadingNumber().Match(result.StdOut);
        if (!match.Success)
        {
            throw new FormatException($"No score in dssim output: {result.StdOut.Trim()}");
        }

        return double.Parse(match.Value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^\s*\d+(\.\d+)?([eE]-?\d+)?")]
    private static partial Regex LeadingNumber();
}
