using NetVips;

namespace PymPix.Core.Metrics;

/// <summary>
/// An image in metric form (3-band 8-bit sRGB, alpha flattened), with a PNG copy
/// written on first use for scorers that run as external programs.
/// </summary>
public sealed class MetricImage : IDisposable
{
    private readonly string _scratchDir;
    private string? _png;

    private MetricImage(Image image, string scratchDir)
    {
        Image = image;
        _scratchDir = scratchDir;
    }

    public Image Image { get; }

    public static MetricImage From(Image image, string scratchDir) =>
        new(ImageNormalizer.ForMetric(image).CopyMemory(), scratchDir);

    public static MetricImage Decode(byte[] encoded, string scratchDir)
    {
        using var decoded = Image.NewFromBuffer(encoded);
        return From(decoded, scratchDir);
    }

    public string PngPath
    {
        get
        {
            if (_png is null)
            {
                Directory.CreateDirectory(_scratchDir);
                _png = Path.Combine(_scratchDir, Guid.NewGuid().ToString("N") + ".png");
                Image.Pngsave(_png, compression: 1);
            }

            return _png;
        }
    }

    public void Dispose()
    {
        Image.Dispose();
        if (_png is not null && File.Exists(_png))
        {
            File.Delete(_png);
        }
    }
}
