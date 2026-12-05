using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetVips;
using PymPix.Core;
using PymPix.Core.Intake;
using PymPix.Core.Metrics;

namespace PymPix.Bench;

/// <summary>
/// Palette PNG (libvips pngsave with palette: libimagequant, then zlib) at several quantisation efforts and zlib
/// levels: encode time, bytes and score against the input. The API's <c>vips-png8</c> used effort 10 (the slowest)
/// until this sweep and now uses 7, with compression 9; libvips' defaults are effort 7 and compression 6.
/// Each image at its own size and, if wider, at 600 px as the API would resize it.
/// </summary>
internal static class PngEffortCommand
{
    private static readonly int[] Efforts = [1, 3, 5, 7, 10];
    private static readonly int[] Compressions = [6, 9];
    private const int Quality = 80, Width = 600, Repeats = 3;

    public static async Task<int> RunAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-png-effort", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        IQualityScorer scorer = options.NoSsimulacra2 ? new SsimScorer() : Ssimulacra2Scorer.TryCreate() as IQualityScorer ?? new SsimScorer();
        Console.WriteLine($"Scoring with {scorer.Name}; libvips concurrency {NetVips.NetVips.Concurrency}");
        var csv = new StringBuilder($"file,width,height,effort,compression,ms,bytes,{scorer.Name}\n");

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

                var sizes = new List<ResizeSpec> { new(null, null) };
                if (Math.Max(intake.Width, intake.Height) > Width)
                {
                    sizes.Add(new ResizeSpec(Width, null, FitMode.Fit));
                }

                foreach (var spec in sizes)
                {
                    using var decoded = ImageDecoder.Decode(data, spec);
                    using var input = decoded.CopyMemory();
                    using var reference = MetricImage.From(input, scratch);
                    Console.WriteLine($"{name} {input.Width}x{input.Height}");
                    foreach (var compression in Compressions)
                    {
                        foreach (var effort in Efforts)
                        {
                            var times = new double[Repeats];
                            byte[] bytes = [];
                            for (var i = 0; i < Repeats; i++)
                            {
                                var sw = Stopwatch.StartNew();
                                bytes = input.PngsaveBuffer(compression: compression, palette: true, q: Quality, effort: effort,
                                    keep: Enums.ForeignKeep.None);
                                times[i] = sw.Elapsed.TotalMilliseconds;
                            }

                            Array.Sort(times);
                            using var distorted = MetricImage.Decode(bytes, scratch);
                            var score = scorer.Score(reference, distorted);
                            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                                $"{name},{input.Width},{input.Height},{effort},{compression},{times[Repeats / 2]:0.0},{bytes.Length},{score:0.####}"));
                        }
                    }
                }
            }
        }

        Directory.Delete(scratch, recursive: true);
        var path = Path.Combine(options.OutDir, "png-effort.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }
}
