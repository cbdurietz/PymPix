using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetVips;
using PymPix.Core.Encoding;
using PymPix.Core.Metrics;
using PymPix.Core.Tools;

namespace PymPix.Bench;

/// <summary>
/// Step 4: what running a tool as a subprocess costs, split into process start, writing the
/// input file, and the work itself. Compares each external encoder and scorer with its
/// in-process counterpart at several output widths.
/// </summary>
internal static class OverheadCommand
{
    private sealed record Row(string Kind, string Name, int Width, int N, double MedianMs, double P95Ms);

    public static async Task<int> RunAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var rows = new List<Row>();
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-overhead", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        // 1. Process start: tools that exit at once.
        (string Tool, string[] Args)[] quick =
        [
            ("true", []),
            ("cjpeg", ["-version"]),
            ("cwebp", ["-version"]),
            ("avifenc", ["--version"]),
            ("dssim", ["--version"]),
            ("ssimulacra2_rs", ["--version"]),
        ];
        foreach (var (tool, toolArgs) in quick)
        {
            if (ToolLocator.Find(tool) is not { } exe)
            {
                Console.WriteLine($"  skip {tool}: not found");
                continue;
            }

            Time(() => ProcessRunner.Run(exe, toolArgs, TimeSpan.FromSeconds(10)), 5);
            rows.Add(Measure("spawn", tool, 0, 100, () => ProcessRunner.Run(exe, toolArgs, TimeSpan.FromSeconds(10))));
            Console.WriteLine($"  spawn {tool}: {rows[^1].MedianMs:0.00} ms");
        }

        if (ToolLocator.Find("true") is { } trueExe)
        {
            // Does start cost grow with the parent's memory (fork copies page tables)?
            var ballast = new byte[1536L * 1024 * 1024];
            for (long i = 0; i < ballast.LongLength; i += 4096)
            {
                ballast[i] = 1;
            }

            rows.Add(Measure("spawn-1.5GB-parent", "true", 0, 100, () => ProcessRunner.Run(trueExe, [], TimeSpan.FromSeconds(10))));
            Console.WriteLine($"  spawn true with 1.5 GB parent: {rows[^1].MedianMs:0.00} ms");
            GC.KeepAlive(ballast);
            ballast = null;
            GC.Collect();

            // Parallel throughput: 8 threads.
            var sw = Stopwatch.StartNew();
            Parallel.For(0, 800, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => ProcessRunner.Run(trueExe, [], TimeSpan.FromSeconds(10)));
            rows.Add(new Row("spawn-parallel8", "true", 0, 800, sw.Elapsed.TotalMilliseconds / 800, 0));
            Console.WriteLine($"  spawn true x8 parallel: {800 / sw.Elapsed.TotalSeconds:0} starts/s");
        }

        // 2. Encoders and scorers per output width.
        var sources = ReferenceLoader.FindImages(options.ImagesDir);
        var all = EncoderCatalog.All().Where(e => e.UnavailableReason is null).ToDictionary(e => e.Name);
        (string BuiltIn, string External)[] pairs = [("vips-jpeg", "mozjpeg"), ("vips-webp", "cwebp"), ("vips-avif", "avifenc")];
        var dssim = DssimScorer.TryCreate();
        var s2 = Ssimulacra2Scorer.TryCreate();
        var ssim = new SsimScorer();

