using System.Globalization;
using System.Text;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;
using PymPix.Core.Metrics;

namespace PymPix.Bench;

/// <summary>
/// Which fixed quality per format meets a quality bar on images as the API serves them? Each image goes
/// through the request path (<see cref="ImageDecoder.Decode"/>, gamma-space resize, the API's default light
/// sharpening) at its own size (up to 1600 px), 1600, 1200 and 600 px (sizes that wouldn't shrink it are skipped). Then JPEG,
/// WebP and AVIF are encoded over a range of qualities and scored with SSIMULACRA2 and DSSIM against the
/// encoder's input, as the pipeline scores a search.
/// </summary>
internal static class QualityBarCommand
{
    private static readonly int[] Widths = [1600, 1200, 600];

    /// <summary>Larger originals (phone photos) aren't served at their own size; it would also make scoring slow.</summary>
    private const int MaxOwnSize = 1600;

    /// <summary>The API's default (ApiOptions: sigma 0.5, m1 0, m2 1).</summary>
    private static readonly SharpenSettings Light = new(0.5, 0, 1);

    private static readonly (IImageEncoder Encoder, int[] Qualities)[] Sweeps =
    [
        (new VipsJpegEncoder(), Range(56, 94, 2)),
        (new VipsWebpEncoder(), Range(56, 94, 2)),
        (new VipsAvifEncoder(), Range(36, 80, 2)),
    ];

    private static int[] Range(int from, int to, int step) =>
        Enumerable.Range(0, (to - from) / step + 1).Select(i => from + i * step).ToArray();

    public static async Task<int> RunAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-quality-bar", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var s2 = options.NoSsimulacra2 ? null : Ssimulacra2Scorer.TryCreate();
        var dssim = DssimScorer.TryCreate();
        IQualityScorer ssim = new SsimScorer();
        Console.WriteLine($"Scorers: {(s2 is null ? "" : "ssimulacra2 ")}{(dssim is null ? "" : "dssim ")}ssim");
        var csv = new StringBuilder("file,src_width,src_height,width,height,encoder,quality,bytes,ssimulacra2,dssim,ssim\n");

        foreach (var dir in options.ImagesDir.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var name = Path.GetRelativePath(Path.GetDirectoryName(dir.TrimEnd('/', '\\'))!, file).Replace('\\', '/');
                var data = await File.ReadAllBytesAsync(file);
                var intake = ImageIntake.Check(data, ImageLimits.Default);
                if (!intake.Accepted || intake.Frames > 1)
                {
                    continue;
                }

                var specs = new List<ResizeSpec>();
                if (Math.Max(intake.Width, intake.Height) <= MaxOwnSize)
                {
                    specs.Add(new ResizeSpec(null, null));
                }

                specs.AddRange(Widths.Where(w => w < Math.Max(intake.Width, intake.Height)).Select(w => new ResizeSpec(w, null, FitMode.Fit)));
                var seen = new HashSet<(int, int)>();
                foreach (var spec in specs)
                {
                    using var decoded = ImageDecoder.Decode(data, spec, sharpen: Light);
                    using var input = decoded.CopyMemory();
                    if (!seen.Add((input.Width, input.Height)))
                    {
                        continue;   // a portrait image that w=1200 or w=600 didn't shrink
                    }

                    using var reference = MetricImage.From(input, scratch);
                    Console.WriteLine($"{name} {input.Width}x{input.Height}");
                    foreach (var (encoder, qualities) in Sweeps)
                    {
                        foreach (var q in qualities)
                        {
                            var bytes = encoder.Encode(input, q);
                            using var distorted = MetricImage.Decode(bytes, scratch);
                            var a = s2?.Score(reference, distorted);
                            var b = dssim?.Score(reference, distorted);
                            var c = ssim.Score(reference, distorted);
                            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                                $"{name},{intake.Width},{intake.Height},{input.Width},{input.Height},{encoder.Name},{q},{bytes.Length},{a:0.###},{b:0.######},{c:0.#####}"));
                        }
                    }
                }
            }
        }

        Directory.Delete(scratch, recursive: true);
        var path = Path.Combine(options.OutDir, "quality-bar.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }
}
