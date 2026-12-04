using System.Globalization;

namespace PymPix.Bench;

internal sealed record BenchOptions
{
    public required string ImagesDir { get; init; }

    public string OutDir { get; init; } = "bench-out";

    public int? Width { get; init; }

    public int[] Qualities { get; init; } = [40, 50, 60, 70, 75, 80, 85, 90, 95];

    /// <summary>Encoder names to run; null = all available.</summary>
    public string[]? Encoders { get; init; }

    /// <summary>Score targets for the summary; null = defaults for the metric in use.</summary>
    public double[]? Targets { get; init; }

    public bool KeepOutputs { get; init; }

    public bool NoSsimulacra2 { get; init; }

    /// <summary>Rebuild summary.md from an existing results.csv instead of running.</summary>
    public string? SummarizeCsv { get; init; }

    public const string Usage = """
        Usage: PymPix.Bench --images <dir> [options]
               PymPix.Bench --summarize <results.csv> [--targets <list>] [--out <dir>]

          --images <dir>        Folder of source images (searched recursively)
          --out <dir>           Output folder (default: bench-out)
          --width <px>          Downscale to this width first (linear light, never upscales)
          --qualities <list>    Comma-separated encoder qualities (default: 40,50,60,70,75,80,85,90,95)
          --encoders <list>     Comma-separated encoder names (default: all available)
          --targets <list>      Score targets for the summary (default: 60,70,80 for SSIMULACRA2,
                                0.95,0.97,0.99 for SSIM)
          --keep-outputs        Save every encoded file under <out>/files
          --no-ssimulacra2      Skip the external SSIMULACRA2 scorer even if installed
        """;

    public static BenchOptions? Parse(string[] args, out string? error)
    {
        error = null;
        string? images = null;
        var options = new BenchOptions { ImagesDir = "" };

        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");

            try
            {
                switch (args[i])
                {
                    case "--images": images = Next(); break;
                    case "--out": options = options with { OutDir = Next() }; break;
                    case "--width": options = options with { Width = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--qualities": options = options with { Qualities = ParseList(Next(), int.Parse) }; break;
                    case "--encoders": options = options with { Encoders = Next().Split(',', StringSplitOptions.TrimEntries) }; break;
                    case "--targets": options = options with { Targets = ParseList(Next(), double.Parse) }; break;
                    case "--keep-outputs": options = options with { KeepOutputs = true }; break;
                    case "--no-ssimulacra2": options = options with { NoSsimulacra2 = true }; break;
                    case "--summarize": options = options with { SummarizeCsv = Next() }; break;
                    case "-h" or "--help": return null;
                    default: throw new ArgumentException($"Unknown option {args[i]}");
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                error = ex.Message;
                return null;
            }
        }

        if (options.SummarizeCsv is not null)
        {
            return options;
        }

        if (images is null)
        {
            error = "--images is required";
            return null;
        }

        return options with { ImagesDir = images };
    }

    private static T[] ParseList<T>(string value, Func<string, IFormatProvider, T> parse) =>
        value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(v => parse(v, CultureInfo.InvariantCulture))
            .ToArray();
}
