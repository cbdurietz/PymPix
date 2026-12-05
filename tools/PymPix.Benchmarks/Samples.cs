using NetVips;
using PymPix.Core.Intake;

namespace PymPix.Benchmarks;

/// <summary>
/// Source images and process-wide libvips settings shared by every benchmark.
/// </summary>
/// <remarks>
/// Sources:
/// <list type="bullet">
/// <item><c>kodak</c>: images/kodak/kodim23.png (768×512 PNG; <c>./scripts/fetch-kodak.ps1</c>), or the file named by
/// <c>PYMPIX_BENCH_IMAGE</c>. Without either, a synthetic 768×512 image, and a warning.</item>
/// <item><c>phone</c>: the same picture enlarged to 4032×3024 and saved as a q90 JPEG, the size of a 12 MP phone photo,
/// so JPEG shrink-on-load is part of the measurement.</item>
/// </list>
/// </remarks>
public static class Samples
{
    public const string Kodak = "kodak";
    public const string Phone = "phone";

    private static readonly Lazy<byte[]> KodakBytes = new(LoadKodak);
    private static readonly Lazy<byte[]> PhoneBytes = new(MakePhone);

    public static byte[] Get(string name) => name switch
    {
        Kodak => KodakBytes.Value,
        Phone => PhoneBytes.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>
    /// Call from every [GlobalSetup]. libvips' operation cache must be off: with it, repeating the same
    /// operation on the same input returns the cached result and the benchmark measures a lookup.
    /// </summary>
    public static void Setup()
    {
        Cache.Max = 0;
        LoaderPolicy.ApplyDefault();
        if (int.TryParse(Environment.GetEnvironmentVariable("PYMPIX_VIPS_CONCURRENCY"), out var threads))
        {
            NetVips.NetVips.Concurrency = threads;
        }
    }

    private static byte[] LoadKodak()
    {
        var path = Environment.GetEnvironmentVariable("PYMPIX_BENCH_IMAGE") ?? FindKodak();
        if (path is not null && File.Exists(path))
        {
            return File.ReadAllBytes(path);
        }

        Console.Error.WriteLine("// WARNING: images/kodak/kodim23.png not found (run ./scripts/fetch-kodak.ps1); using a synthetic image.");
        using var noise = Image.Gaussnoise(768, 512, sigma: 30, mean: 128);
        using var rgb = noise.Bandjoin(noise.Rot180(), noise.FlipHor());
        using var soft = rgb.Gaussblur(1.2).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb);
        return soft.PngsaveBuffer();
    }

    private static byte[] MakePhone()
    {
        using var source = Image.NewFromBuffer(Get(Kodak));
        using var big = source.Resize(4032.0 / source.Width, vscale: 3024.0 / source.Height);
        return big.JpegsaveBuffer(q: 90);
    }

    /// <summary>Walks up from the binary (BenchmarkDotNet runs a generated copy under bin/) to the repository root.</summary>
    private static string? FindKodak()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PymPix.slnx")))
            {
                return Path.Combine(dir.FullName, "images", "kodak", "kodim23.png");
            }
        }

        return null;
    }
}
