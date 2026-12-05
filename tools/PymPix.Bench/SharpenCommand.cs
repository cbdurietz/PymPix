using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetVips;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;
using PymPix.Core.Metrics;
using PymPix.Core.Search;

namespace PymPix.Bench;

/// <summary>
/// Light sharpening after the downscale: libvips <c>sharpen</c> (lightness only) at a few
/// strengths. Records the cost, the change in file size at fixed quality, edge strength relative
/// to no sharpening, and a zoomed contact sheet per image for judging halos and noise by eye.
/// </summary>
internal static class SharpenCommand
{
    internal sealed record Variant(string Name, double Sigma, double M1, double M2);

    internal static readonly Variant[] Variants =
    [
        new("none", 0, 0, 0),
        new("light", 0.5, 0, 1),
        new("vips-default", 0.5, 0, 3),
        new("strong", 1.0, 0, 2),
    ];

    private static readonly int[] Widths = [400, 800];
    private const int Zoom = 3, Detail = 120;

    public static async Task<int> RunAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var sheets = Path.Combine(options.OutDir, "sheets");
        Directory.CreateDirectory(sheets);
        var webp = new VipsWebpEncoder();
        var jpeg = new VipsJpegEncoder();
        var csv = new StringBuilder("file,src_width,width,shrink,variant,sharpen_ms,webp_bytes,webp_vs_none,jpeg_bytes,jpeg_vs_none,edge_vs_none\n");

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

