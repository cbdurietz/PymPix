using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetVips;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;
using PymPix.Core.Metrics;
using PymPix.Core.Tools;

namespace PymPix.Bench;

/// <summary>
/// Lossless "strip on storage" for JPEG originals: jpegtran rotates by the EXIF orientation
/// and drops EXIF/XMP/IPTC while keeping the ICC profile. Checks that metadata is gone, the
/// profile survives and the pixels equal libvips' own autorotate; compares with re-encoding.
/// </summary>
internal static class StripCommand
{
    // EXIF orientation → jpegtran transform.
    private static readonly string[][] Transforms =
    [
        [], [], ["-flip", "horizontal"], ["-rotate", "180"], ["-flip", "vertical"],
        ["-transpose"], ["-rotate", "90"], ["-transverse"], ["-rotate", "270"],
    ];

    /// <summary>
    /// The fallback when lossless rotation isn't possible: strip everything without rotating,
    /// then write back an EXIF block holding only the orientation (<see cref="OrientationExif"/>).
    /// exiftool, when installed, only reads the result back as an independent check.
    /// </summary>
    private static string OrientationOnly(Tool jpegtran, string? exiftool, byte[] data, int orientation, byte[]? iccData,
        Image reference, string scratch, string? exportDir, string name)
    {
        var input = Path.Combine(scratch, "fb-in.jpg");
        var stripped = Path.Combine(scratch, "fb-stripped.jpg");
        var tagged = Path.Combine(scratch, "fb-tagged.jpg");
        File.WriteAllBytes(input, data);
        File.Delete(stripped);

        var sw = Stopwatch.StartNew();
        var strip = ProcessRunner.Run(jpegtran.Exe, [.. jpegtran.ExtraArgs, "-copy", "icc", "-outfile", stripped, input], TimeSpan.FromSeconds(60));
        var jpegtranMs = sw.Elapsed.TotalMilliseconds;
        if (strip.ExitCode is not (0 or 2) || !File.Exists(stripped))
        {
            return $"{jpegtranMs:0.0},,,,,,,,,,,jpegtran: {Clean(strip.StdErr)}";
        }

        sw.Restart();
        var strippedBytes = File.ReadAllBytes(stripped);
        var taggedBytes = OrientationExif.Insert(strippedBytes, orientation);
        var writeMs = sw.Elapsed.TotalMilliseconds;
        File.WriteAllBytes(tagged, taggedBytes);

        // What another EXIF reader sees, except file-level, JFIF, ICC and computed tags.
        var tags = "";
        if (exiftool is not null)
        {
            var list = ProcessRunner.Run(exiftool, ["-a", "-G1", "-s", "-n", "-q", "-validate", "-warning", tagged], TimeSpan.FromSeconds(60));
            tags = string.Join(" ", list.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => l.StartsWith('[') && (!l.StartsWith("[ExifTool]") || l.Contains("Validate") || l.Contains("Warning")) && !l.StartsWith("[System]") && !l.StartsWith("[File]")
                    && !l.StartsWith("[JFIF]") && !l.StartsWith("[Composite]") && !l.StartsWith("[ICC") && !l.StartsWith("[Adobe]"))
                .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\s+:\s+", "=").Replace(" ", "")));
        }
        var bytesAdded = taggedBytes.Length - strippedBytes.Length;
        try
        {
            using var image = Image.NewFromFile(tagged);
            var fields = image.GetFields().ToHashSet();
            var read = fields.Contains("orientation") ? (int)image.Get("orientation") : 0;
            var exif = fields.Contains("exif-data") ? ((byte[])image.Get("exif-data")).Length : 0;
            var outIcc = fields.Contains("icc-profile-data") ? (byte[])image.Get("icc-profile-data") : null;
            var iccKept = iccData is null ? outIcc is null : outIcc is not null && outIcc.AsSpan().SequenceEqual(iccData);
            using var rotated = image.Autorot();
            var diff = Compare(reference, rotated);

            if (exportDir is not null)
            {
                var safe = name.Replace('/', '_');
                File.Copy(tagged, Path.Combine(exportDir, safe), overwrite: true);
                reference.Pngsave(Path.Combine(exportDir, Path.ChangeExtension(safe, ".ref.png")), compression: 1);
            }

            return string.Create(CultureInfo.InvariantCulture,
                $"{jpegtranMs:0.0},{writeMs:0.000},{bytesAdded},{read},{exif},{fields.Contains("xmp-data")},{fields.Contains("iptc-data")},{iccKept},{diff},{tags.Replace(',', ';')},");
        }
        catch (VipsException ex)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{jpegtranMs:0.0},{writeMs:0.000},{bytesAdded},,,,,,,,{tags.Replace(',', ';')},{Clean(ex.Message)}");
        }
    }

    private static string[] Inverse(int orientation) => orientation switch
    {
        6 => Transforms[8],   // rotate 90 ↔ rotate 270
        8 => Transforms[6],
        _ => Transforms[orientation],   // flips, 180, transpose and transverse undo themselves
    };

    private sealed record Tool(string Name, string Exe, string[] ExtraArgs);

    public static async Task<int> RunAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-strip", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        var tools = new List<Tool>();
        var moz = ToolLocator.Find("jpegtran");
        if (moz is not null)
        {
            tools.Add(new Tool("mozjpeg", moz, []));   // progressive + optimized by default
        }

        if (File.Exists("/usr/bin/jpegtran") && moz != "/usr/bin/jpegtran")
        {
            tools.Add(new Tool("turbo", "/usr/bin/jpegtran", ["-optimize"]));
        }

        if (tools.Count == 0)
        {
            Console.Error.WriteLine("jpegtran not found");
            return 1;
        }

        // Inputs: every JPEG under --images, plus synthetic files in all 8 orientations.
        var inputs = new List<(string Name, byte[] Data)>();
        foreach (var dir in options.ImagesDir.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var data = await File.ReadAllBytesAsync(file);
                if (FormatSniffer.Detect(data) == InputFormat.Jpeg)
                {
                    inputs.Add((Path.GetRelativePath(Path.GetDirectoryName(dir.TrimEnd('/', '\\'))!, file).Replace('\\', '/'), data));
                }
            }
        }

        if (options.StripSource is { } source)
        {
            inputs.AddRange(Synthetic(source));
        }

        var s2 = Ssimulacra2Scorer.TryCreate();
        var jpeg = new VipsJpegEncoder();
        var exiftool = ToolLocator.Find("exiftool");
        var fallbackTool = tools.FirstOrDefault(t => t.Name == "turbo") ?? tools[0];
        var fallbackDir = Path.Combine(options.OutDir, "fallback");
        Directory.CreateDirectory(fallbackDir);
        var fallbackCsv = new StringBuilder("file,width,height,orientation,subsample,jpegtran_ms,exif_write_ms,bytes_added,orientation_read,exif_bytes,xmp,iptc,icc_kept,max_diff,pct_diff,tags,error\n");
        var csv = new StringBuilder("file,width,height,orientation,subsample,interpretation,progressive,in_bytes,exif_bytes,xmp,iptc,icc_bytes," +
            "tool,mode,ms,out_bytes,meta_gone,orientation_gone,icc_kept,out_width,out_height,max_diff,pct_diff,roundtrip,error," +
            "reencode_q90_bytes,reencode_q90_s2,reencode_q95_bytes,reencode_q95_s2\n");

        foreach (var (name, data) in inputs)
        {
            Console.WriteLine(name);
            Image header;
            try
            {
                header = Image.NewFromBuffer(data, access: Enums.Access.Sequential, failOn: Enums.FailOn.Error);
            }
            catch (VipsException ex)
            {
                csv.AppendLine($"{name},,,,,,,{data.Length},,,,,-,unreadable,,,,,,,,,,,{Clean(ex.Message)},,,,");
                continue;
            }

            int orientation;
            string subsample, interpretation, progressive;
            long exif, icc;
            bool xmp, iptc;
            byte[]? iccData;
            int width, height;
            using (header)
            {
                var fields = header.GetFields().ToHashSet();
                orientation = fields.Contains("orientation") ? (int)header.Get("orientation") : 1;
                subsample = fields.Contains("jpeg-chroma-subsample") ? (string)header.Get("jpeg-chroma-subsample") : "";
                interpretation = header.Interpretation.ToString();
                progressive = fields.Contains("interlaced") ? "yes" : "no";
                exif = fields.Contains("exif-data") ? ((byte[])header.Get("exif-data")).LongLength : 0;
                xmp = fields.Contains("xmp-data");
                iptc = fields.Contains("iptc-data");
                iccData = fields.Contains("icc-profile-data") ? (byte[])header.Get("icc-profile-data") : null;
                icc = iccData?.LongLength ?? 0;
                width = header.Width;
                height = header.Height;
            }

            orientation = orientation is >= 1 and <= 8 ? orientation : 1;
            var info = string.Create(CultureInfo.InvariantCulture,
                $"{name},{width},{height},{orientation},{subsample},{interpretation},{progressive},{data.Length},{exif},{xmp},{iptc},{icc}");

            // Reference: libvips' decode + autorotate, and the re-encode alternative (sRGB, no metadata).
            Image? reference = null;
            string reencode = ",,,";
            try
            {
                using (var decoded = Image.NewFromBuffer(data))
                {
                    reference = decoded.Autorot().CopyMemory();
                }

                reencode = Reencode(reference, jpeg, s2, scratch);
            }
            catch (VipsException ex)
            {
                Console.WriteLine($"  decode failed: {Clean(ex.Message)}");
            }

            foreach (var tool in tools)
            {
                csv.AppendLine(info + "," + RunTool(tool, data, orientation, iccData, reference, scratch) + "," + reencode);
            }

            if (reference is not null && orientation != 1)
            {
                var export = name.StartsWith("synthetic/", StringComparison.Ordinal) || name.StartsWith("phone/", StringComparison.Ordinal);
                fallbackCsv.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{name},{width},{height},{orientation},{subsample},")
                    + OrientationOnly(fallbackTool, exiftool, data, orientation, iccData, reference, scratch, export ? fallbackDir : null, name));
            }

            reference?.Dispose();
        }

        await File.WriteAllTextAsync(Path.Combine(options.OutDir, "fallback.csv"), fallbackCsv.ToString());
        Directory.Delete(scratch, recursive: true);
        var path = Path.Combine(options.OutDir, "strip.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }

    private static string RunTool(Tool tool, byte[] data, int orientation, byte[]? iccData, Image? reference, string scratch)
    {
        var input = Path.Combine(scratch, "in.jpg");
        var output = Path.Combine(scratch, "out.jpg");
        File.WriteAllBytes(input, data);
        File.Delete(output);

        // jpegtran exits 0 on success, 2 when it wrote output but the decoder warned, 1 on failure.
        string mode = "perfect";
        var sw = Stopwatch.StartNew();
        var result = Run("-perfect", output, input, Transforms[orientation], "icc");
        if (!Succeeded(result) && orientation != 1)
        {
            mode = "trim";
            result = Run("-trim", output, input, Transforms[orientation], "icc");
        }

        var ms = sw.Elapsed.TotalMilliseconds;
        if (!Succeeded(result))
        {
            return $"{tool.Name},failed,{ms:0.0},,,,,,,,,,{Clean(result.StdErr)}";
        }

        if (result.ExitCode == 2)
        {
            mode += "+warning";
        }

        var outBytes = File.ReadAllBytes(output);

        // Proof of losslessness independent of decoder rounding: undo the transform and compare
        // with the untransformed original, both written by the same jpegtran without markers.
        var roundtrip = "";
        if (mode.StartsWith("perfect", StringComparison.Ordinal) && orientation != 1)
        {
            var a = Path.Combine(scratch, "a.jpg");
            var b = Path.Combine(scratch, "b.jpg");
            Run("-perfect", a, input, [], "none");
            Run("-perfect", b, output, Inverse(orientation), "none");
            roundtrip = File.Exists(a) && File.Exists(b) && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b))
                ? "identical" : "different";
        }

        try
        {
            using var outImage = Image.NewFromBuffer(outBytes);
            var fields = outImage.GetFields().ToHashSet();
            var metaGone = !fields.Contains("exif-data") && !fields.Contains("xmp-data") && !fields.Contains("iptc-data");
            var orientationGone = !fields.Contains("orientation") || (int)outImage.Get("orientation") == 1;
            var outIcc = fields.Contains("icc-profile-data") ? (byte[])outImage.Get("icc-profile-data") : null;
            var iccKept = iccData is null ? outIcc is null : outIcc is not null && outIcc.AsSpan().SequenceEqual(iccData);

            string diff = ",";
            if (reference is not null)
            {
                diff = Compare(reference, outImage);
            }

            var warning = result.StdErr.Length > 0 ? Clean(result.StdErr) : "";
            return string.Create(CultureInfo.InvariantCulture,
                $"{tool.Name},{mode},{ms:0.0},{outBytes.Length},{metaGone},{orientationGone},{iccKept},{outImage.Width},{outImage.Height},{diff},{roundtrip},{warning}");
        }
        catch (VipsException ex)
        {
            return $"{tool.Name},{mode},{ms:0.0},{outBytes.Length},,,,,,,,{roundtrip},output unreadable: {Clean(ex.Message)}";
        }

        bool Succeeded(ProcessResult r) => r.ExitCode is 0 or 2 && File.Exists(output) && new FileInfo(output).Length > 0;

        ProcessResult Run(string edgeMode, string to, string from, string[] transform, string copy)
        {
            File.Delete(to);
            return ProcessRunner.Run(tool.Exe,
                [.. tool.ExtraArgs, "-copy", copy, edgeMode, .. transform, "-outfile", to, from],
                TimeSpan.FromSeconds(60));
        }
    }

    /// <summary>Max absolute difference and share of differing samples; trimmed outputs are matched at each corner.</summary>
    private static string Compare(Image reference, Image output)
    {
        if (reference.Bands != output.Bands || output.Width > reference.Width || output.Height > reference.Height)
        {
            return $"bands {reference.Bands}/{output.Bands} or size,";
        }

        var best = (Max: double.MaxValue, Pct: 0.0);
        foreach (var left in new[] { 0, reference.Width - output.Width }.Distinct())
        {
            foreach (var top in new[] { 0, reference.Height - output.Height }.Distinct())
            {
                using var crop = reference.Crop(left, top, output.Width, output.Height);
                using var delta = (crop.Cast(Enums.BandFormat.Int) - output.Cast(Enums.BandFormat.Int)).Abs();
                var max = delta.Max();
                if (max < best.Max)
                {
                    using var nonZero = delta > 0;
                    best = (max, nonZero.Avg() / 255.0 * 100);
                }
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"{best.Max:0},{best.Pct:0.0000}");
    }

    private static string Reencode(Image reference, VipsJpegEncoder jpeg, Ssimulacra2Scorer? s2, string scratch)
    {
        using var normalized = ImageNormalizer.Normalize(reference).CopyMemory();
        var parts = new List<string>();
        foreach (var q in new[] { 90, 95 })
        {
            var bytes = jpeg.Encode(normalized, q);
            var score = "";
            if (s2 is not null)
            {
                try
                {
                    using var refMetric = MetricImage.From(normalized, scratch);
                    using var outMetric = MetricImage.Decode(bytes, scratch);
                    score = s2.Score(refMetric, outMetric).ToString("0.00", CultureInfo.InvariantCulture);
                }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException or VipsException)
                {
                    score = "n/a";   // e.g. images under 8 px
                }
            }

            parts.Add($"{bytes.Length},{score}");
        }

        return string.Join(",", parts);
    }

    /// <summary>
    /// One photo saved in all 8 orientations, at an MCU-aligned size and at an odd size, with
    /// 4:2:0 and 4:4:4 chroma: the cases where lossless rotation can and can't be exact.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> Synthetic(string sourcePath)
    {
        using var source = Image.NewFromFile(sourcePath, access: Enums.Access.Random);
        foreach (var (w, h) in new[] { (768, 512), (765, 509) })
        {
            using var cropped = source.Crop(0, 0, Math.Min(w, source.Width), Math.Min(h, source.Height));
            foreach (var chroma in new[] { "420", "444" })
            {
                for (var o = 1; o <= 8; o++)
                {
                    var orientation = o;
                    using var tagged = cropped.Mutate(m => m.Set(GValue.GIntType, "orientation", orientation));
                    var bytes = tagged.JpegsaveBuffer(q: 90,
                        subsampleMode: chroma == "444" ? Enums.ForeignSubsample.Off : Enums.ForeignSubsample.On,
                        keep: Enums.ForeignKeep.Exif);
                    yield return ($"synthetic/{w}x{h}-{chroma}-o{o}.jpg", bytes);
                }
            }
        }
    }

    private static string Clean(string s)
    {
        var t = s.Replace('\n', ' ').Replace('\r', ' ').Replace(',', ';').Trim();
        return t.Length > 160 ? t[..160] : t;
    }
}
