using Microsoft.Extensions.Options;
using NetVips;
using PymPix.Api.Storage;
using PymPix.Core;
using PymPix.Core.Encoding;
using PymPix.Core.Intake;

namespace PymPix.Api.Tests;

/// <summary>A focal point stored with the source (sidecar file here, blob metadata in Blob) drives fill crops.</summary>
public sealed class StoredFocalPointTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pympix-focal-" + Guid.NewGuid().ToString("N"));
    private readonly FileSourceStore _store;
    private readonly ImageService _service;

    public StoredFocalPointTests()
    {
        LoaderPolicy.ApplyDefault();
        Directory.CreateDirectory(_dir);
        _store = new FileSourceStore(_dir);
        var options = Options.Create(new ApiOptions());
        _service = new ImageService(new ImagePipeline(options), new JobLimiter(options), _store, options);

        // 400x200: left half red, right half blue.
        using var red = Image.Black(200, 200, bands: 3).NewFromImage(220, 30, 30);
        using var blue = Image.Black(200, 200, bands: 3).NewFromImage(30, 30, 220);
        using var both = red.Join(blue, Enums.Direction.Horizontal).Copy(interpretation: Enums.Interpretation.Srgb);
        File.WriteAllBytes(Path.Combine(_dir, "photo.jpg"), both.JpegsaveBuffer(q: 95));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ImageRequest Square(FocalPoint? focus = null) =>
        new(100, OutputFormat.Jpeg, 90, null, "dssim", null, Height: 100, Fit: FitMode.Fill, Focus: focus);

    private async Task<(double Redness, string Key)> Render(ImageRequest request)
    {
        var (source, key, resolved) = (await _service.ResolveAsync("photo.jpg", request, "image/jpeg", CancellationToken.None))!.Value;
        var response = await _service.GetAsync("photo.jpg", source, key, resolved, "image/jpeg", CancellationToken.None);
        using var img = Image.NewFromBuffer(response.Image.Bytes);
        return (img[0].Avg() - img[2].Avg(), key);
    }

    [Fact]
    public async Task Uses_the_stored_focal_point()
    {
        File.WriteAllText(Path.Combine(_dir, "photo.jpg.focalpoint"), "0.9,0.5\n");
        Assert.True((await Render(Square())).Redness < -150);   // blue side
    }

    [Fact]
    public async Task Query_overrides_the_stored_focal_point()
    {
        File.WriteAllText(Path.Combine(_dir, "photo.jpg.focalpoint"), "0.9,0.5");
        Assert.True((await Render(Square(new FocalPoint(0.1, 0.5)))).Redness > 150);   // red side
    }

    [Fact]
    public async Task Changing_the_stored_focal_point_changes_the_cache_key()
    {
        var sidecar = Path.Combine(_dir, "photo.jpg.focalpoint");
        var (_, none) = await Render(Square());
        File.WriteAllText(sidecar, "0.1,0.5");
        var (redness, left) = await Render(Square());
        File.WriteAllText(sidecar, "0.9,0.5");
        File.SetLastWriteTimeUtc(sidecar, DateTime.UtcNow.AddSeconds(5));   // a distinct mtime even on coarse clocks
        var (_, right) = await Render(Square());

        Assert.True(redness > 150);
        Assert.Equal(3, new[] { none, left, right }.Distinct().Count());
    }

    [Fact]
    public async Task Ignores_an_unreadable_sidecar()
    {
        File.WriteAllText(Path.Combine(_dir, "photo.jpg.focalpoint"), "middle");
        var info = await _store.GetInfoAsync("photo.jpg", CancellationToken.None);
        Assert.Null(info!.Focus);
        var (redness, _) = await Render(Square());
        Assert.InRange(redness, -150, 150);   // no focal point: falls back to smart crop, not an error
    }
}
