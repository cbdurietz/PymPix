using System.Globalization;
using System.Text;

namespace PymPix.Bench;

/// <summary>
/// Step 2 analysis of search CSVs: how the search behaves, what it saves over one fixed
/// quality setting, what choosing the format per image saves, and how metrics disagree.
/// </summary>
internal static class SearchAnalysis
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    private sealed record Row(
        string Image, string Encoder, string Metric, double Target, bool Reached, int Quality,
        long Bytes, int Encodes, double SearchMs, double? Ssim, double? Dssim, double? S2);

    public static string Build(string[] searchCsvs, string? sweepCsv)
    {
        var rows = searchCsvs.SelectMany(Csv.Read).Select(r => new Row(
            r["image"], r["encoder"], r["metric"], D(r["target"]), r["reached"] == "1", int.Parse(r["quality"], C),
            long.Parse(r["bytes"], C), int.Parse(r["encodes"], C), D(r["search_ms"]),
            Opt(r["ssim"]), Opt(r["dssim"]), Opt(r["ssimulacra2"]))).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# Quality search analysis");
        sb.AppendLine();
        sb.AppendLine(C, $"{rows.Select(r => r.Image).Distinct().Count()} images; search CSVs: {string.Join(", ", searchCsvs.Select(Path.GetFileName))}.");

        Behaviour(sb, rows);
        if (sweepCsv is not null)
        {
            VersusFixed(sb, rows, sweepCsv);
        }

        FormatChoice(sb, rows);
        CrossCheck(sb, rows);
        return sb.ToString();
    }

    private static void Behaviour(StringBuilder sb, List<Row> rows)
    {
        sb.AppendLine();
        sb.AppendLine("## Search behaviour");
        sb.AppendLine();
        sb.AppendLine("The chosen quality range shows how much the right setting varies between images.");
        sb.AppendLine();
        sb.AppendLine("| Metric | Target | Encoder | Reached | Quality: median (min–max) | Median encodes | Median search ms | Total KB |");
        sb.AppendLine("| --- | ---: | --- | ---: | --- | ---: | ---: | ---: |");
        foreach (var g in rows.GroupBy(r => (r.Metric, r.Target, r.Encoder)).OrderBy(g => g.Key.Metric).ThenBy(g => g.Key.Target).ThenBy(g => g.Key.Encoder))
        {
            var q = g.Select(r => (double)r.Quality).ToList();
            sb.AppendLine(C, $"| {g.Key.Metric} | {g.Key.Target} | {g.Key.Encoder} | {g.Count(r => r.Reached)}/{g.Count()} | {Median(q):0} ({q.Min():0}–{q.Max():0}) | {Median(g.Select(r => (double)r.Encodes)):0.#} | {Median(g.Select(r => r.SearchMs)):0} | {g.Sum(r => r.Bytes) / 1024.0:0} |");
        }
    }

    /// <summary>
    /// The fixed-quality alternative: the lowest single setting from the sweep that meets the
    /// target on every image (that can reach it at all), and the one that meets it on 90%.
    /// </summary>
    private static void VersusFixed(StringBuilder sb, List<Row> rows, string sweepCsv)
    {
        var sweep = Csv.Read(sweepCsv).Where(r => r["error"].Length == 0).ToList();

        sb.AppendLine();
        sb.AppendLine("## Search versus one fixed quality");
        sb.AppendLine();
        sb.AppendLine(C, $"Fixed settings come from the sweep in `{Path.GetFileName(sweepCsv)}`. **Fixed (all)** = lowest swept quality that meets the target on every image that can reach it; **fixed (90%)** = on at least 90% of them. Totals cover images where the search reached the target. Savings = 1 − search total / fixed total.");
        sb.AppendLine();
        sb.AppendLine("**Search vs best possible** = search total / total of the smallest passing file per image in the sweep: how close bisection gets to the optimum the sweep can see (above 1.00 = search files are larger).");
        sb.AppendLine();
        sb.AppendLine("| Metric | Target | Encoder | Fixed (all): q, total KB | Search total KB | Saving vs fixed (all) | Fixed (90%): q, total KB | Saving vs fixed (90%) | Images below target with fixed (90%) | Search vs best possible |");
        sb.AppendLine("| --- | ---: | --- | --- | ---: | ---: | --- | ---: | ---: | ---: |");

        foreach (var g in rows.Where(r => r.Metric is "ssim" or "ssimulacra2").GroupBy(r => (r.Metric, r.Target, r.Encoder)).OrderBy(g => g.Key.Metric).ThenBy(g => g.Key.Target).ThenBy(g => g.Key.Encoder))
        {
            var (metric, target, encoder) = g.Key;
            var column = metric;
            var byImage = sweep.Where(r => r["encoder"] == encoder && r[column].Length > 0)
                .GroupBy(r => r["image"])
                .ToDictionary(x => x.Key, x => x.ToDictionary(r => int.Parse(r["quality"], C), r => (Bytes: long.Parse(r["bytes"], C), Score: D(r[column]))));

            var images = g.Where(r => r.Reached && byImage.ContainsKey(r.Image)).Select(r => r.Image).ToList();
            var reachable = images.Where(i => byImage[i].Values.Any(v => v.Score >= target)).ToList();
            if (reachable.Count == 0)
            {
                continue;
            }

            var qualities = byImage[reachable[0]].Keys.Order().ToList();
            int? FixedQ(double share) => qualities
                .Where(q => reachable.Count(i => byImage[i].TryGetValue(q, out var v) && v.Score >= target) >= Math.Ceiling(share * reachable.Count))
                .Select(q => (int?)q).FirstOrDefault();

            var searchTotal = g.Where(r => reachable.Contains(r.Image)).Sum(r => r.Bytes);
            string Cell(int? q, out double? saving, out int below)
            {
                saving = null;
                below = 0;
                if (q is null) return "not reachable";
                var qq = q.Value;
                var total = reachable.Sum(i => byImage[i].TryGetValue(qq, out var v) ? v.Bytes : 0);
                saving = 1 - (double)searchTotal / total;
                below = reachable.Count(i => byImage[i].TryGetValue(qq, out var v) && v.Score < target);
                return string.Create(C, $"q{qq}, {total / 1024.0:0}");
            }

            var all = Cell(FixedQ(1.0), out var savingAll, out _);
            var p90 = Cell(FixedQ(0.9), out var saving90, out var below90);
            var oracle = reachable.Sum(i => byImage[i].Values.Where(v => v.Score >= target).Min(v => v.Bytes));
            sb.AppendLine(C, $"| {metric} | {target} | {encoder} | {all} | {searchTotal / 1024.0:0} | {Pct(savingAll)} | {p90} | {Pct(saving90)} | {below90}/{reachable.Count} | {(double)searchTotal / oracle:0.000} |");
        }
    }

    private static void FormatChoice(StringBuilder sb, List<Row> rows)
    {
        sb.AppendLine();
        sb.AppendLine("## Choosing the format per image");
        sb.AppendLine();
        sb.AppendLine("**Best per image** = smallest file among the encoders that reached the target. Compared with always using one encoder, over images where every encoder reached the target.");
        sb.AppendLine();
        sb.AppendLine("| Metric | Target | Best per image, total KB | Always (total KB, best-per-image saving) | Picks |");
        sb.AppendLine("| --- | ---: | ---: | --- | --- |");
        foreach (var g in rows.GroupBy(r => (r.Metric, r.Target)).OrderBy(g => g.Key.Metric).ThenBy(g => g.Key.Target))
        {
            var encoders = g.Select(r => r.Encoder).Distinct().Order().ToList();
            var complete = g.GroupBy(r => r.Image)
                .Where(i => i.Count(r => r.Reached) == encoders.Count)
                .ToList();
            if (complete.Count == 0)
            {
                continue;
            }

            var best = complete.Select(i => i.MinBy(r => r.Bytes)!).ToList();
            var bestTotal = best.Sum(r => r.Bytes);
            var always = string.Join("; ", encoders.Select(e =>
            {
                var total = complete.Sum(i => i.Single(r => r.Encoder == e).Bytes);
                return string.Create(C, $"{e} {total / 1024.0:0} ({Pct(1 - (double)bestTotal / total)})");
            }));
            var picks = string.Join(", ", best.GroupBy(r => r.Encoder).OrderByDescending(p => p.Count()).Select(p => $"{p.Key} {p.Count()}"));
            sb.AppendLine(C, $"| {g.Key.Metric} | {g.Key.Target} | {bestTotal / 1024.0:0} (n={complete.Count}) | {always} | {picks} |");
        }
    }

    private static void CrossCheck(StringBuilder sb, List<Row> rows)
    {
        sb.AppendLine();
        sb.AppendLine("## Metric cross-check");
        sb.AppendLine();
        sb.AppendLine("Files chosen by one metric, scored by all. If a metric is fair across formats, every encoder's files should land at similar scores on the other metrics. SSIM and SSIMULACRA2: higher is better; DSSIM: lower is better.");
        sb.AppendLine();
        sb.AppendLine("| Chosen by | Target | Encoder | Median SSIM | Median DSSIM | Median SSIMULACRA2 | Min SSIMULACRA2 |");
        sb.AppendLine("| --- | ---: | --- | ---: | ---: | ---: | ---: |");
        foreach (var g in rows.Where(r => r.Reached).GroupBy(r => (r.Metric, r.Target, r.Encoder)).OrderBy(g => g.Key.Metric).ThenBy(g => g.Key.Target).ThenBy(g => g.Key.Encoder))
        {
            string M(Func<Row, double?> f, string fmt) { var v = g.Select(f).Where(x => x is not null).Select(x => x!.Value).ToList(); return v.Count == 0 ? "–" : Median(v).ToString(fmt, C); }
            var s2 = g.Select(r => r.S2).Where(x => x is not null).Select(x => x!.Value).ToList();
            sb.AppendLine(C, $"| {g.Key.Metric} | {g.Key.Target} | {g.Key.Encoder} | {M(r => r.Ssim, "0.0000")} | {M(r => r.Dssim, "0.00000")} | {M(r => r.S2, "0.0")} | {(s2.Count == 0 ? "–" : s2.Min().ToString("0.0", C))} |");
        }
    }

    private static double D(string s) => double.Parse(s, C);

    private static double? Opt(string s) => s.Length == 0 ? null : D(s);

    private static string Pct(double? v) => v is null ? "–" : (v.Value * 100).ToString("0", C) + "%";

    private static double Median(IEnumerable<double> values)
    {
        var s = values.Order().ToArray();
        if (s.Length == 0) return double.NaN;
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }
}
