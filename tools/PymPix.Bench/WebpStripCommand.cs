using System.Buffers.Binary;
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
/// "Strip on storage" for WebP originals: webpmux drops the EXIF and XMP chunks without touching
/// the bitstream. Compared with dropping the chunks in code. Checks that the image chunks are
/// byte-identical, the ICC profile survives, the file is valid, and what happens to orientation.
/// </summary>
internal static class WebpStripCommand
{
    private const byte FlagExif = 0x08, FlagXmp = 0x04;   // VP8X feature flags

    private sealed record Chunk(string Id, byte[] Payload);

    public static async Task<int> RunAsync(BenchOptions options)
    {
        var webpmux = ToolLocator.Find("webpmux");
        var webpinfo = ToolLocator.Find("webpinfo");
        if (webpmux is null)
        {
            Console.Error.WriteLine("webpmux not found");
            return 1;
        }

        Directory.CreateDirectory(options.OutDir);
        var scratch = Path.Combine(Path.GetTempPath(), "pympix-strip-webp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        var inputs = new List<(string Name, byte[] Data)>();
        var cwebp = ToolLocator.Find("cwebp");
        foreach (var dir in options.ImagesDir.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var data = await File.ReadAllBytesAsync(file);
                var name = Path.GetRelativePath(Path.GetDirectoryName(dir.TrimEnd('/', '\\'))!, file).Replace('\\', '/');
                switch (FormatSniffer.Detect(data))
                {
                    case InputFormat.WebP:
                        inputs.Add((name, data));
                        break;
                    case InputFormat.Jpeg when cwebp is not null:
                        // What a phone or app produces: the JPEG's EXIF, XMP and ICC copied verbatim, not rotated.
                        var src = Path.Combine(scratch, "src.jpg");
                        var dst = Path.Combine(scratch, "src.webp");
                        await File.WriteAllBytesAsync(src, data);
                        var r = ProcessRunner.Run(cwebp, ["-quiet", "-q", "85", "-metadata", "all", src, "-o", dst], TimeSpan.FromMinutes(2));
                        if (r.ExitCode == 0)
                        {
                            inputs.Add((Path.ChangeExtension(name, ".cwebp.webp"), await File.ReadAllBytesAsync(dst)));
                        }

                        break;
                }
            }
        }

        var damaged = new List<(string Name, byte[] Data)>();
        if (options.StripSource is { } source)
        {
            var synthetic = Synthetic(source).ToList();
            inputs.AddRange(synthetic);
            await ExportOrientation(source, Path.Combine(options.OutDir, "orientation"));

            // Damaged copies: truncated, and a corrupted bitstream with the container intact.
            foreach (var (name, data) in synthetic.Where(s => s.Name.Contains("lossy-meta") || s.Name.Contains("anim-lossy")))
            {
                damaged.Add((name.Replace(".webp", "-truncated.webp"), data[..(data.Length * 7 / 10)]));
                var corrupt = (byte[])data.Clone();
                for (var i = corrupt.Length / 2; i < corrupt.Length / 2 + 64; i++)
                {
                    corrupt[i] ^= 0x5A;
                }

                damaged.Add((name.Replace(".webp", "-corrupt.webp"), corrupt));
            }
        }

        var s2 = Ssimulacra2Scorer.TryCreate();
        var csv = new StringBuilder("file,width,height,frames,lossless,alpha,in_bytes,chunks_in,exif_bytes,xmp_bytes,icc_bytes,orientation_in," +
            "method,runs,ms,out_bytes,chunks_out,vp8x_flags_out,meta_gone,icc_kept,image_chunks_identical,pixels_max_diff,orientation_out,valid,error," +
            "reencode_q90_bytes,reencode_q90_s2,reencode_q95_bytes,reencode_q95_s2\n");

        foreach (var (name, data) in inputs)
        {
            Console.WriteLine(name);
            if (!TryParse(data, out var chunks))
            {
                csv.AppendLine($"{name},,,,,,{data.Length},unparseable,,,,,-,,,,,,,,,,,,,,,,");
                continue;
            }

            string info;
            Image? decoded = null;
            var reencode = ",,,";
            try
            {
                decoded = Image.WebploadBuffer(data, n: -1, failOn: Enums.FailOn.Error).CopyMemory();
                var fields = decoded.GetFields().ToHashSet();
                var frames = fields.Contains("n-pages") ? (int)decoded.Get("n-pages") : 1;
                var orientation = fields.Contains("orientation") ? (int)decoded.Get("orientation") : 1;
                var lossless = chunks.Any(c => c.Id == "VP8L") || ContainsFrameChunk(chunks, "VP8L");
                info = string.Create(CultureInfo.InvariantCulture,
                    $"{name},{decoded.Width},{decoded.Height / frames},{frames},{lossless},{decoded.HasAlpha()},{data.Length},{Ids(chunks)}," +
                    $"{Size(chunks, "EXIF")},{Size(chunks, "XMP ")},{Size(chunks, "ICCP")},{orientation}");
                if (frames == 1 && !lossless)
                {
                    reencode = Reencode(decoded, s2, scratch);
                }
            }
            catch (VipsException ex)
            {
                info = $"{name},,,,,,{data.Length},{Ids(chunks)},{Size(chunks, "EXIF")},{Size(chunks, "XMP ")},{Size(chunks, "ICCP")},";
                Console.WriteLine($"  decode failed: {Clean(ex.Message)}");
            }

            csv.AppendLine(info + "," + Check("webpmux", WithWebpmux(webpmux, data, chunks, scratch), chunks, decoded, webpinfo, scratch) + "," + reencode);
            csv.AppendLine(info + "," + Check("code", WithCode(data), chunks, decoded, webpinfo, scratch) + "," + reencode);
            decoded?.Dispose();
        }

        // Damaged files: what strict intake says, and whether each method notices.
        var damage = new StringBuilder("file,in_bytes,strict_intake,webpmux_exit,webpmux_output,webpmux_stderr,code_output,code_valid\n");
        foreach (var (name, data) in damaged)
        {
            Console.WriteLine(name);
            string intake;
            try
            {
                using var img = Image.WebploadBuffer(data, n: -1, failOn: Enums.FailOn.Error);
                _ = img.Avg();   // force a full decode
                intake = "accepted";
            }
            catch (VipsException ex)
            {
                intake = "rejected: " + Clean(ex.Message);
            }

            var input = Path.Combine(scratch, "d-in.webp");
            var output = Path.Combine(scratch, "d-out.webp");
            await File.WriteAllBytesAsync(input, data);
            File.Delete(output);
            var mux = ProcessRunner.Run(webpmux, ["-strip", "exif", input, "-o", output], TimeSpan.FromSeconds(60));
            var muxOut = File.Exists(output) ? new FileInfo(output).Length.ToString(CultureInfo.InvariantCulture) : "none";
            var code = WithCode(data);
            var codeValid = code.Bytes is null ? "" : Valid(webpinfo, code.Bytes, scratch);
            damage.AppendLine($"{name},{data.Length},{intake},{mux.ExitCode},{muxOut},{Clean(mux.StdErr)},{code.Bytes?.Length.ToString(CultureInfo.InvariantCulture) ?? code.Error},{codeValid}");
        }

        await File.WriteAllTextAsync(Path.Combine(options.OutDir, "strip-webp-damaged.csv"), damage.ToString());
        Directory.Delete(scratch, recursive: true);
        var path = Path.Combine(options.OutDir, "strip-webp.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }

    private sealed record Result(byte[]? Bytes, int Runs, double Ms, string Error);

    /// <summary>webpmux strips one kind per run, so EXIF and XMP take one run each.</summary>
    private static Result WithWebpmux(string webpmux, byte[] data, List<Chunk> chunks, string scratch)
    {
        var current = Path.Combine(scratch, "m0.webp");
        File.WriteAllBytes(current, data);
        var runs = 0;
        var sw = Stopwatch.StartNew();
        foreach (var (id, arg) in new[] { ("EXIF", "exif"), ("XMP ", "xmp") })
        {
            if (!chunks.Any(c => c.Id == id))
            {
                continue;
            }

            var next = Path.Combine(scratch, $"m{++runs}.webp");
            File.Delete(next);
            var r = ProcessRunner.Run(webpmux, ["-strip", arg, current, "-o", next], TimeSpan.FromSeconds(60));
            if (r.ExitCode != 0 || !File.Exists(next))
            {
                return new Result(null, runs, sw.Elapsed.TotalMilliseconds, Clean(r.StdErr));
            }

            current = next;
        }

        return new Result(File.ReadAllBytes(current), runs, sw.Elapsed.TotalMilliseconds, "");
    }

    /// <summary>The same in code: drop the EXIF and XMP chunks, clear their VP8X flags, fix the RIFF size.</summary>
    private static Result WithCode(byte[] data)
    {
        var sw = Stopwatch.StartNew();
        if (!TryParse(data, out var chunks))
        {
            return new Result(null, 0, sw.Elapsed.TotalMilliseconds, "unparseable");
        }

        var kept = chunks.Where(c => c.Id is not ("EXIF" or "XMP ")).Select(c =>
        {
            if (c.Id != "VP8X")
            {
                return c;
            }

            var p = (byte[])c.Payload.Clone();
            p[0] &= unchecked((byte)~(FlagExif | FlagXmp));
            return c with { Payload = p };
        }).ToList();

        // With no extended features left, the spec says the simple format SHOULD be used (RFC 9649 2.5, 2.6).
        if (kept.Count == 2 && kept[0].Id == "VP8X" && kept[0].Payload[0] == 0 && kept[1].Id is "VP8 " or "VP8L")
        {
            kept.RemoveAt(0);
        }

        var bytes = Write(kept);
        return new Result(bytes, 0, sw.Elapsed.TotalMilliseconds, "");
    }

    private static string Check(string method, Result r, List<Chunk> before, Image? decoded, string? webpinfo, string scratch)
    {
        var head = string.Create(CultureInfo.InvariantCulture, $"{method},{r.Runs},{r.Ms:0.000}");
        if (r.Bytes is null)
        {
            return head + $",,,,,,,,,,{r.Error}";
        }

        if (!TryParse(r.Bytes, out var after))
        {
            return head + $",{r.Bytes.Length},unparseable,,,,,,,,";
        }

        var flags = after.FirstOrDefault(c => c.Id == "VP8X")?.Payload[0];
        var metaGone = !after.Any(c => c.Id is "EXIF" or "XMP ") && (flags is null || (flags & (FlagExif | FlagXmp)) == 0);
        var iccBefore = before.FirstOrDefault(c => c.Id == "ICCP")?.Payload;
        var iccAfter = after.FirstOrDefault(c => c.Id == "ICCP")?.Payload;
        var iccKept = iccBefore is null ? iccAfter is null : iccAfter is not null && iccAfter.AsSpan().SequenceEqual(iccBefore);

        // Everything that describes the image itself, in order: frames, alpha, animation, bitstreams.
        static byte[] ImageData(List<Chunk> cs) => cs.Where(c => c.Id is not ("VP8X" or "EXIF" or "XMP " or "ICCP"))
            .SelectMany(c => Encoding.ASCII.GetBytes(c.Id).Concat(c.Payload)).ToArray();
        var identical = ImageData(before).AsSpan().SequenceEqual(ImageData(after));

        var pixels = "";
        var orientation = "";
        try
        {
            using var outImage = Image.WebploadBuffer(r.Bytes, n: -1, failOn: Enums.FailOn.Error);
            orientation = outImage.GetFields().Contains("orientation") ? ((int)outImage.Get("orientation")).ToString(CultureInfo.InvariantCulture) : "1";
            if (decoded is not null)
            {
                pixels = decoded.Width == outImage.Width && decoded.Height == outImage.Height && decoded.Bands == outImage.Bands
                    ? ((decoded.Cast(Enums.BandFormat.Int) - outImage.Cast(Enums.BandFormat.Int)).Abs().Max()).ToString("0", CultureInfo.InvariantCulture)
                    : "size differs";
            }
        }
        catch (VipsException ex)
        {
            pixels = "unreadable: " + Clean(ex.Message);
        }

        var vp8x = flags is { } f ? $"0x{f:x2}" : "none";
        return head + string.Create(CultureInfo.InvariantCulture,
            $",{r.Bytes.Length},{Ids(after)},{vp8x},{metaGone},{iccKept},{identical},{pixels},{orientation},{Valid(webpinfo, r.Bytes, scratch)},");
    }

    private static string Valid(string? webpinfo, byte[] bytes, string scratch)
    {
        if (webpinfo is null)
        {
            return "";
        }

        var path = Path.Combine(scratch, "check.webp");
        File.WriteAllBytes(path, bytes);
        var r = ProcessRunner.Run(webpinfo, ["-quiet", path], TimeSpan.FromSeconds(60));
        return r.ExitCode == 0 ? "ok" : "webpinfo " + r.ExitCode + " " + Clean(r.StdOut + " " + r.StdErr);
    }

    /// <summary>Re-encoding as the alternative: libvips WebP at q90 and q95, no metadata, scored against the decoded original.</summary>
    private static string Reencode(Image decoded, Ssimulacra2Scorer? s2, string scratch)
    {
        var encoder = new VipsWebpEncoder();
        using var normalized = ImageNormalizer.Normalize(decoded).CopyMemory();
        var parts = new List<string>();
        foreach (var q in new[] { 90, 95 })
        {
            var bytes = encoder.Encode(normalized, q);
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
                    score = "n/a";
                }
            }

            parts.Add($"{bytes.Length},{score}");
        }

        return string.Join(",", parts);
    }

