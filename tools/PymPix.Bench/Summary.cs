using System.Globalization;
using System.Text;
using PymPix.Core.Encoding;

namespace PymPix.Bench;

/// <summary>
/// Turns the quality sweep into "bytes needed to reach score T" per image and encoder
/// (linear interpolation between the two qualities that bracket T), then compares
/// each encoder with its format's baseline as the median per-image size ratio.
/// </summary>
internal static class Summary
{
    public static string Build(IReadOnlyList<BenchRow> rows, bool useSsimulacra2, double[] targets, IReadOnlyList<IImageEncoder> encoders)
    {
        var c = CultureInfo.InvariantCulture;
        var metricName = useSsimulacra2 ? "SSIMULACRA2" : "SSIM (luma)";
        Func<BenchRow, double?> score = useSsimulacra2 ? r => r.Ssimulacra2 : r => r.Ssim;

        var ok = rows.Where(r => r.Error is null && score(r) is not null).ToList();
        var images = ok.Select(r => r.Image).Distinct().Count();

        var sb = new StringBuilder();
        sb.AppendLine("# Benchmark summary");
        sb.AppendLine();
        sb.AppendLine(c, $"{images} images, metric {metricName}, {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.");
        sb.AppendLine();
        sb.AppendLine("**Bytes at target** = median over images of the interpolated file size needed to reach the score.");
        sb.AppendLine("**vs baseline** = median over images of (encoder bytes / baseline bytes) at that score; below 1.00 means smaller.");
        sb.AppendLine("Images where the target lies outside the quality sweep are left out of that cell; n shows how many remain, and the table at the end says why.");
        sb.AppendLine();

        // (image, encoder) -> interpolated bytes per target
        var atTarget = ok
            .GroupBy(r => (r.Image, r.Encoder))
            .ToDictionary(
                g => g.Key,
                g => targets.Select(t => Interpolate(g.OrderBy(r => r.Quality).ToList(), score, t)).ToArray());

        var header = new StringBuilder("| Format | Encoder | Median encode ms |");
        var divider = new StringBuilder("| --- | --- | ---: |");
        foreach (var t in targets)
        {
            header.Append(c, $" Bytes @ {t} | vs baseline @ {t} |");
            divider.Append(" ---: | ---: |");
        }

        sb.AppendLine(header.ToString());
        sb.AppendLine(divider.ToString());

        foreach (var format in Enum.GetValues<OutputFormat>())
        {
            var baseline = EncoderCatalog.BaselineFor(format);
            foreach (var encoder in encoders.Where(e => e.Format == format && !e.IsLossless))
            {
                var encRows = ok.Where(r => r.Encoder == encoder.Name).ToList();
                if (encRows.Count == 0)
                {
                    continue;
                }

                var line = new StringBuilder();
                line.Append(c, $"| {format} | {encoder.Name}{(encoder.Name == baseline ? " (baseline)" : "")} | {Median(encRows.Select(r => r.EncodeMs)):0} |");

                for (var ti = 0; ti < targets.Length; ti++)
                {
                    var sizes = atTarget.Where(kv => kv.Key.Encoder == encoder.Name && kv.Value[ti] is not null)
                        .Select(kv => kv.Value[ti]!.Value).ToList();
                    var ratios = atTarget.Where(kv => kv.Key.Encoder == encoder.Name && kv.Value[ti] is not null)
                        .Select(kv => atTarget.TryGetValue((kv.Key.Image, baseline), out var b) && b[ti] is { } bb
                            ? kv.Value[ti]!.Value / bb
                            : (double?)null)
                        .Where(r => r is not null).Select(r => r!.Value).ToList();

                    line.Append(sizes.Count == 0 ? " – |" : string.Create(c, $" {Median(sizes):0} (n={sizes.Count}) |"));
                    line.Append(encoder.Name == baseline || ratios.Count == 0
                        ? " – |"
                        : string.Create(c, $" {Median(ratios):0.00} (n={ratios.Count}) |"));
                }

                sb.AppendLine(line.ToString());
            }
        }

        var lossless = encoders.Where(e => e.IsLossless && ok.Any(r => r.Encoder == e.Name)).ToList();
        if (lossless.Count > 0)
        {
            // Smallest lossy file per image at the highest target: what lossless has to beat.
            var top = targets.Length - 1;
            var lossyNames = encoders.Where(e => !e.IsLossless).Select(e => e.Name).ToHashSet();
            var bestLossy = atTarget
                .Where(kv => lossyNames.Contains(kv.Key.Encoder) && kv.Value[top] is not null)
                .GroupBy(kv => kv.Key.Image)
                .ToDictionary(g => g.Key, g => g.Min(kv => kv.Value[top]!.Value));

            sb.AppendLine();
            sb.AppendLine("## Lossless");
            sb.AppendLine();
            sb.AppendLine(c, $"**vs best lossy** = median over images of (lossless bytes / smallest lossy file reaching {targets[top]}); below 1.00 means lossless is smaller than any lossy option at that score.");
            sb.AppendLine();
            sb.AppendLine(c, $"| Encoder | Median bytes | Median encode ms | vs best lossy @ {targets[top]} |");
            sb.AppendLine("| --- | ---: | ---: | ---: |");
            foreach (var encoder in lossless)
            {
                var encRows = ok.Where(r => r.Encoder == encoder.Name).ToList();
                var ratios = encRows.Where(r => bestLossy.ContainsKey(r.Image))
                    .Select(r => r.Bytes / bestLossy[r.Image]).ToList();
                sb.AppendLine(c, $"| {encoder.Name} | {Median(encRows.Select(r => (double)r.Bytes)):0} | {Median(encRows.Select(r => r.EncodeMs)):0} | {(ratios.Count == 0 ? "–" : string.Create(c, $"{Median(ratios):0.00} (n={ratios.Count})"))} |");
            }
        }

        // Why cells have fewer images than the run: target outside the swept quality range.
        var misses = new List<string>();
        foreach (var encoder in encoders.Where(e => !e.IsLossless))
        {
            var groups = ok.Where(r => r.Encoder == encoder.Name).GroupBy(r => r.Image).ToList();
            for (var ti = 0; ti < targets.Length; ti++)
            {
                var t = targets[ti];
                var above = groups.Count(g => score(g.MinBy(r => r.Quality)!) >= t);
                var never = groups.Count(g => score(g.MaxBy(r => r.Quality)!) < t);
                if (above + never > 0)
                {
                    misses.Add(string.Create(c,
                        $"| {encoder.Name} | {t} | {above} | {never} |"));
                }
            }
        }

        if (misses.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Images outside the quality sweep");
            sb.AppendLine();
            sb.AppendLine("| Encoder | Target | Already above at lowest quality | Not reached at highest quality |");
            sb.AppendLine("| --- | ---: | ---: | ---: |");
            misses.ForEach(m => sb.AppendLine(m));
        }

        var errors = rows.Where(r => r.Error is not null).GroupBy(r => (r.Encoder, r.Error)).ToList();
        if (errors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Errors");
            sb.AppendLine();
            foreach (var g in errors)
            {
                sb.AppendLine(c, $"- {g.Key.Encoder} ({g.Count()}×): {g.Key.Error}");
            }
        }

        return sb.ToString();
    }

    private static double? Interpolate(List<BenchRow> byQuality, Func<BenchRow, double?> score, double target)
    {
        for (var i = 0; i + 1 < byQuality.Count; i++)
        {
            var lo = byQuality[i];
            var hi = byQuality[i + 1];
            var sLo = score(lo)!.Value;
            var sHi = score(hi)!.Value;
            if (sLo < target && sHi >= target)
            {
                var f = sHi == sLo ? 1.0 : (target - sLo) / (sHi - sLo);
                return lo.Bytes + f * (hi.Bytes - lo.Bytes);
            }
        }

        return null;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            return double.NaN;
        }

        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
