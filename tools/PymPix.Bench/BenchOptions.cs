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

    /// <summary>Step 2: quality search instead of a sweep.</summary>
    public bool Search { get; init; }

    /// <summary>Metric that drives the search; null = ssimulacra2 when installed, else ssim.</summary>
    public string? SearchMetric { get; init; }

    public int Tolerance { get; init; } = 3;

    public int QMin { get; init; } = 40;

    public int QMax { get; init; } = 95;

    /// <summary>Analyze one or more search CSVs (optionally against a sweep results.csv).</summary>
    public string[]? AnalyzeCsvs { get; init; }

    public string? SweepCsv { get; init; }

    /// <summary>Step 3: intake → decode → encode every file, recording outcome and peak memory.</summary>
    public bool Intake { get; init; }

    /// <summary>Step 3: compare decode strategies on time, memory and similarity.</summary>
    public bool DecodeCompare { get; init; }

    public PymPix.Core.Intake.DecodeStrategy Strategy { get; init; } = PymPix.Core.Intake.DecodeStrategy.Full;

    public NetVips.Enums.FailOn FailOn { get; init; } = NetVips.Enums.FailOn.Error;

    /// <summary>Override the per-frame pixel limit (and lift the dimension limit) for --intake.</summary>
    public long? MaxPixels { get; init; }

    /// <summary>Step 4: subprocess overhead of the external tools.</summary>
    public bool Overhead { get; init; }

    /// <summary>Step 4: base URL of a running API to load-test.</summary>
    public string? LoadUrl { get; init; }

    public int Requests { get; init; } = 500;

    public int Concurrency { get; init; } = 8;

    public string? Query { get; init; }

    public string? Accept { get; init; }

    public string? Label { get; init; }

    public int? Warmup { get; init; }

    public int IdleSeconds { get; init; }

    /// <summary>jpegtran: lossless rotation and metadata stripping for JPEG originals.</summary>
    public bool Strip { get; init; }

    /// <summary>Image to build synthetic test JPEGs from (8 orientations, aligned and odd sizes).</summary>
    public string? StripSource { get; init; }

    /// <summary>webpmux: lossless metadata stripping for WebP originals.</summary>
    public bool StripWebp { get; init; }

    /// <summary>Smart crop: window positions, cost and contact sheets.</summary>
    public bool Crop { get; init; }

    /// <summary>Light sharpening after downscale: strengths, cost, size, zoomed contact sheets.</summary>
    public bool Sharpen { get; init; }

    /// <summary>Quality search with and without sharpening: does the search win back the bytes?</summary>
    public bool SharpenSearch { get; init; }

    /// <summary>Palette PNG at several quantisation efforts and zlib levels: time, bytes, score.</summary>
    public bool PngEffort { get; init; }

    /// <summary>Fixed-quality sweeps on images as the API serves them, to choose the quality per format.</summary>
    public bool QualityBar { get; init; }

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

        Quality search (step 2):
          --search              Search each image × encoder × target for the smallest passing file
                                (default encoders: vips-jpeg, vips-webp, vips-avif)
          --metric <name>       Metric driving the search: ssimulacra2, ssim or dssim
          --tolerance <q>       Stop when the quality bracket is this narrow (default 3)
          --qrange <min>-<max>  Quality range to search (default 40-95)

        Edge cases and limits (step 3):
          --intake              Intake → decode → downscale → WebP for every file; outcome, time, peak memory
          --decode-compare      Compare decode strategies (Full, ThumbnailLinear, Thumbnail)
          --strategy <name>     Decode strategy for --intake (default Full)
          --fail-on <level>     Decoder strictness: error (default), truncated, warning or none
          --max-pixels <n>      Override the per-frame pixel limit for --intake
          (--images may be a single file for --intake: one image per process gives clean memory figures)
          (--width defaults to 1600 in both modes)

        Subprocess overhead and API load (step 4):
          --overhead            Process start, input-file write, built-in vs external encoders and scorers
          --load <url>          POST every file under --images to <url>/optimize; latency, throughput, server memory
          --requests <n>        Measured requests (default 500)      --concurrency <n>  Parallel requests (default 8)
          --query <qs>          Query string, e.g. "w=1600&fmt=webp" --accept <value>   Accept header to send
          --label <name>        Row label in load.csv                --warmup <n>       Unmeasured requests first
          --idle <s>            Wait this long after the run, then read memory again

        Stripping originals:
          --strip               jpegtran on every JPEG under --images (comma-separated folders): rotate by EXIF,
                                drop metadata, keep ICC; verify and compare with re-encoding
          --strip-source <img>  Also test synthetic JPEGs built from this image in all 8 orientations
          --strip-webp          webpmux on every WebP under --images (JPEGs become WebPs via cwebp -metadata all): drop EXIF
                                and XMP, keep ICC; verify, compare with doing it in code and with re-encoding. With
                                --strip-source: synthetic lossy, lossless, alpha and animated files, damaged copies, and
                                <out>/orientation for scripts/check-webp-orientation-chrome.ps1

        Resize and crop:
          --crop                Every image under --images in 1:1, 16:9, 9:16 and 4:5 boxes with centre, entropy and
                                attention crop: window position, cost against fit, contact sheets in <out>/sheets
          --sharpen             Every image under --images downscaled to 400 and 800 px, then sharpened at several
                                strengths: cost, file size, edge strength, zoomed contact sheets in <out>/sheets
          --sharpen-search      The same downscales unsharpened, light and libvips default, quality-searched (WebP, JPEG;
                                DSSIM 0.0025 and SSIMULACRA2 80): chosen quality and bytes at the same target

        Encoder settings:
          --png-effort          Palette PNG (q80) at quantisation effort 1, 3, 5, 7 and 10 and zlib level 6 and 9, each
                                image at its own size and at 600 px: encode time, bytes and score against the input
          --quality-bar         Each image through the request path (resize, light sharpening) at its own size (up to
                                1600 px), 1600, 1200 and 600 px; JPEG and WebP q56-94, AVIF q36-80, scored with
                                SSIMULACRA2, DSSIM and SSIM against the encoder's input

        Analysis:
          PymPix.Bench --analyze <search.csv>[,<search.csv>...] [--sweep <results.csv>] [--out <dir>]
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
                    case "--search": options = options with { Search = true }; break;
                    case "--metric": options = options with { SearchMetric = Next() }; break;
                    case "--tolerance": options = options with { Tolerance = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--qrange":
                        var range = ParseList(Next().Replace('-', ','), int.Parse);
                        options = options with { QMin = range[0], QMax = range[1] };
                        break;
                    case "--analyze": options = options with { AnalyzeCsvs = Next().Split(',', StringSplitOptions.TrimEntries) }; break;
                    case "--sweep": options = options with { SweepCsv = Next() }; break;
                    case "--intake": options = options with { Intake = true }; break;
                    case "--decode-compare": options = options with { DecodeCompare = true }; break;
                    case "--max-pixels": options = options with { MaxPixels = long.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--fail-on": options = options with { FailOn = Enum.Parse<NetVips.Enums.FailOn>(Next(), ignoreCase: true) }; break;
                    case "--strategy": options = options with { Strategy = Enum.Parse<PymPix.Core.Intake.DecodeStrategy>(Next(), ignoreCase: true) }; break;
                    case "--overhead": options = options with { Overhead = true }; break;
                    case "--load": options = options with { LoadUrl = Next() }; break;
                    case "--requests": options = options with { Requests = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--concurrency": options = options with { Concurrency = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--query": options = options with { Query = Next() }; break;
                    case "--accept": options = options with { Accept = Next() }; break;
                    case "--label": options = options with { Label = Next() }; break;
                    case "--warmup": options = options with { Warmup = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--idle": options = options with { IdleSeconds = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                    case "--strip": options = options with { Strip = true }; break;
                    case "--strip-source": options = options with { StripSource = Next() }; break;
                    case "--strip-webp": options = options with { StripWebp = true }; break;
                    case "--crop": options = options with { Crop = true }; break;
                    case "--sharpen": options = options with { Sharpen = true }; break;
                    case "--sharpen-search": options = options with { SharpenSearch = true }; break;
                    case "--png-effort": options = options with { PngEffort = true }; break;
                    case "--quality-bar": options = options with { QualityBar = true }; break;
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

        if (options.SummarizeCsv is not null || options.AnalyzeCsvs is not null)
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
