using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetVips;
using PymPix.Core;
using PymPix.Core.Intake;

namespace PymPix.Bench;

/// <summary>
/// Smart crop: for each image and box shape, where centre, entropy and attention put the crop
/// window, what the request path costs compared with a plain fit, and a contact sheet per image
/// (preview with the three windows drawn, then the three crops) for judging the results by eye.
/// </summary>
internal static class CropCommand
{
    private static readonly (string Name, int W, int H)[] Boxes = [("1x1", 400, 400), ("16x9", 640, 360), ("9x16", 270, 480), ("4x5", 384, 480)];
    private static readonly CropMode[] Modes = [CropMode.Centre, CropMode.Entropy, CropMode.Attention];
    private static readonly double[][] Ink = [[255, 255, 255], [40, 120, 255], [255, 40, 40]];   // centre, entropy, attention
    private const int SheetHeight = 200;

    public static async Task<int> RunAsync(BenchOptions options)
    {
        Directory.CreateDirectory(options.OutDir);
        var sheets = Path.Combine(options.OutDir, "sheets");
        Directory.CreateDirectory(sheets);
        var csv = new StringBuilder("file,width,height,box,mode,ms,fit_ms,window_left,window_top,position,moved\n");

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
                try
                {
                    Run(name, data, csv, sheets);
                }
                catch (VipsException ex)
                {
                    Console.WriteLine($"  failed: {ex.Message.Split('\n')[0]}");
                }
            }
        }

        var path = Path.Combine(options.OutDir, "crop.csv");
        await File.WriteAllTextAsync(path, csv.ToString());
        Console.WriteLine(path);
        return 0;
    }

    private static void Run(string name, byte[] data, StringBuilder csv, string sheets)
    {
        // The upright image, as the request path sees it (orientation applied where it applies).
        using var upright = ImageDecoder.Decode(data, ResizeSpec.Original);
        var rows = new List<Image>();
        foreach (var (boxName, w, h) in Boxes)
        {
            if (upright.Width < w || upright.Height < h)
            {
                continue;   // too small for this box: the crop would be the box shrunk, not comparable
            }

            var fitMs = Median(() => ImageDecoder.Decode(data, new ResizeSpec(w, h, FitMode.Fit)).Dispose());

            // The image scaled to just cover the box, as thumbnail does before it crops.
            var scale = Math.Max((double)w / upright.Width, (double)h / upright.Height);
            using var cover = upright.Resize(scale, kernel: Enums.Kernel.Lanczos3).CopyMemory();
            var crops = new List<Image>();
            var windows = new List<(int Left, int Top)>();
            foreach (var mode in Modes)
            {
                var spec = new ResizeSpec(w, h, FitMode.Fill, mode);
                var ms = Median(() => ImageDecoder.Decode(data, spec).Dispose());
                var crop = ImageDecoder.Decode(data, spec);
                crops.Add(crop);

                // Where the request path's window sits in the cover image: match column or row
                // profiles along the axis that has slack.
                var (left, top) = Locate(cover, crop);
                windows.Add((left, top));
                var slackX = Math.Max(0, cover.Width - crop.Width);
                var slackY = Math.Max(0, cover.Height - crop.Height);
                var position = slackX >= slackY ? (slackX == 0 ? 0.5 : (double)left / slackX) : (double)top / slackY;
                csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{name},{upright.Width},{upright.Height},{boxName},{mode},{ms:0.0},{fitMs:0.0},{left},{top},{position:0.000},{Math.Abs(position - 0.5) * 2:0.000}"));
            }

            rows.Add(SheetRow(cover, windows, w, h, crops));
            foreach (var c in crops)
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

    /// <summary>One row: the cover image with the three windows drawn, then the three crops, each framed in its colour.</summary>
    private static Image SheetRow(Image cover, List<(int Left, int Top)> windows, int w, int h, List<Image> crops)
    {
        using var flat = cover.HasAlpha() ? cover.Flatten() : cover.Copy();
        var preview = flat.Mutate(m =>
        {
            for (var i = 0; i < windows.Count; i++)
            {
                for (var t = 0; t < 4; t++)   // 4 px frame
                {
                    m.DrawRect(Ink[i], windows[i].Left + t, windows[i].Top + t, Math.Min(w, cover.Width) - 2 * t, Math.Min(h, cover.Height) - 2 * t);
                }
            }
        });
        var cells = new List<Image> { Scale(preview) };
        preview.Dispose();
        for (var i = 0; i < crops.Count; i++)
        {
            using var c = crops[i].HasAlpha() ? crops[i].Flatten() : crops[i].Copy();
            using var scaled = Scale(c);
            cells.Add(scaled.Embed(4, 4, scaled.Width + 8, scaled.Height + 8, extend: Enums.Extend.Background, background: Ink[i]));
        }

        var row = Image.Arrayjoin(cells.ToArray(), shim: 8, background: [32], valign: Enums.Align.Centre);
        foreach (var c in cells)
        {
            c.Dispose();
        }

        return row;

        static Image Scale(Image img) => img.Resize((double)SheetHeight / img.Height);
    }

    private static (int Left, int Top) Locate(Image cover, Image window)
    {
        var horizontal = cover.Width - window.Width >= cover.Height - window.Height;
        var full = Profile(cover, horizontal);
        var part = Profile(window, horizontal);
        var best = (Offset: 0, Sad: double.MaxValue);
        for (var offset = 0; offset + part.Length <= full.Length; offset++)
        {
            double sad = 0;
            for (var i = 0; i < part.Length && sad < best.Sad; i++)
            {
                sad += Math.Abs(full[offset + i] - part[i]);
            }

            if (sad < best.Sad)
            {
                best = (offset, sad);
            }
        }

        return horizontal ? (best.Offset, 0) : (0, best.Offset);
    }

    /// <summary>Mean of all bands per column (horizontal) or per row.</summary>
    private static double[] Profile(Image img, bool horizontal)
    {
        using var grey = img.Colourspace(Enums.Interpretation.Bw)[0].Cast(Enums.BandFormat.Double);
        using var line = horizontal ? grey.Shrinkv(grey.Height) : grey.Shrinkh(grey.Width);
        return line.WriteToMemory<double>();
    }

    private static double Median(Action action)
    {
        var times = new double[3];
        for (var i = 0; i < times.Length; i++)
        {
            var sw = Stopwatch.StartNew();
            action();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(times);
        return times[1];
    }
}
