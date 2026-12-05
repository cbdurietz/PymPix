using System.Diagnostics;
using NetVips;
using PymPix.Bench;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Metrics;

var options = BenchOptions.Parse(args, out var parseError);
if (options is null)
{
    if (parseError is not null)
    {
        Console.Error.WriteLine(parseError);
    }

    Console.WriteLine(BenchOptions.Usage);
    return parseError is null ? 0 : 2;
}

if (options.AnalyzeCsvs is { } searchCsvs)
{
    var outDir = options.OutDir == "bench-out" ? Path.GetDirectoryName(Path.GetFullPath(searchCsvs[0]))! : options.OutDir;
    var path = Path.Combine(outDir, "search-analysis.md");
    await File.WriteAllTextAsync(path, SearchAnalysis.Build(searchCsvs, options.SweepCsv));
    Console.WriteLine(path);
    return 0;
}

if (options.SummarizeCsv is { } csvIn)
{
    var loadedRows = File.ReadLines(csvIn).Skip(1).Where(l => l.Length > 0).Select(BenchRow.FromCsv).ToList();
    var names = loadedRows.Select(r => r.Encoder).ToHashSet();
    var usedEncoders = EncoderCatalog.All().Where(e => names.Contains(e.Name)).ToList();
    var hasS2 = loadedRows.Any(r => r.Ssimulacra2 is not null);
    var outDir = options.OutDir == "bench-out" ? Path.GetDirectoryName(Path.GetFullPath(csvIn))! : options.OutDir;
    var path = Path.Combine(outDir, "summary.md");
    await File.WriteAllTextAsync(path, Summary.Build(loadedRows, hasS2, options.Targets ?? (hasS2 ? [60, 70, 80] : [0.95, 0.97, 0.99]), usedEncoders));
    Console.WriteLine(path);
    return 0;
}

if (options.LoadUrl is not null)
{
    return await LoadCommand.RunAsync(options);
}

// No operation cache: every encode should do the full work, so timings are honest.
Cache.Max = 0;

if (options.Strip)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await StripCommand.RunAsync(options);
}

if (options.QualityBar)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await QualityBarCommand.RunAsync(options);
}

if (options.PngEffort)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await PngEffortCommand.RunAsync(options);
}

if (options.SharpenSearch)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await SharpenCommand.RunSearchAsync(options);
}

if (options.Sharpen)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await SharpenCommand.RunAsync(options);
}

if (options.Crop)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await CropCommand.RunAsync(options);
}

if (options.StripWebp)
{
    PymPix.Core.Intake.LoaderPolicy.ApplyDefault();
    return await WebpStripCommand.RunAsync(options);
}

if (options.Overhead)
{
    return await OverheadCommand.RunAsync(options);
}

if (options.Intake)
{
    return await IntakeCommand.RunIntakeAsync(options);
}

if (options.DecodeCompare)
{
    return await IntakeCommand.RunDecodeCompareAsync(options);
}

var sources = ReferenceLoader.FindImages(options.ImagesDir);

if (sources.Count == 0)
{
    Console.Error.WriteLine($"No images found in {options.ImagesDir}");
    return 1;
}

var encoders = new List<IImageEncoder>();
Console.WriteLine($"libvips {NetVips.NetVips.Version(0)}.{NetVips.NetVips.Version(1)}.{NetVips.NetVips.Version(2)}");
// Search defaults to the built-in lossy encoders: step 1 showed the external tools add nothing.
var wanted = options.Encoders ?? (options.Search ? ["vips-jpeg", "vips-webp", "vips-avif"] : null);
foreach (var encoder in EncoderCatalog.All())
{
    if (wanted is not null && !wanted.Contains(encoder.Name))
    {
        continue;
    }

    if (options.Search && encoder.IsLossless)
    {
        continue;
    }

    if (encoder.UnavailableReason is { } reason)
    {
        Console.WriteLine($"  skip {encoder.Name,-16} {reason}");
        continue;
    }

    Console.WriteLine($"  use  {encoder.Name}");
    encoders.Add(encoder);
}

if (options.Search)
{
    return await SearchCommand.RunAsync(options, sources, encoders);
}

var ssimulacra2 = options.NoSsimulacra2 ? null : Ssimulacra2.TryCreate();
Console.WriteLine(ssimulacra2 is null
    ? "  SSIMULACRA2 scorer not found; summary uses SSIM"
    : $"  score with {ssimulacra2.ToolName} + SSIM");

