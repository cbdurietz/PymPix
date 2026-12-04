using NetVips;

namespace PymPix.Core.Tests;

internal static class TestImages
{
    /// <summary>A smooth RGB gradient with some structure: compressible but not trivial.</summary>
    public static Image Gradient(int width = 256, int height = 128)
    {
        var xyz = Image.Xyz(width, height);
        var x = xyz[0];
        var y = xyz[1];
        var r = x * (255.0 / width);
        var g = y * (255.0 / height);
        var b = ((x + y) % 32) * 8.0;
        return r.Bandjoin(g, b).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb).CopyMemory();
    }
}
