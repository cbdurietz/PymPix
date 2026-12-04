using System.Globalization;

namespace PymPix.Bench;

internal sealed record BenchRow(
    string Image,
    int Width,
    int Height,
    string Encoder,
    string Format,
    int Quality,
    long Bytes,
    double EncodeMs,
    double? Ssim,
    double? Ssimulacra2,
    string? Error)
{
    public double BitsPerPixel => Bytes * 8.0 / ((long)Width * Height);

    public const string CsvHeader =
        "image,width,height,encoder,format,quality,bytes,bpp,encode_ms,ssim,ssimulacra2,error";

    public string ToCsv()
    {
        var c = CultureInfo.InvariantCulture;
        return string.Join(',',
            Quote(Image),
            Width.ToString(c),
            Height.ToString(c),
            Encoder,
            Format,
            Quality.ToString(c),
            Bytes.ToString(c),
            BitsPerPixel.ToString("0.0000", c),
            EncodeMs.ToString("0.0", c),
            Ssim?.ToString("0.000000", c) ?? "",
            Ssimulacra2?.ToString("0.00", c) ?? "",
            Quote(Error ?? ""));
    }

    public static BenchRow FromCsv(string line)
    {
        var f = SplitCsv(line);
        var c = CultureInfo.InvariantCulture;
        double? Opt(string s) => s.Length == 0 ? null : double.Parse(s, c);
        return new BenchRow(
            f[0], int.Parse(f[1], c), int.Parse(f[2], c), f[3], f[4], int.Parse(f[5], c),
            long.Parse(f[6], c), double.Parse(f[8], c), Opt(f[9]), Opt(f[10]),
            f[11].Length == 0 ? null : f[11]);
    }

    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (ch == '"') { quoted = false; }
                else { current.Append(ch); }
            }
            else if (ch == '"') { quoted = true; }
            else if (ch == ',') { fields.Add(current.ToString()); current.Clear(); }
            else { current.Append(ch); }
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static string Quote(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? "\"" + value.Replace("\"", "\"\"").Replace('\n', ' ') + "\""
            : value;
}
