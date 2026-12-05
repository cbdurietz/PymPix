using NetVips;
using PymPix.Core;

namespace PymPix.Bench;

internal static class ReferenceLoader
{
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp", ".tif", ".tiff", ".gif", ".avif", ".heic"];

    public static List<string> FindImages(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Order()
            .ToList();

    /// <summary>Load, normalize, optionally downscale, and materialize in memory.</summary>
    public static Image Load(string path, int? width)
    {
        using var loaded = Image.NewFromFile(path);
        var normalized = ImageNormalizer.Normalize(loaded);
        if (width is { } w)
        {
            normalized = ImageNormalizer.ResizeToWidth(normalized, w);
        }

        return normalized.CopyMemory();
    }
}
