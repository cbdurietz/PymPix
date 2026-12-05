using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace PymPix.Api.Storage;

/// <summary>A finished output plus the response headers that describe it.</summary>
public sealed record CachedImage(byte[] Bytes, string ContentType, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// Output cache in Blob Storage: the cache key is the blob name, so a hit is one download and
/// a miss costs one encode and one upload. Behind the CDN this is the second cache layer:
/// an edge miss for an output that exists here never re-encodes.
/// </summary>
public sealed class BlobOutputCache(BlobContainerClient container)
{
    public async Task<CachedImage?> TryGetAsync(string key, CancellationToken ct)
    {
        try
        {
            var result = await container.GetBlobClient(BlobName(key)).DownloadContentAsync(ct);
            var details = result.Value.Details;
            return new CachedImage(result.Value.Content.ToArray(), details.ContentType, details.Metadata.AsReadOnly());
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public Task PutAsync(string key, CachedImage image, CancellationToken ct) =>
        container.GetBlobClient(BlobName(key)).UploadAsync(
            BinaryData.FromBytes(image.Bytes),
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = image.ContentType },
                Metadata = image.Headers.ToDictionary(),
            },
            ct);

    // Two-character prefix folders keep listings manageable; the key is a hex hash.
    private static string BlobName(string key) => $"{key[..2]}/{key}";
}
