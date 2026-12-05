using NetVips;

namespace PymPix.Core.Intake;

/// <summary>
/// Process-wide allow-list of libvips loaders. Everything else, including the SVG,
/// UltraHDR, CSV, matrix and vips-native loaders shipped in NetVips.Native, is blocked,
/// so a crafted file cannot reach a decoder we never meant to expose.
/// </summary>
public static class LoaderPolicy
{
    public static readonly IReadOnlyDictionary<InputFormat, string> LoaderClasses = new Dictionary<InputFormat, string>
    {
        [InputFormat.Jpeg] = "VipsForeignLoadJpeg",
        [InputFormat.Png] = "VipsForeignLoadPng",
        [InputFormat.Gif] = "VipsForeignLoadNsgif",
        [InputFormat.WebP] = "VipsForeignLoadWebp",
        [InputFormat.Tiff] = "VipsForeignLoadTiff",
        [InputFormat.Heif] = "VipsForeignLoadHeif",
    };

    /// <summary>Loader nickname prefix (as in the "vips-loader" field) per format.</summary>
    public static readonly IReadOnlyDictionary<InputFormat, string> LoaderNicknames = new Dictionary<InputFormat, string>
    {
        [InputFormat.Jpeg] = "jpegload",
        [InputFormat.Png] = "pngload",
        [InputFormat.Gif] = "gifload",
        [InputFormat.WebP] = "webpload",
        [InputFormat.Tiff] = "tiffload",
        [InputFormat.Heif] = "heifload",
    };

    public static IReadOnlySet<InputFormat> Allowed { get; private set; } = new HashSet<InputFormat>();

    /// <summary>Block all loaders, then unblock the allowed ones. Global: call once at startup.</summary>
    public static void Apply(IEnumerable<InputFormat> allowed)
    {
        var set = allowed.ToHashSet();
        NetVips.NetVips.BlockUntrusted = true;
        Operation.Block("VipsForeignLoad", true);
        foreach (var format in set)
        {
            Operation.Block(LoaderClasses[format], false);
        }

        Allowed = set;
    }

    public static void ApplyDefault() => Apply(LoaderClasses.Keys);

    /// <summary>Undo <see cref="Apply"/> (tests only).</summary>
    public static void Reset()
    {
        Operation.Block("VipsForeignLoad", false);
        Allowed = new HashSet<InputFormat>();
    }
}
