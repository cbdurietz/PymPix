using System.Globalization;
using System.Text.RegularExpressions;
using PymPix.Core.Tools;

namespace PymPix.Core.Metrics;

/// <summary>
/// SSIMULACRA2 via an external scorer: ssimulacra2_rs ("image a b") or libjxl's ssimulacra2 ("a b").
/// Both images are passed as PNG files so every output format is scored the same way.
/// Score scale: 90+ visually lossless, ~80 very high, ~70 high, ~50 medium.
/// </summary>
public sealed partial class Ssimulacra2
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    private readonly string _exe;
    private readonly bool _isRustCli;

    private Ssimulacra2(string exe, bool isRustCli)
    {
        _exe = exe;
        _isRustCli = isRustCli;
    }

    public string ToolName => Path.GetFileNameWithoutExtension(_exe);

    public static Ssimulacra2? TryCreate()
    {
        if (ToolLocator.Find("ssimulacra2_rs") is { } rust)
        {
            return new Ssimulacra2(rust, isRustCli: true);
        }

        if (ToolLocator.Find("ssimulacra2") is { } jxl)
        {
            return new Ssimulacra2(jxl, isRustCli: false);
        }

        return null;
    }

    public double Score(string referencePng, string distortedPng)
    {
        string[] args = _isRustCli
            ? ["image", referencePng, distortedPng]
            : [referencePng, distortedPng];

        var result = ProcessRunner.RunChecked(_exe, args, Timeout);
        var matches = NumberPattern().Matches(result.StdOut);
        if (matches.Count == 0)
        {
            throw new FormatException($"No score in {ToolName} output: {result.StdOut.Trim()}");
        }

        return double.Parse(matches[^1].Value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex NumberPattern();
}
