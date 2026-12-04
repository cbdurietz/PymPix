using NetVips;
using PymPix.Core.Tools;

namespace PymPix.Core.Encoding;

/// <summary>
/// Encoders that run a command-line tool as a subprocess. Each call writes the
/// input to a temp folder, runs the tool, and reads the output back, so the
/// measured time includes that overhead, as it would in production.
/// </summary>
public abstract class ExternalEncoder : IImageEncoder
{
    protected static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    private readonly string[] _toolNames;
    private readonly Lazy<Dictionary<string, string?>> _tools;

    protected ExternalEncoder(params string[] toolNames)
    {
        _toolNames = toolNames;
        _tools = new Lazy<Dictionary<string, string?>>(
            () => _toolNames.ToDictionary(t => t, ToolLocator.Find));
    }

    public abstract string Name { get; }

    public abstract OutputFormat Format { get; }

    public string? UnavailableReason
    {
        get
        {
            var missing = _tools.Value.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList();
            return missing.Count == 0 ? null : "not found: " + string.Join(", ", missing);
        }
    }

    public virtual bool IsLossless => false;

    protected string Tool(string name) =>
        _tools.Value[name] ?? throw new InvalidOperationException($"{name} not found");

    public byte[] Encode(Image image, int quality)
    {
        var dir = Path.Combine(Path.GetTempPath(), "pympix", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var output = EncodeInDirectory(image, quality, dir);
            return File.ReadAllBytes(output);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Encode into <paramref name="dir"/> and return the output file path.</summary>
    protected abstract string EncodeInDirectory(Image image, int quality, string dir);

    /// <summary>Lossless, fast PNG as tool input.</summary>
    protected static string WritePngInput(Image image, string dir)
    {
        var path = Path.Combine(dir, "in.png");
        image.Pngsave(path, compression: 1, keep: Enums.ForeignKeep.None);
        return path;
    }
}

/// <summary>mozjpeg's cjpeg; its defaults already include trellis, progressive and quant table 3.</summary>
public sealed class MozjpegEncoder() : ExternalEncoder("cjpeg")
{
    public override string Name => "mozjpeg";

    public override OutputFormat Format => OutputFormat.Jpeg;

    protected override string EncodeInDirectory(Image image, int quality, string dir)
    {
        var input = Path.Combine(dir, "in.ppm");
        WritePpm(image, input);

        var output = Path.Combine(dir, "out.jpg");
        ProcessRunner.RunChecked(Tool("cjpeg"),
            ["-quality", quality.ToString(), "-optimize", "-progressive", "-outfile", output, input],
            Timeout);
        return output;
    }

    /// <summary>
    /// Binary PPM (P6) written by hand: the Linux NetVips.Native build has no ppmsave,
    /// and this cjpeg is built without PNG input.
    /// </summary>
    private static void WritePpm(Image image, string path)
    {
        var rgb = image.HasAlpha() ? image.Flatten(background: [255, 255, 255]) : image;
        if (rgb.Bands != 3)
        {
            rgb = rgb.Colourspace(Enums.Interpretation.Srgb);
        }

        var pixels = rgb.Cast(Enums.BandFormat.Uchar).WriteToMemory<byte>();
        using var file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{rgb.Width} {rgb.Height}\n255\n"));
        file.Write(pixels);
    }
}

/// <summary>libwebp's cwebp, method 6, sharp YUV; same settings as <see cref="VipsWebpEncoder"/>.</summary>
public sealed class CwebpEncoder() : ExternalEncoder("cwebp")
{
    public override string Name => "cwebp";

    public override OutputFormat Format => OutputFormat.WebP;

    protected override string EncodeInDirectory(Image image, int quality, string dir)
    {
        var input = WritePngInput(image, dir);
        var output = Path.Combine(dir, "out.webp");
        ProcessRunner.RunChecked(Tool("cwebp"),
            ["-quiet", "-q", quality.ToString(), "-m", "6", "-sharp_yuv", "-metadata", "none", "-o", output, input],
            Timeout);
        return output;
    }
}

/// <summary>libavif's avifenc, speed 5, 4:2:0, all threads; matches <see cref="VipsAvifEncoder"/> effort 4.</summary>
public sealed class AvifencEncoder() : ExternalEncoder("avifenc")
{
    public override string Name => "avifenc";

    public override OutputFormat Format => OutputFormat.Avif;

    protected override string EncodeInDirectory(Image image, int quality, string dir)
    {
        var input = WritePngInput(image, dir);
        var output = Path.Combine(dir, "out.avif");
        ProcessRunner.RunChecked(Tool("avifenc"),
            ["-q", quality.ToString(), "-s", "5", "-y", "420", "-j", "all", "--ignore-exif", "--ignore-xmp", input, output],
            Timeout);
        return output;
    }
}

/// <summary>oxipng -o 4 on a lossless PNG: lossless, picks bit depth, palette and filters itself.</summary>
public sealed class OxipngEncoder() : ExternalEncoder("oxipng")
{
    public override string Name => "oxipng";

    public override OutputFormat Format => OutputFormat.Png;

    public override bool IsLossless => true;

    protected override string EncodeInDirectory(Image image, int quality, string dir)
    {
        var input = WritePngInput(image, dir);
        var output = Path.Combine(dir, "out.png");
        ProcessRunner.RunChecked(Tool("oxipng"),
            ["-o", "4", "--strip", "safe", "--quiet", "--out", output, input],
            Timeout);
        return output;
    }
}

/// <summary>pngquant (quality 0–q, speed 1) followed by oxipng -o 4.</summary>
public sealed class PngquantOxipngEncoder() : ExternalEncoder("pngquant", "oxipng")
{
    public override string Name => "pngquant+oxipng";

    public override OutputFormat Format => OutputFormat.Png;

    protected override string EncodeInDirectory(Image image, int quality, string dir)
    {
        var input = WritePngInput(image, dir);
        var quantized = Path.Combine(dir, "q.png");
        ProcessRunner.RunChecked(Tool("pngquant"),
            ["--quality", $"0-{quality}", "--speed", "1", "--strip", "--force", "--output", quantized, "--", input],
            Timeout);

        var output = Path.Combine(dir, "out.png");
        ProcessRunner.RunChecked(Tool("oxipng"),
            ["-o", "4", "--strip", "safe", "--quiet", "--out", output, quantized],
            Timeout);
        return output;
    }
}
