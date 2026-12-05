using System.Globalization;
using NetVips;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Metrics;
using PymPix.Core.Search;

namespace PymPix.Bench;

/// <summary>
/// Step 2: run a quality search per image × encoder × target, driven by one metric,
/// and score each chosen file with every available metric so they can be compared.
/// </summary>
internal static class SearchCommand
{
    public const string CsvHeader =
        "image,width,height,encoder,format,metric,target,tolerance,reached,quality,bytes,encodes,encode_ms,search_ms,ssim,dssim,ssimulacra2,probes";

    public static async Task<int> RunAsync(BenchOptions options, IReadOnlyList<string> sources, IReadOnlyList<IImageEncoder> encoders)
    {
        var scorers = new List<IQualityScorer> { new SsimScorer() };
        if (DssimScorer.TryCreate() is { } dssim) scorers.Add(dssim);
        if (!options.NoSsimulacra2 && Ssimulacra2Scorer.TryCreate() is { } s2) scorers.Add(s2);

        var metricName = options.SearchMetric ?? (scorers.Any(s => s.Name == "ssimulacra2") ? "ssimulacra2" : "ssim");
        var driver = scorers.SingleOrDefault(s => s.Name == metricName);
        if (driver is null)
        {
            Console.Error.WriteLine($"Metric {metricName} not available (have: {string.Join(", ", scorers.Select(s => s.Name))})");
            return 1;
        }

        var targets = options.Targets ?? DefaultTargets(metricName);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  search by {metricName}, targets {string.Join(", ", targets.Select(t => t.ToString(CultureInfo.InvariantCulture)))}, tolerance {options.Tolerance}, q {options.QMin}-{options.QMax}"));
        Console.WriteLine($"  score chosen files with {string.Join(", ", scorers.Select(s => s.Name))}");

        Directory.CreateDirectory(options.OutDir);
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-search", Guid.NewGuid().ToString("N"));
        var csvPath = Path.Combine(options.OutDir, $"search-{metricName}.csv");
        var c = CultureInfo.InvariantCulture;

        await using (var csv = new StreamWriter(csvPath))
        {
            await csv.WriteLineAsync(CsvHeader);
            for (var si = 0; si < sources.Count; si++)
            {
                var name = Path.GetRelativePath(options.ImagesDir, sources[si]).Replace('\\', '/');
                Console.WriteLine($"[{si + 1}/{sources.Count}] {name}");

                Image reference;
                try
                {
                    reference = ReferenceLoader.Load(sources[si], options.Width);
                }
                catch (VipsException ex)
                {
                    Console.WriteLine($"  load failed: {ex.Message.Split('\n')[0]}");
                    continue;
                }

                using var referenceMetric = MetricImage.From(reference, scratch);

                foreach (var encoder in encoders)
                {
                    foreach (var target in targets)
                    {
                        SearchResult result;
                        try
                        {
                            result = QualitySearch.Bisect(
                                encoder,
                                reference,
                                bytes =>
                                {
                                    using var distorted = MetricImage.Decode(bytes, scratch);
                                    return driver.Score(referenceMetric, distorted);
                                },
                                s => driver.Meets(s, target),
                                options.QMin,
                                options.QMax,
                                options.Tolerance);
                        }
                        catch (Exception ex) when (ex is VipsException or InvalidOperationException or TimeoutException or FormatException)
                        {
                            Console.WriteLine($"  {encoder.Name} @ {target}: {ex.Message.Split('\n')[0]}");
                            continue;
                        }

                        // Score the chosen file with every metric (the driver's score is recomputed; cheap and consistent).
                        var scores = new Dictionary<string, double>();
                        using (var chosen = MetricImage.Decode(result.Bytes, scratch))
                        {
                            foreach (var scorer in scorers)
                            {
                                scores[scorer.Name] = scorer.Score(referenceMetric, chosen);
                            }
                        }

                        string Fmt(string metric, string format) => scores.TryGetValue(metric, out var v) ? v.ToString(format, c) : "";
                        var probes = string.Join(' ', result.Probes.Select(p => string.Create(c, $"{p.Quality}:{p.Bytes}:{p.Score:0.####}")));

                        await csv.WriteLineAsync(string.Join(',',
                            name, reference.Width.ToString(c), reference.Height.ToString(c),
                            encoder.Name, encoder.Format.ToString().ToLowerInvariant(),
                            metricName, target.ToString(c), options.Tolerance.ToString(c),
                            result.Reached ? "1" : "0", result.Quality.ToString(c), result.Bytes.LongLength.ToString(c),
                            result.Encodes.ToString(c),
                            result.EncodeTime.TotalMilliseconds.ToString("0.0", c),
                            result.Elapsed.TotalMilliseconds.ToString("0.0", c),
                            Fmt("ssim", "0.000000"), Fmt("dssim", "0.000000"), Fmt("ssimulacra2", "0.00"),
                            probes));
                    }
                }

                await csv.FlushAsync();
                reference.Dispose();
            }
        }

        if (Directory.Exists(scratch))
        {
            Directory.Delete(scratch, recursive: true);
        }

        Console.WriteLine($"  {csvPath}");
        return 0;
    }

    public static double[] DefaultTargets(string metric) => metric switch
    {
        "ssimulacra2" => [60, 70, 80],
        "dssim" => [0.004, 0.002, 0.001],
        _ => [0.95, 0.97, 0.99],
    };
}