        foreach (var width in new[] { 256, 800, 1600 })
        {
            var samples = new Dictionary<(string Kind, string Name), List<double>>();
            void Add(string kind, string name, double ms)
            {
                if (!samples.TryGetValue((kind, name), out var list))
                {
                    samples[(kind, name)] = list = [];
                }

                list.Add(ms);
            }

            foreach (var source in sources)
            {
                using var reference = ReferenceLoader.Load(source, width);
                if (reference.Width < width)
                {
                    continue;
                }

                Console.WriteLine($"  {width}px {Path.GetFileName(source)}");

                // What an external tool needs first: the pixels as a file.
                Add("write-input", "png-c1", Median(3, () =>
                {
                    var p = Path.Combine(scratch, "in.png");
                    reference.Pngsave(p, compression: 1, keep: Enums.ForeignKeep.None);
                    File.Delete(p);
                }));

                foreach (var (builtIn, external) in pairs)
                {
                    if (all.TryGetValue(builtIn, out var b) && all.TryGetValue(external, out var x))
                    {
                        Add("encode", builtIn, Median(3, () => b.Encode(reference, 75)));
                        Add("encode", external, Median(3, () => x.Encode(reference, 75)));
                    }
                }

                // Scoring one probe: reference already prepared, as in the search.
                var encoded = all["vips-webp"].Encode(reference, 75);
                using var refMetric = MetricImage.From(reference, scratch);
                _ = refMetric.PngPath;
                Add("score", "ssim (in-process)", Median(3, () => { using var d = MetricImage.Decode(encoded, scratch); ssim.Score(refMetric, d); }));
                if (dssim is not null)
                {
                    Add("score", "dssim (CLI)", Median(3, () => { using var d = MetricImage.Decode(encoded, scratch); dssim.Score(refMetric, d); }));
                }

                if (s2 is not null)
                {
                    Add("score", "ssimulacra2 (CLI)", Median(3, () => { using var d = MetricImage.Decode(encoded, scratch); s2.Score(refMetric, d); }));
                }

                Add("score-part", "decode + png write", Median(3, () => { using var d = MetricImage.Decode(encoded, scratch); _ = d.PngPath; }));
            }

            foreach (var ((kind, name), list) in samples)
            {
                list.Sort();
                rows.Add(new Row(kind, name, width, list.Count, Percentile(list, 0.5), Percentile(list, 0.95)));
            }
        }

        Directory.Delete(scratch, recursive: true);

        var csv = new StringBuilder("kind,name,width,n,median_ms,p95_ms\n");
        foreach (var r in rows)
        {
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{r.Kind},{r.Name},{r.Width},{r.N},{r.MedianMs:0.000},{r.P95Ms:0.000}"));
        }

        await File.WriteAllTextAsync(Path.Combine(options.OutDir, "overhead.csv"), csv.ToString());
        await File.WriteAllTextAsync(Path.Combine(options.OutDir, "overhead-summary.md"), Summarize(rows));
        Console.WriteLine(Summarize(rows));
        return 0;
    }

    private static string Summarize(List<Row> rows)
    {
        var sb = new StringBuilder("# Subprocess overhead\n\n## Process start (median / p95 ms)\n\n| Tool | Median | p95 |\n| --- | ---: | ---: |\n");
        foreach (var r in rows.Where(r => r.Kind.StartsWith("spawn", StringComparison.Ordinal)))
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {r.Kind} {r.Name} | {r.MedianMs:0.00} | {r.P95Ms:0.00} |"));
        }

        sb.AppendLine("\n## Per output width (median ms over images; each image = median of 3)\n");
        sb.AppendLine("| Kind | Name | 256 px | 800 px | 1600 px |\n| --- | --- | ---: | ---: | ---: |");
        foreach (var g in rows.Where(r => r.Width > 0).GroupBy(r => (r.Kind, r.Name)))
        {
            string Cell(int w) => g.FirstOrDefault(r => r.Width == w) is { } r
                ? string.Create(CultureInfo.InvariantCulture, $"{r.MedianMs:0.0} (n={r.N})")
                : "–";
            sb.AppendLine($"| {g.Key.Kind} | {g.Key.Name} | {Cell(256)} | {Cell(800)} | {Cell(1600)} |");
        }

        return sb.ToString();
    }

    private static Row Measure(string kind, string name, int width, int n, Action action)
    {
        var list = new List<double>(n);
        for (var i = 0; i < n; i++)
        {
            list.Add(Time(action, 1));
        }

        list.Sort();
        return new Row(kind, name, width, n, Percentile(list, 0.5), Percentile(list, 0.95));
    }

    private static double Median(int n, Action action)
    {
        var list = Enumerable.Range(0, n).Select(_ => Time(action, 1)).Order().ToList();
        return list[list.Count / 2];
    }

    private static double Time(Action action, int n)
    {
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < n; i++)
        {
            action();
        }

        return sw.Elapsed.TotalMilliseconds / n;
    }

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}
