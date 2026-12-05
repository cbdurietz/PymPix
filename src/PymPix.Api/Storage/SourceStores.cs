using Azure;
using Azure.Storage.Blobs;
using PymPix.Core;

namespace PymPix.Api.Storage;

/// <summary>Identity of a source image: changes whenever its bytes or its stored focal point change.</summary>
public sealed record SourceInfo(string Version, long Length, FocalPoint? Focus = null);

/// <summary>Where GET /img/{path} reads originals from.</summary>
public interface ISourceStore
{
    /// <summary>Metadata only (one cheap call); null when the source doesn't exist.</summary>
    Task<SourceInfo?> GetInfoAsync(string path, CancellationToken ct);

    Task<byte[]> ReadAsync(string path, CancellationToken ct);

    /// <summary>
    /// Rejects anything but a plain relative path: no "..", no backslashes, no empty segments.
    /// Checked before either store sees the path.
    /// </summary>
    static bool IsSafe(string path) =>
        path.Length is > 0 and <= 1024
        && !path.Contains('\\')
        && !path.StartsWith('/')
        && path.Split('/').All(s => s.Length > 0 && s != "." && s != "..");
}

/// <summary>
/// Originals from a mounted folder. Version = length + modification time. A focal point, if any,
/// is a sidecar file next to the image ("photo.jpg.focalpoint" holding "x,y"), and its time is part of the version.
/// </summary>
public sealed class FileSourceStore(string root) : ISourceStore
{
    private readonly string _root = Path.GetFullPath(root) + Path.DirectorySeparatorChar;

    public Task<SourceInfo?> GetInfoAsync(string path, CancellationToken ct)
    {
        var full = Resolve(path);
        if (full is null || !File.Exists(full))
        {
            return Task.FromResult<SourceInfo?>(null);
        }

        var info = new FileInfo(full);
        var sidecar = new FileInfo(full + ".focalpoint");
        var focus = sidecar.Exists ? FocalPoint.TryParse(File.ReadAllText(sidecar.FullName).Trim()) : null;
        var version = $"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}" + (sidecar.Exists ? $"-{sidecar.LastWriteTimeUtc.Ticks:x}" : "");
        return Task.FromResult<SourceInfo?>(new SourceInfo(version, info.Length, focus));
    }

    public Task<byte[]> ReadAsync(string path, CancellationToken ct) =>
        File.ReadAllBytesAsync(Resolve(path) ?? throw new FileNotFoundException(path), ct);

    private string? Resolve(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path));
        return full.StartsWith(_root, StringComparison.Ordinal) ? full : null;
    }
}

/// <summary>
/// Originals from a Blob container. Version = the blob's ETag. A focal point, if any, is blob metadata
/// "focalpoint" = "x,y"; setting metadata changes the ETag, so cached outputs follow it.
/// </summary>
public sealed class BlobSourceStore(BlobContainerClient container) : ISourceStore
{
    public async Task<SourceInfo?> GetInfoAsync(string path, CancellationToken ct)
    {
        try
        {
            var props = await container.GetBlobClient(path).GetPropertiesAsync(cancellationToken: ct);
            var focus = props.Value.Metadata.TryGetValue("focalpoint", out var fp) ? FocalPoint.TryParse(fp) : null;
            return new SourceInfo(props.Value.ETag.ToString().Trim('"'), props.Value.ContentLength, focus);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task<byte[]> ReadAsync(string path, CancellationToken ct)
    {
        var result = await container.GetBlobClient(path).DownloadContentAsync(ct);
        return result.Value.Content.ToArray();
    }
}
