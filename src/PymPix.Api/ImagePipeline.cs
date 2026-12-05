using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using NetVips;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;
using PymPix.Core.Metrics;
using PymPix.Core.Search;

namespace PymPix.Api;

public sealed class PipelineException(int status, string title, string detail) : Exception(detail)
{
    public int Status { get; } = status;

    public string Title { get; } = title;
}

public sealed record PipelineOutput(
    byte[] Bytes,
    string ContentType,
    string Encoder,
    int? Quality,
    double? Score,
    int Encodes,
    string? Passthrough,
    int Width,
    int Height,
    IReadOnlyList<(string Name, double Ms)> Timings)
{
    public string ServerTiming => string.Join(", ",
        Timings.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Name};dur={t.Ms:0.0}")));
}

/// <summary>
/// The request path: intake → decode, fit or smart-crop (gamma-space thumbnail, shrink-on-load) → choose format
/// → encode at fixed quality or by quality search → "never larger than the original" guardrail.
/// Runs synchronously on the calling thread; the endpoint limits how many run at once.
/// </summary>
public sealed class ImagePipeline
{
    private static readonly Dictionary<OutputFormat, string> DefaultEncoder = new()
    {
        [OutputFormat.Jpeg] = "vips-jpeg",
        [OutputFormat.WebP] = "vips-webp",
        [OutputFormat.Avif] = "vips-avif",
        [OutputFormat.Png] = "vips-png8",
    };

    // Quality bar: SSIMULACRA2 70 on every image (design decision). These are the lowest fixed qualities that
    // reached it on every photo at every served size, after resize and light sharpening (FINDINGS, quality bar).
    // PNG is palette quality: the bar wasn't applied to it, because palette PNG is for flat graphics.
    // A search target (target=, metric=) replaces them per request.
    private static readonly Dictionary<OutputFormat, int> DefaultQuality = new()
    {
        [OutputFormat.Jpeg] = 80,
        [OutputFormat.WebP] = 84,
        [OutputFormat.Avif] = 60,
        [OutputFormat.Png] = 80,
    };

    private readonly ApiOptions _options;
    private readonly ImageLimits _limits = ImageLimits.Default;
    private readonly Dictionary<string, IImageEncoder> _encoders;
    private readonly Dictionary<string, IQualityScorer> _scorers = new();

    private long _jobs;
    private long _active;
    private long _failed;

    public ImagePipeline(IOptions<ApiOptions> options)
    {
        _options = options.Value;
        _encoders = EncoderCatalog.All()
            .Where(e => e.UnavailableReason is null)
            .ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

        _scorers["ssim"] = new SsimScorer();
        if (DssimScorer.TryCreate() is { } dssim)
        {
            _scorers["dssim"] = dssim;
        }

        if (Ssimulacra2Scorer.TryCreate() is { } s2)
        {
            _scorers["ssimulacra2"] = s2;
        }
    }

    public ImageLimits Limits => _limits;

    public IEnumerable<string> Encoders => _encoders.Keys;

    public IEnumerable<string> Scorers => _scorers.Keys;

    public object Counters => new { jobs = Interlocked.Read(ref _jobs), active = Interlocked.Read(ref _active), failed = Interlocked.Read(ref _failed) };

