using BenchmarkDotNet.Attributes;
using NetVips;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;

namespace PymPix.Benchmarks;

/// <summary>Intake reads only the header: it should cost microseconds whatever the image size.</summary>
[BenchmarkCategory("core")]
public class IntakeBenchmarks
{
    private byte[] _data = [];

    [Params(Samples.Kodak, Samples.Phone)]
    public string Source { get; set; } = Samples.Kodak;

    [GlobalSetup]
    public void Setup()
    {
        Samples.Setup();
        _data = Samples.Get(Source);
    }

    [Benchmark(Description = "FormatSniffer.Detect")]
    public InputFormat Sniff() => FormatSniffer.Detect(_data);

    [Benchmark(Description = "ImageIntake.Check")]
    public bool Check() => ImageIntake.Check(_data, ImageLimits.Default).Accepted;
}

/// <summary>
/// Decode, rotate, resize or crop to a 400×400 box: one libvips thumbnail call. Shows what each crop
/// mode costs on top of a plain fit, and how much shrink-on-load saves on a large JPEG.
/// </summary>
[BenchmarkCategory("core")]
public class ResizeBenchmarks
{
    private byte[] _data = [];
    private ResizeSpec _spec = new(400, 400);

    [Params(Samples.Kodak, Samples.Phone)]
    public string Source { get; set; } = Samples.Kodak;

    [Params("fit", "fill-centre", "fill-attention", "fill-entropy", "fill-focal")]
    public string Mode { get; set; } = "fit";

    [GlobalSetup]
    public void Setup()
    {
        Samples.Setup();
        _data = Samples.Get(Source);
        _spec = Mode switch
        {
            "fit" => new ResizeSpec(400, 400, FitMode.Fit),
            "fill-centre" => new ResizeSpec(400, 400, FitMode.Fill, CropMode.Centre),
            "fill-attention" => new ResizeSpec(400, 400, FitMode.Fill, CropMode.Attention),
            "fill-entropy" => new ResizeSpec(400, 400, FitMode.Fill, CropMode.Entropy),
            "fill-focal" => new ResizeSpec(400, 400, FitMode.Fill, Focus: new FocalPoint(0.3, 0.5)),
            _ => throw new InvalidOperationException(Mode),
        };
    }

    /// <summary>Unsharpened, so the crop modes are compared alone; see <see cref="SharpenBenchmarks"/>.</summary>
    [Benchmark]
    public int Decode()
    {
        using var img = ImageDecoder.Decode(_data, _spec, sharpen: SharpenSettings.Off);
        using var pixels = img.CopyMemory();   // libvips is lazy: force the pixels
        return pixels.Width;
    }
}

/// <summary>
/// The cost of light sharpening after a downscale, against none and libvips' default strength. The phone
/// photo goes to 800 px wide, the Kodak image to 400 px (it's only 768 px, and sharpening needs a real shrink).
/// </summary>
[BenchmarkCategory("core")]
public class SharpenBenchmarks
{
    private byte[] _data = [];
    private SharpenSettings _settings = SharpenSettings.Off;
    private static readonly ResizeSpec Spec = new(800, null, FitMode.Fit);

    [Params(Samples.Kodak, Samples.Phone)]
    public string Source { get; set; } = Samples.Kodak;

    [Params("off", "light", "vips-default")]
    public string Sharpen { get; set; } = "off";

    [GlobalSetup]
    public void Setup()
    {
        Samples.Setup();
        _data = Samples.Get(Source);
        _settings = Sharpen switch
        {
            "off" => SharpenSettings.Off,
            "light" => new SharpenSettings(0.5, 0, 1),
            "vips-default" => new SharpenSettings(0.5, 0, 3),
            _ => throw new InvalidOperationException(Sharpen),
        };
    }

    [Benchmark(Description = "Decode + sharpen")]
    public int DecodeAndSharpen()
    {
        // Kodak (768 px) isn't shrunk by w=800, so request 400 for it: sharpening only follows a real shrink.
        var spec = Source == Samples.Kodak ? Spec with { Width = 400 } : Spec;
        using var img = ImageDecoder.Decode(_data, spec, sharpen: _settings);
        using var pixels = img.CopyMemory();
        return pixels.Width;
    }
}

/// <summary>
/// The built-in libvips encoders at the API's default quality, on an already decoded 600×400 image held
/// in memory: encode time only. The external tools (mozjpeg, cwebp, ...) are measured by PymPix.Bench.
/// </summary>
[BenchmarkCategory("core")]
public class EncodeBenchmarks
{
    private Image _image = null!;
    private IImageEncoder _encoder = null!;
    private int _quality;

    [Params("vips-jpeg", "vips-webp", "vips-avif", "vips-png8", "vips-webp-lossless")]
    public string Encoder { get; set; } = "vips-webp";

    [GlobalSetup]
    public void Setup()
    {
        Samples.Setup();
        using var decoded = ImageDecoder.Decode(Samples.Get(Samples.Kodak), new ResizeSpec(600, null, FitMode.Fit));
        _image = decoded.CopyMemory();
        (_encoder, _quality) = Encoder switch
        {
            "vips-jpeg" => ((IImageEncoder)new VipsJpegEncoder(), 80),
            "vips-webp" => (new VipsWebpEncoder(), 84),
            "vips-avif" => (new VipsAvifEncoder(), 60),
            "vips-png8" => (new VipsPngPaletteEncoder(), 80),
            "vips-webp-lossless" => (new VipsWebpLosslessEncoder(), 100),
            _ => throw new InvalidOperationException(Encoder),
        };
    }

    [GlobalCleanup]
    public void Cleanup() => _image.Dispose();

    [Benchmark]
    public int Encode() => _encoder.Encode(_image, _quality).Length;
}