    /// <summary>
    /// One photo as lossy, lossless, with alpha and animated, each carrying EXIF (orientation 6),
    /// XMP and an ICC profile; plus a lossy file with no metadata at all.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> Synthetic(string sourcePath)
    {
        using var source = Image.NewFromFile(sourcePath, access: Enums.Access.Random);
        using var srgb = source.Autorot().Colourspace(Enums.Interpretation.Srgb);
        using var rgb = srgb.HasAlpha() ? srgb.Flatten() : srgb.Copy();
        using var crop = rgb.Crop(0, 0, Math.Min(768, rgb.Width), Math.Min(512, rgb.Height)).CopyMemory();
        using var p3 = crop.IccTransform("p3");   // embeds a Display P3 profile
        var xmp = Encoding.UTF8.GetBytes("""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:creator><rdf:Seq><rdf:li>PymPix test</rdf:li></rdf:Seq></dc:creator></rdf:Description></rdf:RDF></x:xmpmeta>""");

        Image Tag(Image img) => img.Mutate(m =>
        {
            m.Set(GValue.GIntType, "orientation", 6);
            m.Set(GValue.BlobType, "xmp-data", xmp);
        });

        using var still = Tag(p3);
        using var alphaBand = crop.ExtractBand(0);
        using var withAlpha = p3.Bandjoin(alphaBand);
        using var alpha = Tag(withAlpha);
        yield return ("synthetic/lossy-meta.webp", still.WebpsaveBuffer(q: 85, keep: Enums.ForeignKeep.All));
        yield return ("synthetic/lossless-meta.webp", still.WebpsaveBuffer(lossless: true, keep: Enums.ForeignKeep.All));
        yield return ("synthetic/lossy-alpha-meta.webp", alpha.WebpsaveBuffer(q: 85, keep: Enums.ForeignKeep.All));
        yield return ("synthetic/lossless-alpha-meta.webp", alpha.WebpsaveBuffer(lossless: true, keep: Enums.ForeignKeep.All));
        yield return ("synthetic/lossy-none.webp", crop.WebpsaveBuffer(q: 85, keep: Enums.ForeignKeep.None));

        // Animation: three frames shifted across the photo, stacked vertically with page-height set.
        var w = Math.Min(384, crop.Width / 2);
        var h = Math.Min(256, crop.Height);
        var frames = Enumerable.Range(0, 3).Select(i => p3.Crop(i * (crop.Width - w) / 2, 0, w, h)).ToArray();
        using var strip = Image.Arrayjoin(frames, across: 1);
        using var anim = strip.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", h);
            m.Set(GValue.ArrayIntType, "delay", new[] { 200, 200, 200 });
            m.Set(GValue.GIntType, "orientation", 6);
            m.Set(GValue.BlobType, "xmp-data", xmp);
        });
        yield return ("synthetic/anim-lossy-meta.webp", anim.WebpsaveBuffer(q: 85, keep: Enums.ForeignKeep.All));
        yield return ("synthetic/anim-lossless-meta.webp", anim.WebpsaveBuffer(lossless: true, keep: Enums.ForeignKeep.All));
        foreach (var f in frames)
        {
            f.Dispose();
        }
    }

    /// <summary>
    /// For the browser check: one lossy WebP per orientation carrying only EXIF, with two references,
    /// libvips' autorotate (.rot.png) and the stored pixels unrotated (.raw.png).
    /// </summary>
    private static async Task ExportOrientation(string sourcePath, string dir)
    {
        Directory.CreateDirectory(dir);
        using var source = Image.NewFromFile(sourcePath, access: Enums.Access.Random);
        using var srgb = source.Autorot().Colourspace(Enums.Interpretation.Srgb);
        using var crop = srgb.Crop(0, 0, Math.Min(768, srgb.Width), Math.Min(512, srgb.Height)).CopyMemory();
        var lines = new StringBuilder("file,orientation_read,rot_width,rot_height\n");
        for (var o = 1; o <= 8; o++)
        {
            var orientation = o;
            using var tagged = crop.Mutate(m => m.Set(GValue.GIntType, "orientation", orientation));
            var bytes = tagged.WebpsaveBuffer(q: 90, keep: Enums.ForeignKeep.Exif);
            var name = $"o{o}.webp";
            await File.WriteAllBytesAsync(Path.Combine(dir, name), bytes);
            using var loaded = Image.NewFromBuffer(bytes);
            using var rotated = loaded.Autorot();
            rotated.Pngsave(Path.Combine(dir, $"o{o}.rot.png"), compression: 1, keep: Enums.ForeignKeep.None);
            loaded.Pngsave(Path.Combine(dir, $"o{o}.raw.png"), compression: 1, keep: Enums.ForeignKeep.None);
            var read = loaded.GetFields().Contains("orientation") ? (int)loaded.Get("orientation") : 1;
            lines.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{name},{read},{rotated.Width},{rotated.Height}"));
        }

        await File.WriteAllTextAsync(Path.Combine(dir, "libvips.csv"), lines.ToString());
    }

    // --- RIFF container ---------------------------------------------------------------------

    private static bool TryParse(byte[] data, out List<Chunk> chunks)
    {
        chunks = [];
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !data.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            return false;
        }

        var end = Math.Min(data.Length, 8 + (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)));
        var pos = 12;
        while (pos + 8 <= end)
        {
            var id = Encoding.ASCII.GetString(data, pos, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            if (pos + 8 + (long)size > end)
            {
                return false;   // truncated chunk
            }

            chunks.Add(new Chunk(id, data.AsSpan(pos + 8, (int)size).ToArray()));
            pos += 8 + (int)size + (int)(size & 1);
        }

        return chunks.Count > 0;
    }

    private static byte[] Write(List<Chunk> chunks)
    {
        using var ms = new MemoryStream();
        ms.Write("RIFF"u8);
        ms.Write(new byte[4]);
        ms.Write("WEBP"u8);
        Span<byte> size = stackalloc byte[4];
        foreach (var c in chunks)
        {
            ms.Write(Encoding.ASCII.GetBytes(c.Id));
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)c.Payload.Length);
            ms.Write(size);
            ms.Write(c.Payload);
            if ((c.Payload.Length & 1) == 1)
            {
                ms.WriteByte(0);
            }
        }

        var bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    /// <summary>Whether a chunk appears at top level or inside an animation frame (ANMF: 16-byte header, then sub-chunks).</summary>
    private static bool ContainsFrameChunk(List<Chunk> chunks, string id)
    {
        foreach (var frame in chunks.Where(c => c.Id == "ANMF"))
        {
            var p = frame.Payload;
            var pos = 16;
            while (pos + 8 <= p.Length)
            {
                if (Encoding.ASCII.GetString(p, pos, 4) == id)
                {
                    return true;
                }

                var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(pos + 4));
                pos += 8 + size + (size & 1);
            }
        }

        return false;
    }

    private static string Ids(List<Chunk> chunks) =>
        string.Join(" ", chunks.GroupBy(c => c.Id.Trim()).Select(g => g.Count() > 1 ? $"{g.Key}x{g.Count()}" : g.Key));

    private static int Size(List<Chunk> chunks, string id) => chunks.Where(c => c.Id == id).Sum(c => c.Payload.Length);

    private static string Clean(string s)
    {
        var t = s.Replace('\n', ' ').Replace('\r', ' ').Replace(',', ';').Trim();
        return t.Length > 160 ? t[..160] : t;
    }
}