    public PipelineOutput Process(byte[] input, ImageRequest request, string? accept)
    {
        Interlocked.Increment(ref _jobs);
        Interlocked.Increment(ref _active);
        try
        {
            return ProcessCore(input, request, accept);
        }
        catch (PipelineException)
        {
            Interlocked.Increment(ref _failed);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    private PipelineOutput ProcessCore(byte[] input, ImageRequest request, string? accept)
    {
        var timings = new List<(string, double)>();
        var sw = Stopwatch.StartNew();
        double Lap()
        {
            var ms = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            return ms;
        }

        // 1. Intake: bytes and header only.
        var intake = ImageIntake.Check(input, _limits);
        timings.Add(("intake", Lap()));
        if (!intake.Accepted)
        {
            throw intake.Error switch
            {
                IntakeError.TooLarge => new PipelineException(413, "Too large", intake.Detail!),
                IntakeError.UnsupportedFormat or IntakeError.CameraRaw => new PipelineException(415, "Unsupported format", intake.Detail!),
                _ => new PipelineException(422, intake.Error.ToString(), intake.Detail!),
            };
        }

        // Animated GIF and WebP pass through unchanged in v1 (design decision).
        if (intake.Frames > 1 && intake.Format is InputFormat.Gif or InputFormat.WebP)
        {
            return new PipelineOutput(input, ContentType(intake.Format), "none", null, null, 0, "animated",
                intake.Width, intake.Height, timings);
        }

        // 2–3. Decode, rotate, sRGB, fit or crop to the box (gamma space, shrink-on-load), sharpen lightly.
        if (request.Resize.Validate(_limits.MaxPixels) is { } invalid)
        {
            throw new PipelineException(400, "Invalid size", invalid);
        }

        Image image;
        try
        {
            image = ImageDecoder.Decode(input, request.Resize, _limits.FailOn, _options.Sharpen);
        }
        catch (VipsException ex)
        {
            throw new PipelineException(422, "Corrupt", FirstLine(ex));
        }

        timings.Add(("decode", Lap()));

        using (image)
        {
            // 4. Format and encoder.
            var format = request.Format ?? Negotiate(accept, HasRealAlpha(image));
            if (format == OutputFormat.Avif && request.AutoFormat && !_options.EnableAvif)
            {
                format = OutputFormat.WebP;
            }

            var encoderName = request.Encoder ?? DefaultEncoder[format];
            if (!_encoders.TryGetValue(encoderName, out var encoder))
            {
                throw new PipelineException(400, "Unknown encoder", $"'{encoderName}' is not available");
            }

            if (encoder.Format != format)
            {
                throw new PipelineException(400, "Encoder mismatch", $"{encoder.Name} writes {encoder.Format}, not {format}");
            }

            // 5. Encode: fixed quality, or the smallest file that meets the target.
            byte[] bytes;
            int? quality;
            double? score = null;
            int encodes;
            try
            {
                if (request.Target is { } target && !encoder.IsLossless)
                {
                    var result = Search(encoder, image, request.Metric, target);
                    (bytes, quality, score, encodes) = (result.Bytes, result.Quality, result.Score, result.Encodes);
                    timings.Add(("search", Lap()));
                }
                else
                {
                    quality = encoder.IsLossless ? null : request.Quality ?? DefaultQuality[format];
                    bytes = encoder.Encode(image, quality ?? 100);
                    encodes = 1;
                    timings.Add(("encode", Lap()));
                }
            }
            catch (Exception ex) when (ex is VipsException or InvalidOperationException or TimeoutException)
            {
                throw new PipelineException(500, "Encode failed", FirstLine(ex));
            }

            // 6. Guardrail: never serve something larger than the untouched original,
            // but only when the original can be served as is. "Not resized" compares pixel
            // counts: the decoded image is already autorotated, so width and height may swap.
            var resized = (long)image.Width * image.Height != (long)intake.Width * intake.Height;
            if (bytes.Length >= input.Length && !resized
                && CanServeOriginal(input, intake.Format, format, request.AutoFormat, accept))
            {
                timings.Add(("guardrail", Lap()));
                return new PipelineOutput(input, ContentType(intake.Format), encoder.Name, quality, score, encodes, "larger",
                    image.Width, image.Height, timings);
            }

            return new PipelineOutput(bytes, ContentType(format), encoder.Name, quality, score, encodes, null,
                image.Width, image.Height, timings);
        }
    }

    private SearchResult Search(IImageEncoder encoder, Image image, string metric, double target)
    {
        if (!_scorers.TryGetValue(metric, out var scorer))
        {
            throw new PipelineException(400, "Unknown metric", $"'{metric}' is not available");
        }

        var scratch = Path.Combine(Path.GetTempPath(), "pympix-api", Guid.NewGuid().ToString("N"));
        try
        {
            using var reference = MetricImage.From(image, scratch);
            return QualitySearch.Bisect(
                encoder,
                image,
                bytes =>
                {
                    using var distorted = MetricImage.Decode(bytes, scratch);
                    return scorer.Score(reference, distorted);
                },
                s => scorer.Meets(s, target));
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    /// <summary>Accept header → AVIF, then WebP, then JPEG (PNG when the image has transparency).</summary>
    internal static OutputFormat Negotiate(string? accept, bool alpha)
    {
        if (Accepts(accept, "image/avif"))
        {
            return OutputFormat.Avif;
        }

        if (Accepts(accept, "image/webp"))
        {
            return OutputFormat.WebP;
        }

        return alpha ? OutputFormat.Png : OutputFormat.Jpeg;
    }

    internal static bool Accepts(string? accept, string mediaType) =>
        accept is not null && accept.Split(',').Any(part =>
        {
            var pieces = part.Split(';', StringSplitOptions.TrimEntries);
            return pieces[0].Equals(mediaType, StringComparison.OrdinalIgnoreCase)
                && !pieces.Skip(1).Any(p => p.Replace(" ", "") is "q=0" or "q=0.0" or "q=0.00" or "q=0.000");
        });

    /// <summary>An alpha band that is fully opaque doesn't need a PNG.</summary>
    private static bool HasRealAlpha(Image image)
    {
        if (!image.HasAlpha())
        {
            return false;
        }

        using var alpha = image.ExtractBand(image.Bands - 1);
        return alpha.Min() < 255;
    }

    /// <summary>
    /// The original may only stand in when the client can take its format and it carries no
    /// metadata: serving it would otherwise leak EXIF (GPS) that the pipeline strips.
    /// One exception: a JPEG whose EXIF holds only the orientation tag, as stored originals
    /// keep it when jpegtran can't rotate losslessly. Browsers apply that tag themselves.
    /// </summary>
    private static bool CanServeOriginal(byte[] input, InputFormat inputFormat, OutputFormat chosen, bool auto, string? accept)
    {
        OutputFormat? original = inputFormat switch
        {
            InputFormat.Jpeg => OutputFormat.Jpeg,
            InputFormat.Png => OutputFormat.Png,
            InputFormat.WebP => OutputFormat.WebP,
            _ => null,
        };

        var formatOk = original is { } o && (o == chosen
            || (auto && (o is OutputFormat.Jpeg or OutputFormat.Png || Accepts(accept, "image/webp"))));
        if (!formatOk)
        {
            return false;
        }

        using var header = Image.NewFromBuffer(input, access: Enums.Access.Sequential);
        var fields = header.GetFields();
        if (fields.Any(f => f is "xmp-data" or "iptc-data"))
        {
            return false;
        }

        return !fields.Contains("exif-data")
            || (inputFormat == InputFormat.Jpeg && OrientationExif.IsOrientationOnly((byte[])header.Get("exif-data")));
    }

    private static string ContentType(OutputFormat format) => format switch
    {
        OutputFormat.Jpeg => "image/jpeg",
        OutputFormat.WebP => "image/webp",
        OutputFormat.Avif => "image/avif",
        OutputFormat.Png => "image/png",
        _ => "application/octet-stream",
    };

    private static string ContentType(InputFormat format) => format switch
    {
        InputFormat.Jpeg => "image/jpeg",
        InputFormat.Png => "image/png",
        InputFormat.Gif => "image/gif",
        InputFormat.WebP => "image/webp",
        InputFormat.Tiff => "image/tiff",
        InputFormat.Heif => "image/heif",
        _ => "application/octet-stream",
    };

    private static string FirstLine(Exception ex) =>
        ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? ex.GetType().Name;
}
