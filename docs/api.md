# Using the API

PymPix's API resizes, crops and re-encodes images on request. It has two ways in:

- **`GET /img/{path}`** serves an image from the configured source (a folder or a Blob container), shaped by URL options. Responses are cacheable, so this is the endpoint a CDN or a web page uses.
- **`POST /optimize`** takes the image in the request body and returns the result. Nothing is cached. Use it to try options on your own files.

Both take the same [URL options](#url-options) and run the same pipeline:
1. Intake checks the format and the size limits.
2. The image is decoded, rotated upright, converted to sRGB, resized or cropped, and lightly sharpened if it was shrunk.
3. A format is chosen and the image is encoded at a fixed quality, or by quality search.
4. Finally a guardrail makes sure the result is never larger than the original.

## Start it

**Docker** (all encoders and metrics, as measured in `FINDINGS.md`):

```powershell
docker build -f Dockerfile.api -t pympix-api .
docker run --rm -p 8080:8080 -v "${PWD}/images:/images:ro" -e PymPix__SourceDir=/images pympix-api
```

The API listens on http://localhost:8080 and serves the files under `images/` at `/img/...`. `./scripts/fetch-kodak.ps1` downloads 24 free test photos into `images/kodak`.

**Without Docker:** `dotnet run --project src/PymPix.Api`, or F5 in Visual Studio. It starts on http://localhost:5080 in Development and serves `images/` from the repository root. Only the encoders built into libvips are available on Windows: `vips-jpeg`, `vips-webp`, `vips-avif`, `vips-png8`, `vips-png` and `vips-webp-lossless`. The quality metric is SSIM only.

**Smaller image:** `docker build -f Dockerfile.api --target api-chiseled -t pympix-api-chiseled .` gives a 216 MB image with only the encoders built into libvips and SSIM. Quality search with DSSIM or SSIMULACRA2, and the external encoders, need the full image.

**With Blob storage, an output cache and a CDN stand-in:** see [Local stack](#local-stack-blob-storage-and-an-edge-cache).

Check that it's up:

```powershell
curl.exe http://localhost:8080/healthz      # ok
curl.exe http://localhost:8080/info         # libvips version, available encoders and scorers, settings
```

The examples below use `curl.exe` from PowerShell. On Linux or macOS, use `curl` and write paths like `photo.jpg` without the `@"..."` quoting.

## Examples

### Serve a resized image

```powershell
# 600 px wide, height follows the aspect ratio, format chosen from the Accept header
curl.exe -o out.webp -H "Accept: image/avif,image/webp,*/*" "http://localhost:8080/img/kodak/kodim01.png?w=600"

# The same for a browser that only takes JPEG and PNG
curl.exe -o out.jpg -H "Accept: image/jpeg" "http://localhost:8080/img/kodak/kodim01.png?w=600"
```

In a web page, a plain `<img src="/img/kodak/kodim01.png?w=600">` is all it takes: the browser sends its own Accept header.

### A fixed box

```powershell
# Square thumbnail: fills 400x400 and crops the rest (fit=auto means fill when both sides are given)
curl.exe -o square.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=400"

# Fit inside 400x400 without cropping: one side ends up smaller
curl.exe -o contain.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=400&fit=fit"

# Only a height
curl.exe -o tall.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?h=300"

# Stretch to exactly 400x100, ignoring the aspect ratio (the only mode that may upscale)
curl.exe -o banner.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=100&fit=exact"
```

### Choose what the crop keeps

```powershell
# Default: libvips attention crop (skin tones, saturated colour, edges)
curl.exe -o a.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480"

# Entropy (the busiest part) or the plain centre
curl.exe -o e.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480&crop=entropy"
curl.exe -o c.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480&crop=centre"

# A focal point: the crop is centred as close as it can get to x=62%, y=42% of the image
curl.exe -o f.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480&fp=0.62,0.42"
```

Attention crop is cheap but unreliable on people and products (see `FINDINGS.md`). For images where the crop matters, set a [focal point](#focal-points).

### Force a format or a quality

```powershell
curl.exe -o out.jpg  "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=jpeg&q=85"
curl.exe -o out.avif "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=avif"
curl.exe -o out.png  "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=png"
```

An explicit `fmt` ignores the Accept header, so the response has no `Vary: Accept`.

### Let quality search pick the quality

```powershell
# The smallest WebP whose DSSIM against the resized image is at most 0.0025
curl.exe -o out.webp "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=webp&target=0.0025&metric=dssim"

# The same with SSIMULACRA2 (higher is better; 80 is about "high quality")
curl.exe -o out.webp "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=webp&target=80&metric=ssimulacra2"
```

Search encodes the image 5–7 times and costs about 7× the throughput of a fixed quality. The design keeps it for background work, not the request path. The chosen quality and score come back in `X-PymPix-Quality` and `X-PymPix-Score`.

### Use a specific encoder

```powershell
# mozjpeg's cjpeg instead of libvips' built-in JPEG encoder
curl.exe -o out.jpg "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=jpeg&encoder=mozjpeg"

# cwebp needs the output to be WebP, either by fmt or by the Accept header
curl.exe -o out.webp "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=webp&encoder=cwebp"
```

`/info` lists the encoders available in the running container.

### Optimise your own file

```powershell
curl.exe -o out.webp --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=1600&fmt=webp"
curl.exe -o out.jpg  --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=600&h=600&fp=0.5,0.3&fmt=jpeg"
```

The body is the raw file; no multipart form and no Content-Type are needed.

### See what happened

```powershell
curl.exe -s -D - -o NUL -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim01.png?w=600"
```

```
HTTP/1.1 200 OK
Content-Type: image/webp
Cache-Control: public, max-age=86400
ETag: "3f1c9a..."
Vary: Accept
Server-Timing: intake;dur=0.4, decode;dur=9.8, encode;dur=21.3, total;dur=33.1
X-PymPix-Cache: off
X-PymPix-Encoder: vips-webp
X-PymPix-Size: 600x400
X-PymPix-Encodes: 1
X-PymPix-Quality: 80
```

## URL options

All options are optional. Without any, the image is re-encoded at its own size in the best format the browser accepts.

| Option | Values | Meaning |
| --- | --- | --- |
| `w`, `h` | 1–16384 | The box in pixels. Either may be left out. The box refers to the image as displayed, after EXIF rotation. |
| `fit` | `auto` (default), `fit` or `contain`, `fill` or `cover`, `exact` | How the image goes into the box. `fit`: scale to fit inside, keep the aspect ratio. `fill`: scale to cover the box, crop the rest. `exact`: stretch to the box. `auto`: `fill` when both `w` and `h` are given, else `fit`. `fill` and `exact` need both sides. |
| `crop` | `attention` or `smart` (default), `entropy`, `centre` or `center` | What `fill` keeps when there's no focal point. |
| `fp` | `x,y`, each 0–1 | Focal point as fractions of the displayed image's width and height: `fp=0.5,0.3` is the middle, a third from the top. Overrides `crop` and any [stored focal point](#focal-points). |
| `fmt` | `auto` (default), `jpeg` or `jpg`, `webp`, `png`, `avif` | Output format. `auto` picks AVIF (only if `EnableAvif` is on), then WebP, then JPEG, or PNG for images with transparency, from the Accept header. |
| `q` | 1–100 | Fixed encoder quality. Default: 80 for JPEG, WebP and PNG (palette quality), 60 for AVIF. |
| `target` | number | Quality search: the smallest file that meets this score. Overrides `q`. |
| `metric` | `dssim` (default), `ssimulacra2`, `ssim` | The score `target` refers to. DSSIM: lower is better (0.0025 is a good start). SSIMULACRA2: higher is better (70–90). SSIM: higher is better (0.95–0.99). |
| `encoder` | a name from `/info` | Use this encoder instead of the default for the format: `vips-jpeg`, `mozjpeg`, `vips-webp`, `cwebp`, `vips-avif`, `avifenc`, `vips-png8`, `pngquant+oxipng`, `vips-png`, `oxipng`, `vips-webp-lossless`. It must write the chosen format. |

Some behaviour to know:

- **Nothing is upscaled** except with `fit=exact`. A box larger than the image returns the image at its own size. With `fill`, the box is shrunk to fit, so the shape you asked for is kept: `w=1200&h=1200` on a 768×512 image gives 512×512.
- **Light sharpening** runs after any resize that shrinks the image by at least 1.2×. It isn't a URL option; see [Configuration](#configuration).
- **Metadata is always stripped** from the output (EXIF, XMP, IPTC). The colour is converted to sRGB.
- **EXIF orientation** is applied before resizing, so `w` and `h` refer to the upright image. The exception is WebP, whose orientation tag browsers ignore, so PymPix ignores it too.
- **Animated GIF and WebP** are returned unchanged (`X-PymPix-Passthrough: animated`); no resizing in this version.
- **Never larger than the original:** if the output is at least as large as the source and wasn't resized, the source itself is returned (`X-PymPix-Passthrough: larger`). This only happens when the client accepts the source format (JPEG, PNG, or WebP) and the source has no XMP, no IPTC and no EXIF beyond an orientation tag. Otherwise the re-encoded output is served, because stripping metadata matters more than a few bytes.

## Response headers

| Header | On | Meaning |
| --- | --- | --- |
| `X-PymPix-Size` | both | Output width x height. |
| `X-PymPix-Encoder` | both | Encoder used, or `none` for an animated passthrough. |
| `X-PymPix-Quality` | both | Quality setting used (missing for lossless encoders). |
| `X-PymPix-Score` | both | Score reached, with quality search only. |
| `X-PymPix-Encodes` | both | Number of encodes: 1, the number of search probes, or 0 for an animated passthrough. |
| `X-PymPix-Passthrough` | both | `animated` or `larger`: the original was returned unchanged. |
| `X-PymPix-Cache` | `/img` | `hit` (from the Blob output cache), `miss` (rendered and stored), `shared` (waited for an identical request already rendering), `off` (no output cache configured). |
| `Server-Timing` | both | Milliseconds per step: `intake`, `decode`, `encode` or `search`, `guardrail`; on `/img` also `store`, `total`, or `cache` / `shared` when nothing was rendered. Browser dev tools show it under Timing. |
| `Vary` | both | `Accept` when the format was negotiated. |
| `ETag`, `Cache-Control` | `/img` | See [Caching](#caching). |

## Caching

`/img` responses are built to be cached by a CDN and by browsers:

- **`Cache-Control: public, max-age=86400`** by default (`CacheMaxAgeSeconds`). With versioned source URLs (see the design decisions), this can be a year with `immutable`.
- **`ETag`** is the first 32 hex digits of the cache key. A request with a matching `If-None-Match` gets `304 Not Modified` without rendering.
- **`Vary: Accept`** only when the format was negotiated (`fmt=auto`). A CDN should key on the Accept *class* (AVIF, WebP or other) rather than the raw header; `FINDINGS.md` step 5 shows why.
- **The cache key** is a hash of the path, the source version, the parsed options, the Accept class and the server's sharpening settings. The source version is the Blob ETag, or size plus modification time in the folder store. Replacing a source or changing its focal point changes the key, so stale outputs are never served from the output cache.
- **Output cache:** with `CacheContainer` set, rendered outputs are stored in Blob storage under the cache key and served from there on the next request (`X-PymPix-Cache: hit`).
- **Request collapsing:** identical requests that arrive while one is rendering wait for it instead of rendering again (`shared`), unless `CollapseRequests` is off.

## Focal points

A focal point tells `fill` what to keep. It's stored per source image and applies to every crop of it, at any size. Coordinates are fractions of the displayed image (after rotation): `0,0` is the top-left corner, `1,1` the bottom-right.

**In Blob storage**, set the blob metadata `focalpoint`:

```powershell
az storage blob metadata update --container-name sources --name products/shoe.jpg --metadata focalpoint=0.42,0.35 --connection-string $cs
```

**In the folder store**, put a sidecar file next to the image, named after it plus `.focalpoint`:

```powershell
Set-Content images/kodak/kodim15.png.focalpoint "0.62,0.42"
```

- Either way the source version changes, so cached outputs are replaced on the next request without a purge.
- `fp=` in the URL overrides the stored point.
- An unreadable stored point is ignored, and the crop falls back to `crop`.

To find a point, open the image and divide the subject's pixel position by the image's width and height.

## Errors

Errors are `application/problem+json` with a `title` and a `detail`:

```json
{ "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1", "title": "Invalid size", "status": 400, "detail": "fit=fill needs both w and h" }
```

| Status | Title | When |
| --- | --- | --- |
| 400 | Bad options | An option couldn't be parsed or is out of range: `fit=sideways`, `w=0`, `q=101`, `fp=2,0.5`. |
| 400 | Invalid size | `fill` or `exact` without both sides, or a box over 40 MP. |
| 400 | Unknown encoder, Encoder mismatch, Unknown metric | `encoder` isn't available, writes another format than the chosen one, or `metric` isn't available. |
| 404 | | `/img`: the source doesn't exist, the path is unsafe (`..`, backslashes), or no source is configured. |
| 413 | Too large | The file is over 50 MiB. |
| 415 | Unsupported format | Not JPEG, PNG, GIF, WebP, TIFF, HEIF/AVIF, BMP; or camera RAW, which is refused on purpose. |
| 422 | TooManyPixels, TooManyFrames, Corrupt | Over the pixel limits, or the file is damaged (strict decoding: any decoder error rejects it). |
| 500 | Encode failed | An encoder failed. |
| 503 | Busy | All job slots are in use and the queue is full; retry later. Cache hits never wait for a slot. |

## Limits

Checked from the file header before anything is decoded:

| Limit | Value |
| --- | --- |
| File size | 50 MiB |
| Pixels per frame | 40 MP |
| Width or height | 16,384 px |
| Frames | 300 |
| Pixels across all frames | 100 MP |

## Configuration

Settings come from the `PymPix` section, lowest to highest precedence:

| Source | Holds | Committed |
| --- | --- | --- |
| `appsettings.json` | Defaults for every environment; no paths, no secrets | Yes |
| `appsettings.Development.json` | Local settings: `SourceDir` (relative to the project folder), verbose logging. Not published, so never in the container | Yes |
| User secrets (Development only) | Credentials, for example `dotnet user-secrets set "PymPix:BlobConnectionString" "<value>" --project src/PymPix.Api` | No (stored in your user profile) |
| Environment variables | Container and CI settings: `PymPix__MaxJobs=4` and so on (double underscore) | No |

| Setting | Default | Meaning |
| --- | --- | --- |
| `SourceDir` | none | Folder served by `/img`. Relative paths are relative to the project folder. |
| `BlobConnectionString` | none | Azure Storage connection string (Azurite locally). Production should use a managed identity instead. |
| `SourceContainer` | none | Blob container with the originals; replaces `SourceDir` when set. |
| `CacheContainer` | none | Blob container for rendered outputs; none disables the output cache. |
| `CacheMaxAgeSeconds` | 86400 | `Cache-Control` max-age for `/img`. |
| `CollapseRequests` | true | Identical concurrent misses render once. |
| `MaxJobs` | CPU count | Image jobs running at once. Size it from memory: about 130 MB per job (see `FINDINGS.md` step 4). |
| `MaxQueue` | 64 | Requests waiting for a job slot before `503 Busy`. |
| `EnableAvif` | false | Offer AVIF in format negotiation. `fmt=avif` works either way. |
| `SharpenSigma`, `SharpenM1`, `SharpenM2` | 0.5, 0, 1 | Light sharpening after a downscale (libvips `sharpen`). `SharpenSigma=0` turns it off; `SharpenM2=3` is crisper but costs 9–16% more bytes. |
| `VipsConcurrency` | libvips default | Threads per libvips operation. The Docker image sets `VIPS_CONCURRENCY=1`, which measured best under load. |
| `VipsCacheMax` | 0 | libvips operation cache; 0 because request buffers are never reused. |

The Docker image also sets `MALLOC_ARENA_MAX=2`, which halved peak memory under load (`FINDINGS.md` step 4).

External tools are found on `PATH`. `PYMPIX_TOOL_<NAME>` overrides one, for example `PYMPIX_TOOL_CJPEG=/opt/mozjpeg/bin/cjpeg`.

## Local stack: Blob storage and an edge cache

`deploy/local/docker-compose.yml` runs Azurite (Blob storage), the API with a Blob source and output cache, and nginx standing in for a CDN:

```powershell
docker build -f Dockerfile.api -t pympix-api .
docker compose -f deploy/local/docker-compose.yml up -d
./scripts/seed-azurite.ps1        # uploads images/kodak, phone, graphics, product to the "sources" container

curl.exe -s -D - -o NUL -H "Accept: image/webp" "http://localhost:8090/img/kodak/kodim01.png?w=400"   # X-PymPix-Cache: miss
curl.exe -s -D - -o NUL -H "Accept: image/webp" "http://localhost:8090/img/kodak/kodim01.png?w=400"   # X-PymPix-Cache: hit

docker compose -f deploy/local/docker-compose.yml down -v   # stop and delete the data
```

| Port | What |
| --- | --- |
| 8090 | API with request collapsing |
| 8091 | API without request collapsing |
| 8081 | Edge keyed on the URL only (shows wrong-format responses) |
| 8082 | Edge that honours `Vary: Accept` (shows cache fragmentation) |
| 8083 | Edge with a normalised Accept-class key and an outage fallback to the original in Blob |

The edges add `X-Edge-Cache`. `./scripts/run-step5.ps1` runs the step 5 measurements against a freshly seeded stack.