Directory.CreateDirectory(options.OutDir);
var scratch = Path.Combine(Path.GetTempPath(), "pympix-bench", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);

var csvPath = Path.Combine(options.OutDir, "results.csv");
var rows = new List<BenchRow>();
var total = Stopwatch.StartNew();

await using (var csv = new StreamWriter(csvPath))
{
    await csv.WriteLineAsync(BenchRow.CsvHeader);

    for (var si = 0; si < sources.Count; si++)
    {
        var source = sources[si];
        var name = Path.GetRelativePath(options.ImagesDir, source).Replace('\\', '/');
        Console.WriteLine($"[{si + 1}/{sources.Count}] {name}");

        Image reference;
        try
        {
            reference = ReferenceLoader.Load(source, options.Width);
        }
        catch (VipsException ex)
        {
            Console.WriteLine($"  load failed: {ex.Message.Split('\n')[0]}");
            continue;
        }

        using var referenceMetric = ImageNormalizer.ForMetric(reference).CopyMemory();
        var referencePng = Path.Combine(scratch, "ref.png");
        if (ssimulacra2 is not null)
        {
            referenceMetric.Pngsave(referencePng, compression: 1);
        }

        foreach (var encoder in encoders)
        {
            int[] qualities = encoder.IsLossless ? [100] : options.Qualities;
            foreach (var quality in qualities)
            {
                var row = RunOne(encoder, quality, reference, referenceMetric, referencePng, name);
                rows.Add(row);
                await csv.WriteLineAsync(row.ToCsv());
            }

            await csv.FlushAsync();
        }

        reference.Dispose();
    }
}

Directory.Delete(scratch, recursive: true);

var useSsimulacra2 = ssimulacra2 is not null && rows.Any(r => r.Ssimulacra2 is not null);
var targets = options.Targets ?? (useSsimulacra2 ? [60, 70, 80] : [0.95, 0.97, 0.99]);
var summaryPath = Path.Combine(options.OutDir, "summary.md");
await File.WriteAllTextAsync(summaryPath, Summary.Build(rows, useSsimulacra2, targets, encoders));

Console.WriteLine($"Done in {total.Elapsed:hh\\:mm\\:ss}. {rows.Count} encodes.");
Console.WriteLine($"  {csvPath}");
Console.WriteLine($"  {summaryPath}");
return 0;

BenchRow RunOne(IImageEncoder encoder, int quality, Image reference, Image referenceMetric, string referencePng, string name)
{
    var format = encoder.Format.ToString().ToLowerInvariant();
    byte[] bytes;
    var sw = Stopwatch.StartNew();
    try
    {
        bytes = encoder.Encode(reference, quality);
    }
    catch (Exception ex) when (ex is VipsException or InvalidOperationException or TimeoutException)
    {
        return new BenchRow(name, reference.Width, reference.Height, encoder.Name, format, quality, 0, sw.Elapsed.TotalMilliseconds,
            null, null, ex.Message.Split('\n')[0]);
    }

    var encodeMs = sw.Elapsed.TotalMilliseconds;

    if (options.KeepOutputs)
    {
        var dir = Path.Combine(options.OutDir, "files", encoder.Name);
        Directory.CreateDirectory(dir);
        var safe = name.Replace('/', '_');
        File.WriteAllBytes(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(safe)}.q{quality}.{Extension(encoder.Format)}"), bytes);
    }

    double? ssim = null;
    double? s2 = null;
    string? error = null;
    try
    {
        using var decoded = Image.NewFromBuffer(bytes);
        using var decodedMetric = ImageNormalizer.ForMetric(decoded).CopyMemory();
        ssim = Ssim.Compute(referenceMetric, decodedMetric);

        if (ssimulacra2 is not null)
        {
            var distortedPng = Path.Combine(scratch, "dist.png");
            decodedMetric.Pngsave(distortedPng, compression: 1);
            s2 = ssimulacra2.Score(referencePng, distortedPng);
        }
    }
    catch (Exception ex) when (ex is VipsException or InvalidOperationException or FormatException or ArgumentException or TimeoutException)
    {
        error = "scoring: " + ex.Message.Split('\n')[0];
    }

    return new BenchRow(name, reference.Width, reference.Height, encoder.Name, format, quality, bytes.LongLength, encodeMs, ssim, s2, error);
}

static string Extension(OutputFormat format) => format switch
{
    OutputFormat.Jpeg => "jpg",
    OutputFormat.WebP => "webp",
    OutputFormat.Avif => "avif",
    OutputFormat.Png => "png",
    _ => "bin",
};
