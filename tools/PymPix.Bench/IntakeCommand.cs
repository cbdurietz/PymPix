using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetVips;
using PymPix.Core.Diagnostics;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;
using PymPix.Core.Metrics;

namespace PymPix.Bench;

/// <summary>
/// Step 3: push every file in a folder through intake → decode → downscale → encode,
/// recording the outcome, time and peak memory; or compare decode strategies.
/// </summary>
internal static class IntakeCommand
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    private static readonly string[] Skip = [".json", ".txt", ".md"];

    private sealed record Outcome(string File, string Folder, long Bytes, string Stage, string Code, string Detail,
        string Format, int Width, int Height, int Frames, double Ms, long? PeakDelta);

    public static async Task<int> RunIntakeAsync(BenchOptions options)
    {
        LoaderPolicy.ApplyDefault();
        var limits = ImageLimits.Default with { FailOn = options.FailOn };
        if (options.MaxPixels is { } maxPixels)
        {
            limits = limits with { MaxPixels = maxPixels, MaxTotalPixels = Math.Max(limits.MaxTotalPixels, maxPixels), MaxDimension = int.MaxValue };
        }

        var width = options.Width ?? 1600;
        var encoder = new VipsWebpEncoder();
        // A single file is allowed, so each image can be measured in its own process.
        var single = File.Exists(options.ImagesDir);
        var root = single ? Path.GetDirectoryName(Path.GetFullPath(options.ImagesDir))! : options.ImagesDir;
        List<string> files = single
            ? [options.ImagesDir]
            : Directory.EnumerateFiles(options.ImagesDir, "*", SearchOption.AllDirectories)
                .Where(f => !Skip.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Order().ToList();

        // Warm up JIT and libvips on a small image, so the first measured file is not penalised.
        using (var warm = Image.Black(256, 256, bands: 3).Cast(Enums.BandFormat.Uchar))
        {
            var warmJpeg = warm.JpegsaveBuffer();
            using var warmed = ImageDecoder.DecodeToWidth(warmJpeg, 128, options.Strategy, limits.FailOn);
            encoder.Encode(warmed, 75);
            ImageIntake.Check(warmJpeg, limits);
        }

        Console.WriteLine($"  {files.Count} files, limits {limits}, strategy {options.Strategy}, width {width}");
        Console.WriteLine($"  peak memory: {(PeakMemory.IsSupported ? "VmHWM" : "not supported on this OS")}");
        Directory.CreateDirectory(options.OutDir);

        var outcomes = new List<Outcome>();
        await using (var csv = new StreamWriter(Path.Combine(options.OutDir, "intake.csv")))
        {
            await csv.WriteLineAsync("file,folder,bytes,stage,code,detail,format,width,height,frames,ms,peak_delta_mb");
            for (var i = 0; i < files.Count; i++)
            {
                var rel = Path.GetRelativePath(root, files[i]).Replace('\\', '/');
                // Printed and flushed first: if a decoder crashes the process, the log names the file.
                Console.WriteLine($"[{i + 1}/{files.Count}] {rel}");
                Console.Out.Flush();

                var outcome = ProcessOne(files[i], rel, limits, width, options.Strategy, encoder);
                outcomes.Add(outcome);
                await csv.WriteLineAsync(string.Join(',', Q(outcome.File), Q(outcome.Folder), outcome.Bytes.ToString(C), outcome.Stage, outcome.Code,
                    Q(outcome.Detail), outcome.Format, outcome.Width.ToString(C), outcome.Height.ToString(C), outcome.Frames.ToString(C),
                    outcome.Ms.ToString("0.0", C), outcome.PeakDelta is { } p ? (p / 1048576.0).ToString("0.0", C) : ""));
                await csv.FlushAsync();
            }
        }

        await File.WriteAllTextAsync(Path.Combine(options.OutDir, "intake-summary.md"), Summarize(outcomes, limits, options.Strategy, width));
        Console.WriteLine($"  {Path.Combine(options.OutDir, "intake-summary.md")}");
        return 0;
    }

    private static Outcome ProcessOne(string path, string rel, ImageLimits limits, int width, DecodeStrategy strategy, IImageEncoder encoder)
    {
        var folder = rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : ".";
        var data = File.ReadAllBytes(path);
        var before = PeakMemory.Reset();
        var sw = Stopwatch.StartNew();

        Outcome Done(string stage, string code, string detail, IntakeResult? r = null) =>
            new(rel, folder, data.LongLength, stage, code, detail, (r?.Format ?? FormatSniffer.Detect(data)).ToString(),
                r?.Width ?? 0, r?.Height ?? 0, r?.Frames ?? 0, sw.Elapsed.TotalMilliseconds,
                PeakMemory.Peak() is { } peak && before is { } b ? peak - b : null);

        IntakeResult intake;
        try
        {
            intake = ImageIntake.Check(data, limits);
        }
        catch (Exception ex)
        {
            return Done("intake", "Exception", $"{ex.GetType().Name}: {ImageIntakeFirstLine(ex)}");
        }

        if (!intake.Accepted)
        {
            return Done("intake", intake.Error.ToString(), intake.Detail ?? "", intake);
        }

        try
        {
            using var img = ImageDecoder.DecodeToWidth(data, width, strategy, limits.FailOn);
            var bytes = encoder.Encode(img, 75);
            return Done("done", "Ok", string.Create(C, $"{img.Width}x{img.Height} -> {bytes.Length} bytes"), intake);
        }
        catch (VipsException ex)
        {
            return Done("decode", IntakeError.Corrupt.ToString(), ImageIntakeFirstLine(ex), intake);
        }
        catch (Exception ex)
        {
            return Done("decode", "Exception", $"{ex.GetType().Name}: {ImageIntakeFirstLine(ex)}", intake);
        }
    }

    private static string Summarize(List<Outcome> outcomes, ImageLimits limits, DecodeStrategy strategy, int width)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Intake summary");
        sb.AppendLine();
        sb.AppendLine(C, $"{outcomes.Count} files, strategy {strategy}, width {width}, fail-on {limits.FailOn}. Limits: {limits.MaxBytes / 1048576} MiB, {limits.MaxPixels / 1e6:0} MP per frame, {limits.MaxDimension} px per side, {limits.MaxFrames} frames, {limits.MaxTotalPixels / 1e6:0} MP over all frames.");
        sb.AppendLine();
        sb.AppendLine("## Outcomes per folder");
        sb.AppendLine();
        var codes = outcomes.Select(o => o.Code).Distinct().OrderBy(c => c == "Ok" ? "" : c).ToList();
        sb.AppendLine("| Folder | Files | " + string.Join(" | ", codes) + " |");
        sb.AppendLine("| --- | ---: | " + string.Join(" | ", codes.Select(_ => "---:")) + " |");
        foreach (var g in outcomes.GroupBy(o => o.Folder).OrderBy(g => g.Key))
        {
            sb.AppendLine(string.Create(C, $"| {g.Key} | {g.Count()} | ") + string.Join(" | ", codes.Select(c => g.Count(o => o.Code == c).ToString(C))) + " |");
        }

        sb.AppendLine();
        sb.AppendLine("## Rejections and failures, grouped by reason");
        sb.AppendLine();
        sb.AppendLine("| Stage | Code | Reason (first 100 chars) | Files | Example |");
        sb.AppendLine("| --- | --- | --- | ---: | --- |");
        foreach (var g in outcomes.Where(o => o.Code != "Ok")
                     .GroupBy(o => (o.Stage, o.Code, Reason: Normalize(o.Detail)))
                     .OrderBy(g => g.Key.Stage).ThenBy(g => g.Key.Code).ThenByDescending(g => g.Count()))
        {
            sb.AppendLine(C, $"| {g.Key.Stage} | {g.Key.Code} | {Escape(g.Key.Reason)} | {g.Count()} | {Escape(g.First().File)} |");
        }

        var measured = outcomes.Where(o => o.PeakDelta is not null && o.Code == "Ok").ToList();
        if (measured.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Heaviest accepted files (peak memory above the level before the file)");
            sb.AppendLine();
            sb.AppendLine("| File | Size | Frames | Peak MB | MB per MP | ms |");
            sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: |");
            foreach (var o in measured.OrderByDescending(o => o.PeakDelta).Take(12))
            {
                var mp = (double)o.Width * o.Height * Math.Max(1, o.Frames) / 1e6;
                sb.AppendLine(C, $"| {Escape(o.File)} | {o.Width}x{o.Height} | {o.Frames} | {o.PeakDelta!.Value / 1048576.0:0} | {(mp > 0 ? o.PeakDelta.Value / 1048576.0 / mp : 0):0.0} | {o.Ms:0} |");
            }
        }

        return sb.ToString();
    }

    // ---- decode strategy comparison ------------------------------------------------

    public static async Task<int> RunDecodeCompareAsync(BenchOptions options)
    {
        LoaderPolicy.ApplyDefault();
        var width = options.Width ?? 1600;
        var sources = ReferenceLoader.FindImages(options.ImagesDir);
        var s2 = options.NoSsimulacra2 ? null : Ssimulacra2Scorer.TryCreate();
        var ssim = new SsimScorer();
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-decode", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(options.OutDir);

        var rows = new List<(string Image, int Mp10, DecodeStrategy Strategy, double Ms, long? Peak, double? Ssim, double? S2)>();
        await using (var csv = new StreamWriter(Path.Combine(options.OutDir, "decode.csv")))
        {
            await csv.WriteLineAsync("image,source_mp,strategy,ms,peak_delta_mb,ssim_vs_full,ssimulacra2_vs_full");
            foreach (var path in sources)
            {
                var rel = Path.GetRelativePath(options.ImagesDir, path).Replace('\\', '/');
                Console.WriteLine(rel);
                var data = File.ReadAllBytes(path);
                var intake = ImageIntake.Check(data, ImageLimits.Default with { MaxPixels = long.MaxValue, MaxDimension = int.MaxValue, MaxTotalPixels = long.MaxValue });
                if (!intake.Accepted)
                {
                    Console.WriteLine($"  skipped: {intake.Error} {intake.Detail}");
                    continue;
                }

                var mp = (double)intake.Width * intake.Height / 1e6;
                MetricImage? fullMetric = null;
                foreach (var strategy in Enum.GetValues<DecodeStrategy>())
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    var before = PeakMemory.Reset();
                    var sw = Stopwatch.StartNew();
                    using var img = ImageDecoder.DecodeToWidth(data, width, strategy);
                    var ms = sw.Elapsed.TotalMilliseconds;
                    var peak = PeakMemory.Peak() is { } p && before is { } b ? p - b : (long?)null;

                    double? ssimScore = null, s2Score = null;
                    if (strategy == DecodeStrategy.Full)
                    {
                        fullMetric = MetricImage.From(img, scratch);
                    }
                    else if (fullMetric is not null && img.Width == fullMetric.Image.Width && img.Height == fullMetric.Image.Height)
                    {
                        using var m = MetricImage.From(img, scratch);
                        ssimScore = ssim.Score(fullMetric, m);
                        s2Score = s2?.Score(fullMetric, m);
                    }

                    rows.Add((rel, (int)Math.Round(mp * 10), strategy, ms, peak, ssimScore, s2Score));
                    await csv.WriteLineAsync(string.Join(',', Q(rel), mp.ToString("0.0", C), strategy, ms.ToString("0", C),
                        peak is { } pk ? (pk / 1048576.0).ToString("0.0", C) : "", ssimScore?.ToString("0.0000", C) ?? "", s2Score?.ToString("0.00", C) ?? ""));
                }

                fullMetric?.Dispose();
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("# Decode strategy comparison");
        sb.AppendLine();
        sb.AppendLine(C, $"Downscale to {width} px wide. Peak = resident memory high-water mark above the level before the decode. Similarity is measured against the Full strategy's output.");
        sb.AppendLine();
        sb.AppendLine("| Image | Source MP | Full: ms / peak MB | ThumbnailLinear: ms / peak MB / SSIMULACRA2 | Thumbnail: ms / peak MB / SSIMULACRA2 |");
        sb.AppendLine("| --- | ---: | --- | --- | --- |");
        foreach (var g in rows.GroupBy(r => r.Image))
        {
            string Cell(DecodeStrategy s)
            {
                var r = g.FirstOrDefault(x => x.Strategy == s);
                if (r.Image is null) return "–";
                var peak = r.Peak is { } p ? (p / 1048576.0).ToString("0", C) : "?";
                var sim = s == DecodeStrategy.Full ? "" : " / " + (r.S2?.ToString("0.0", C) ?? r.Ssim?.ToString("0.000", C) ?? "–");
                return string.Create(C, $"{r.Ms:0} / {peak}{sim}");
            }

            sb.AppendLine(C, $"| {Escape(g.Key)} | {g.First().Mp10 / 10.0:0.0} | {Cell(DecodeStrategy.Full)} | {Cell(DecodeStrategy.ThumbnailLinear)} | {Cell(DecodeStrategy.Thumbnail)} |");
        }

        await File.WriteAllTextAsync(Path.Combine(options.OutDir, "decode-summary.md"), sb.ToString());
        if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        Console.WriteLine($"  {Path.Combine(options.OutDir, "decode-summary.md")}");
        return 0;
    }

    private static string ImageIntakeFirstLine(Exception ex) =>
        ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? ex.GetType().Name;

    /// <summary>Strip file paths and numbers so similar errors group together.</summary>
    private static string Normalize(string detail)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(detail, @"\d+", "#");
        return s.Length > 100 ? s[..100] : s;
    }

    private static string Escape(string s) => s.Replace("|", "\\|");

    private static string Q(string value) =>
        value.Contains(',') || value.Contains('"') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