                Console.WriteLine(name);
                var rows = new List<Image>();
                foreach (var width in Widths)
                {
                    using var resized = ImageDecoder.Decode(data, new ResizeSpec(width, null, FitMode.Fit));
                    if ((long)resized.Width * resized.Height >= (long)intake.Width * intake.Height)
                    {
                        continue;   // not downscaled
                    }

                    var shrink = (double)Math.Max(intake.Width, intake.Height) / Math.Max(resized.Width, resized.Height);
                    var baseline = (Webp: 0, Jpeg: 0, Edge: 0.0);
                    var cells = new List<Image>();
                    foreach (var v in Variants)
                    {
                        var ms = v.Sigma == 0 ? 0 : Median(() => Apply(resized, v).Dispose());
                        using var sharpened = Apply(resized, v);
                        var webpBytes = webp.Encode(sharpened, 80).Length;
                        var jpegBytes = jpeg.Encode(sharpened, 80).Length;
                        var edge = EdgeEnergy(sharpened);
                        if (v.Sigma == 0)
                        {
                            baseline = (webpBytes, jpegBytes, edge);
                        }

                        csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                            $"{name},{intake.Width},{width},{shrink:0.00},{v.Name},{ms:0.00},{webpBytes},{(double)webpBytes / baseline.Webp:0.000},{jpegBytes},{(double)jpegBytes / baseline.Jpeg:0.000},{edge / baseline.Edge:0.000}"));
                        cells.Add(ZoomedDetail(resized, sharpened));
                    }

                    rows.Add(Image.Arrayjoin(cells.ToArray(), shim: 8, background: [32]));
                    foreach (var c in cells)
                    {
                        c.Dispose();
                    }
                }

                if (rows.Count > 0)
                {
                    using var sheet = Image.Arrayjoin(rows.ToArray(), across: 1, shim: 8, background: [32]);
                    sheet.Pngsave(Path.Combine(sheets, name.Replace('/', '_') + ".png"), compression: 6);
                }

                foreach (var r in rows)
                {
                    r.Dispose();
                }
            }
        }

        var path = Path.Combine(options.OutDir, "sharpen.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }

    /// <summary>
    /// Does quality search win back the bytes sharpening adds? For each downscaled image, without
    /// sharpening and with the light and default settings, search WebP and JPEG to the same targets. Each search scores
    /// against its own input, as the pipeline does.
    /// </summary>
    public static async Task<int> RunSearchAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-sharpen-search", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var targets = new List<(IQualityScorer Scorer, double Target)>();
        if (DssimScorer.TryCreate() is { } dssim)
        {
            targets.Add((dssim, 0.0025));
        }

        if (Ssimulacra2Scorer.TryCreate() is { } s2)
        {
            targets.Add((s2, 80));
        }

        if (targets.Count == 0)
        {
            Console.Error.WriteLine("Neither dssim nor ssimulacra2 found");
            return 1;
        }

        IImageEncoder[] encoders = [new VipsWebpEncoder(), new VipsJpegEncoder()];
        var variants = Variants.Where(v => v.Name is "none" or "light" or "vips-default").ToArray();
        var csv = new StringBuilder("file,width,shrink,variant,encoder,metric,target,quality,bytes,score,reached,encodes\n");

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

                Console.WriteLine(name);
                foreach (var width in Widths)
                {
                    using var resized = ImageDecoder.Decode(data, new ResizeSpec(width, null, FitMode.Fit));
                    if ((long)resized.Width * resized.Height >= (long)intake.Width * intake.Height)
                    {
                        continue;
                    }

                    var shrink = (double)Math.Max(intake.Width, intake.Height) / Math.Max(resized.Width, resized.Height);
                    foreach (var v in variants)
                    {
                        using var input = Apply(resized, v);
                        using var reference = MetricImage.From(input, scratch);
                        foreach (var encoder in encoders)
                        {
                            foreach (var (scorer, target) in targets)
                            {
                                var result = QualitySearch.Bisect(encoder, input,
                                    bytes =>
                                    {
                                        using var distorted = MetricImage.Decode(bytes, scratch);
                                        return scorer.Score(reference, distorted);
                                    },
                                    s => scorer.Meets(s, target));
                                csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                                    $"{name},{width},{shrink:0.00},{v.Name},{encoder.Name},{scorer.Name},{target},{result.Quality},{result.Bytes.Length},{result.Score:0.#####},{result.Reached},{result.Encodes}"));
                            }
                        }
                    }
                }
            }
        }

        Directory.Delete(scratch, recursive: true);
        var path = Path.Combine(options.OutDir, "sharpen-search.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }

    private static Image Apply(Image img, Variant v) =>
        v.Sigma == 0 ? img.Copy() : Sharpening.Apply(img, new SharpenSettings(v.Sigma, v.M1, v.M2)).CopyMemory();

    /// <summary>Mean Sobel gradient of the lightness: higher = crisper edges (and more noise).</summary>
    private static double EdgeEnergy(Image img)
    {
        using var flat = img.HasAlpha() ? img.Flatten() : img.Copy();
        using var grey = flat.Colourspace(Enums.Interpretation.Bw)[0];
        using var sobel = grey.Sobel();
        return sobel.Avg();
    }

    /// <summary>The most detailed tile of the unsharpened image (highest mean gradient), same window in each variant, zoomed with nearest neighbour.</summary>
    private static Image ZoomedDetail(Image reference, Image img)
    {
        var size = Math.Min(Detail, Math.Min(reference.Width, reference.Height));
        using var flatRef = reference.HasAlpha() ? reference.Flatten() : reference.Copy();
        using var grey = flatRef.Colourspace(Enums.Interpretation.Bw)[0];
        using var sobel = grey.Sobel();
        using var tiles = sobel.Shrink(size, size);   // one pixel per tile
        tiles.Max(out var tx, out var ty);
        var (left, top) = (Math.Min(tx * size, img.Width - size), Math.Min(ty * size, img.Height - size));
        using var crop = img.Crop(left, top, size, size);
        using var flat = crop.HasAlpha() ? crop.Flatten(background: [255, 255, 255]) : crop.Copy();
        return flat.Zoom(Zoom, Zoom).CopyMemory();
    }

    private static double Median(Action action)
    {
        var times = new double[5];
        for (var i = 0; i < times.Length; i++)
        {
            var sw = Stopwatch.StartNew();
            action();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(times);
        return times[2];
    }
}
