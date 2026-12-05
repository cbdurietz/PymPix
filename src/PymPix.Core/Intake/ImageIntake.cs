using NetVips;

namespace PymPix.Core.Intake;

public enum IntakeError
{
    None,
    TooLarge,           // file bytes over the cap        → HTTP 413
    UnsupportedFormat,  // unknown, blocked or mismatched → HTTP 415
    CameraRaw,          // explicitly not supported       → HTTP 415
    TooManyPixels,      // frame pixels or dimensions     → HTTP 422
    TooManyFrames,      // frames or total pixels         → HTTP 422
    Corrupt,            // header or pixel data broken    → HTTP 422
}

public sealed record IntakeResult(
    IntakeError Error,
    string? Detail,
    InputFormat Format,
    int Width = 0,
    int Height = 0,
    int Frames = 1)
{
    public bool Accepted => Error == IntakeError.None;

    public static IntakeResult Reject(IntakeError error, string detail, InputFormat format = InputFormat.Unknown) =>
        new(error, detail, format);
}

/// <summary>
/// Pipeline step 1: decide whether an upload may be decoded at all, using only the
/// bytes and the image header. Nothing here decodes pixel data.
/// </summary>
public static class ImageIntake
{
    public static IntakeResult Check(byte[] data, ImageLimits limits)
    {
        if (data.LongLength > limits.MaxBytes)
        {
            return IntakeResult.Reject(IntakeError.TooLarge, $"{data.LongLength} bytes > {limits.MaxBytes}");
        }

        if (CameraRawDetector.IsCameraRaw(data, out var rawReason))
        {
            return IntakeResult.Reject(IntakeError.CameraRaw, rawReason!, InputFormat.Tiff);
        }

        var format = FormatSniffer.Detect(data);
        if (!LoaderPolicy.Allowed.Contains(format))
        {
            return IntakeResult.Reject(IntakeError.UnsupportedFormat, $"format {format} not accepted", format);
        }

        Image header;
        try
        {
            // Header only: libvips reads metadata here; pixels are decoded on first use.
            header = Image.NewFromBuffer(data, access: Enums.Access.Sequential, failOn: limits.FailOn);
        }
        catch (VipsException ex)
        {
            return IntakeResult.Reject(IntakeError.Corrupt, FirstLine(ex), format);
        }

        using (header)
        {
            // The loader libvips picked must match what the bytes say.
            var loader = header.Contains("vips-loader") ? (string)header.Get("vips-loader") : "";
            if (!loader.StartsWith(LoaderPolicy.LoaderNicknames[format], StringComparison.Ordinal))
            {
                return IntakeResult.Reject(IntakeError.UnsupportedFormat, $"sniffed {format}, libvips chose {loader}", format);
            }

            var frames = header.Contains("n-pages") ? (int)header.Get("n-pages") : 1;
            var width = header.Width;
            var height = header.Height;   // one page: loaded with the default n=1
            var pixels = (long)width * height;

            if (width > limits.MaxDimension || height > limits.MaxDimension || pixels > limits.MaxPixels)
            {
                return new IntakeResult(IntakeError.TooManyPixels, $"{width}x{height} = {pixels / 1e6:0.0} MP", format, width, height, frames);
            }

            if (frames > limits.MaxFrames || pixels * frames > limits.MaxTotalPixels)
            {
                return new IntakeResult(IntakeError.TooManyFrames, $"{frames} frames of {width}x{height}", format, width, height, frames);
            }

            return new IntakeResult(IntakeError.None, null, format, width, height, frames);
        }
    }

    internal static string FirstLine(Exception ex) => ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? ex.GetType().Name;
}
