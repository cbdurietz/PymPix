# Using the API

PymPix's API resizes, crops and re-encodes images on request. It has two ways in:

- **`GET /img/{path}`** serves an image from the configured source store (a folder or a Blob container), shaped by URL options. Responses are cacheable, so this is the endpoint a CDN or a web page uses.
- **`POST /optimize`** takes the image in the request body and returns the result. Nothing is stored or cached. Use it to try options on your own files.

Both take the same [URL options](#url-options) and run the same pipeline:
1. Intake checks the format and the size limits.
2. The image is decoded, rotated upright, converted to sRGB, resized or cropped, and lightly sharpened if it was shrunk.
3. A format is chosen and the image is encoded at a fixed quality, or by quality search.
4. Finally a guardrail makes sure the result is never larger than the original.

Contents:
- [Start it](#start-it)
- [Add images](#add-images): source stores, replacing images, focal points, accepted files
- [Request images](#request-images): examples, URL options, how `fit` and `crop` work, headers, errors
- [Caching](#caching)
- [Configure and run](#configure-and-run): settings, the local stack with Blob storage and an edge cache

## Start it

**Docker** (all encoders and metrics, as measured in `FINDINGS.md`):

```powershell
docker build -f Dockerfile.api -t pympix-api .
docker run --rm -p 8080:8080 -v "${PWD}/images:/images:ro" -e PymPix__SourceDir=/images pympix-api
```

The API listens on http://localhost:8080 and serves the files under `images/` at `/img/...`. `./scripts/fetch-kodak.ps1` downloads 24 free test photos (768×512) into `images/kodak`.

**Without Docker:** `dotnet run --project src/PymPix.Api`, or F5 in Visual Studio. It starts on http://localhost:5080 in Development and serves `images/` from the repository root. Only the encoders built into libvips are available on Windows: `vips-jpeg`, `vips-webp`, `vips-avif`, `vips-png8`, `vips-png` and `vips-webp-lossless`. The quality metric is SSIM only.

**Smaller image:** `docker build -f Dockerfile.api --target api-chiseled -t pympix-api-chiseled .` gives a 216 MB image with only the encoders built into libvips and SSIM. Quality search with DSSIM or SSIMULACRA2, and the external encoders, need the full image.

**With Blob storage, an output cache and a CDN stand-in:** see [Local stack](#local-stack-blob-storage-and-an-edge-cache).

**Which port?** It depends on how the API is started:

| Started with | URL | Set by |
| --- | --- | --- |
| `dotnet run --project src/PymPix.Api`, F5 in Visual Studio, `dotnet watch` | http://localhost:5080 | `src/PymPix.Api/Properties/launchSettings.json` |
| `docker run -p 8080:8080 pympix-api` (or `pympix-api-chiseled`) | http://localhost:8080 | The container listens on 8080 (`ASPNETCORE_HTTP_PORTS` in the .NET base image); `-p <host>:8080` picks the host port |
| `docker compose -f deploy/local/docker-compose.yml up` | http://localhost:8090 (8091 without collapsing) | `deploy/local/docker-compose.yml` |
| The built `PymPix.Api.exe`, or `dotnet PymPix.Api.dll` | http://localhost:5000 | ASP.NET Core's default: `launchSettings.json` is only read by `dotnet run` and Visual Studio. This also runs in Production mode with no `SourceDir`, so `/img` returns 404 |

To choose another port, pass `--urls http://localhost:5123` to `dotnet run` or the exe, or map another host port in Docker: `-p 9000:8080`. The examples below use 8080; change the port to match how you started it. The app logs the port it uses at startup: "Now listening on: ...".

**See the options in action:** open `/demo.html` on the running API, for example http://localhost:5080/demo.html; F5 in Visual Studio opens it. The page renders one image (`kodak/kodim23.png` by default; enter another path, or use `/demo.html?path=folder/file.jpg`) with each option side by side. Each picture shows its URL, a description, and the size, bytes, format, quality and render time from the response headers. You can click the image to move the focal point, and the page ends with a form for trying any combination. The page is `src/PymPix.Api/wwwroot/demo.html`, served by the API itself, so it works on any port.

Check that it's up:

```powershell
curl.exe http://localhost:8080/healthz      # ok
curl.exe http://localhost:8080/info         # libvips version, available encoders and scorers, settings
```

The examples use `curl.exe` from PowerShell. On Linux or macOS, use `curl` and write paths like `photo.jpg` without the `@"..."` quoting.

## Add images

The API has no upload endpoint. `/img` reads originals from a source store, and you put images there with the store's own tools. Choose one store:

| Store | Setting | How to add an image | Path in the URL |
| --- | --- | --- | --- |
| Folder | `SourceDir` | Copy the file into the folder (a read-only mount is fine) | Relative to the folder: `images/kodak/kodim01.png` → `/img/kodak/kodim01.png` |
| Blob container | `BlobConnectionString` + `SourceContainer` | Upload a blob, for example with `az storage blob upload` or Storage Explorer | The blob name: blob `products/shoe.jpg` → `/img/products/shoe.jpg` |

```powershell
# Folder store
Copy-Item photo.jpg images/products/shoe.jpg

# Blob store (Azurite locally; ./scripts/seed-azurite.ps1 uploads the test sets)
az storage blob upload --container-name sources --name products/shoe.jpg --file photo.jpg --connection-string $cs
```

Paths are case-sensitive in Blob storage. A path that's empty, starts with `/`, contains `\`, `.` or `..` segments, or is over 1,024 characters gets 404.

**Replacing an image:**
- Overwrite the file or blob under the same name.
- PymPix notices through the source version: the Blob ETag, or the file's size and modification time.
- The cache key and the ETag change, so the output cache renders the new image on the next request.
- Browsers and CDNs still hold the old response until `max-age` runs out. See [Caching](#caching) for versioned URLs.

### Focal points

A focal point tells `fit=fill` what to keep. Store it with the image, and it applies to every crop of that image, at any size. Coordinates are fractions of the image as displayed (after EXIF rotation): `0,0` is the top-left corner, `1,1` the bottom-right, `0.5,0.3` the middle, a third of the way down.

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
- An unreadable stored point is ignored, and the crop falls back to the `crop` mode.

To find a point, open the image and divide the subject's pixel position by the image's width and height. A subject at (480, 200) in a 768×512 image is at `0.625,0.39`.

### Accepted files

The same rules apply to source images and to `/optimize` bodies. They're checked from the file header before anything is decoded:

| Rule | Value |
| --- | --- |
| Formats | JPEG, PNG, GIF, WebP, TIFF, HEIF (AVIF, HEIC). Camera RAW, SVG, BMP, PDF and others are refused. |
| File size | 50 MiB |
| Pixels per frame | 40 MP |
| Width or height | 16,384 px |
| Frames | 300 |
| Pixels across all frames | 100 MP |
| Damage | Decoding is strict: any decoder error rejects the file. |

Store originals at the largest size you'll ever serve. PymPix shrinks but never enlarges, except with `fit=exact`.

## Request images

### Examples

#### Serve a resized image

```powershell
# 600 px wide, height follows the aspect ratio, format chosen from the Accept header
curl.exe -o out.webp -H "Accept: image/avif,image/webp,*/*" "http://localhost:8080/img/kodak/kodim01.png?w=600"

# The same for a browser that only takes JPEG and PNG
curl.exe -o out.jpg -H "Accept: image/jpeg" "http://localhost:8080/img/kodak/kodim01.png?w=600"
```

In a web page, a plain `<img src="/img/kodak/kodim01.png?w=600">` is all it takes: the browser sends its own Accept header. For responsive images, list a few widths:

```html
<img src="/img/kodak/kodim01.png?w=600"
     srcset="/img/kodak/kodim01.png?w=300 300w, /img/kodak/kodim01.png?w=600 600w, /img/kodak/kodim01.png 768w"
     sizes="(max-width: 600px) 100vw, 600px" alt="">
```

Keep the set of widths small and fixed. Every distinct URL is a separate render and a separate cache entry.

#### A fixed box

```powershell
# Square thumbnail: fills 400x400 and crops the rest (fit=auto means fill when both sides are given)
curl.exe -o square.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=400"

# Fit inside 400x400 without cropping: 400x267
curl.exe -o contain.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=400&fit=fit"

# Only a height: 450x300
curl.exe -o tall.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?h=300"

# Stretch to exactly 400x100, ignoring the aspect ratio
curl.exe -o banner.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=100&fit=exact"
```

#### Choose what the crop keeps

```powershell
# Default: attention crop
curl.exe -o a.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480"

# Entropy or the plain centre
curl.exe -o e.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480&crop=entropy"
curl.exe -o c.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480&crop=centre"

# A focal point: the window is centred as close as it can get to x=62%, y=42% of the image
curl.exe -o f.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim15.png?w=270&h=480&fp=0.62,0.42"
```

[How `fit` and `crop` work](#how-fit-and-crop-work) explains what each mode does and when to use it.

#### Force a format or a quality

```powershell
curl.exe -o out.jpg  "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=jpeg&q=85"
curl.exe -o out.avif "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=avif"
curl.exe -o out.png  "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=png"
```

An explicit `fmt` ignores the Accept header, so the response has no `Vary: Accept`.

#### Let quality search pick the quality

```powershell
# The smallest WebP whose DSSIM against the resized image is at most 0.0018 (meets the quality bar)
curl.exe -o out.webp "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=webp&target=0.0018&metric=dssim"

# The same with SSIMULACRA2 (higher is better; 80 is about "high quality")
curl.exe -o out.webp "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=webp&target=80&metric=ssimulacra2"
```

Search encodes the image 5–7 times and costs about 7× the throughput of a fixed quality. The design keeps it for background work, not the request path. The chosen quality and score come back in `X-PymPix-Quality` and `X-PymPix-Score`.

#### Use a specific encoder

```powershell
# mozjpeg's cjpeg instead of libvips' built-in JPEG encoder
curl.exe -o out.jpg "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=jpeg&encoder=mozjpeg"

# cwebp needs the output to be WebP, either by fmt or by the Accept header
curl.exe -o out.webp "http://localhost:8080/img/kodak/kodim01.png?w=600&fmt=webp&encoder=cwebp"
```

`/info` lists the encoders available in the running container.

#### Optimise a file without storing it

```powershell
curl.exe -o out.webp --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=1600&fmt=webp"
curl.exe -o out.jpg  --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=600&h=600&fp=0.5,0.3&fmt=jpeg"
```

The body is the raw file; no multipart form and no Content-Type are needed.

#### See what happened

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
X-PymPix-Quality: 84
```

### URL options

All options are optional. Without any, the image is re-encoded at its own size in the best format the browser accepts.

| Option | Values | Meaning |
| --- | --- | --- |
| `w`, `h` | 1–16384 | The box in pixels. Either may be left out. The box refers to the image as displayed, after EXIF rotation. |
| `fit` | `auto` (default), `fit` or `contain`, `fill` or `cover`, `exact` | How the image goes into the box. See [below](#fit). |
| `crop` | `attention` or `smart` (default), `entropy`, `centre` or `center` | Where `fill` places its window when there's no focal point. See [below](#crop). |
| `fp` | `x,y`, each 0–1 | Focal point for `fill`, as fractions of the displayed image. Overrides `crop` and any [stored focal point](#focal-points). See [below](#focal-point-fp). |
| `fmt` | `auto` (default), `jpeg` or `jpg`, `webp`, `png`, `avif` | Output format. `auto` picks from the Accept header: AVIF (only if `EnableAvif` is on), then WebP, then PNG for images with transparency or JPEG for the rest. |
| `q` | 1–100 | Fixed encoder quality. Defaults: WebP 84, JPEG 80, AVIF 60, the lowest that met the quality bar (SSIMULACRA2 70) on every test photo; PNG 80 (palette quality). Ignored by lossless encoders. |
| `target` | number | Quality search: the smallest file that meets this score. Overrides `q`. |
| `metric` | `dssim` (default), `ssimulacra2`, `ssim` | The score `target` refers to. DSSIM: lower is better (0.0018 met the quality bar on every test photo; at 0.0025 about a fifth fell below it). SSIMULACRA2: higher is better (70–90). SSIM: higher is better (0.95–0.99). |
| `encoder` | a name from `/info` | Use this encoder instead of the default for the format: `vips-jpeg`, `mozjpeg`, `vips-webp`, `cwebp`, `vips-avif`, `avifenc`, `vips-png8`, `pngquant+oxipng`, `vips-png`, `oxipng`, `vips-webp-lossless`. It must write the chosen format. |

### How `fit` and `crop` work

The examples in this section put a 768×512 photo into boxes.

#### `fit`

| Mode | What happens | 768×512 into `w=400&h=400` |
| --- | --- | --- |
| `fit` (`contain`) | Scaled down until the whole image fits inside the box. The aspect ratio is kept and nothing is cut, so one side is usually shorter than the box. | 400×267 |
| `fill` (`cover`) | Scaled down until the image covers the box, then cut to the box. The aspect ratio is kept; the part that sticks out is cropped away. `crop` or `fp` decides which part stays. | Scaled to 600×400, then a 400×400 window is cut out of it |
| `exact` | Stretched or squashed to the box. The aspect ratio isn't kept. The only mode that can enlarge. | 400×400, distorted |
| `auto` (default) | `fill` when both `w` and `h` are given, otherwise `fit`. | Same as `fill` |

- With only `w` or only `h`, the other side follows the aspect ratio: `w=400` gives 400×267, `h=300` gives 450×300.
- `fill` and `exact` need both `w` and `h`; without them the request gets 400 "Invalid size".
- **Small sources:** `fit` and `fill` never enlarge. With `fit`, a box larger than the image returns the image at its own size. With `fill`, the box is shrunk proportionally until it fits inside the image, so you still get the shape you asked for: `w=1200&h=1200` gives 512×512, cut from the full height.

#### `crop`

`crop` only matters with `fill`, and only when the image and the box have different shapes. After scaling, the image is too wide or too tall for the box along one axis. The crop mode decides where along that axis the window sits; the other axis is always kept whole. With a 600×400 image in a 400×400 box, there are 200 px to remove from the width. With a square image in a square box, there's nothing to remove and every mode gives the same result.

All three modes run inside the resize, on the already shrunk image. They cost only a few milliseconds per request (times from `FINDINGS.md`, 768×512 sources):

| Mode | How it picks the window | Extra time | Good for | Watch out for |
| --- | --- | --- | --- | --- |
| `centre` | The middle. Equal amounts are cut from both ends. | ~2 ms | Images composed around the centre: product shots on a plain background, logos, graphics, anything where a predictable crop matters more than a clever one. | Off-centre subjects get cut off. |
| `attention` (default, also `smart`) | libvips builds a map of what tends to catch the eye: edges, skin-coloured pixels and strongly saturated colour. It centres the window on the strongest area, kept inside the image. | ~6 ms | A single subject away from the centre, such as a plane, a car or a person against a plain background. | It doesn't recognise faces, only skin tones and colour. In the tests it cut a face in half, cut off the top of a hat, kept one of two parrots, and slid towards a bright detail on a product shot. It often pushes the window all the way to an edge. |
| `entropy` | libvips trims thin slices off whichever end of the axis has less detail (lower entropy), over and over, until the window fits. What stays is the busiest stretch of the image. | ~22 ms | Subjects with lots of detail against a calm background. In the tests it kept whole faces where attention failed. | A plain subject in front of a busy background loses to the background. It disagrees with attention in about a third of the crops, so neither is a safe default for people. |

No mode is reliable for portraits or editorial images. For those, store a focal point.

#### Focal point (`fp`)

A focal point replaces the image analysis with a known position:

1. The image is scaled to cover the box, as with any `fill`.
2. The window is centred on the point.
3. If that would put the window partly outside the image, it's pushed back inside. So a point near an edge ends up off-centre in the window, but it's still kept.

It costs about the same as `centre`, and it takes priority over `crop`. Example: 768×512 into `w=270&h=480`. The image is scaled to 720×480, leaving 450 px of width to cut:

| Point | Window (columns of the 720 px image) |
| --- | --- |
| none, `crop=centre` | 225–495 |
| `fp=0.5,0.5` | 225–495, the same as centre |
| `fp=0.25,0.5` | 45–315, centred on column 180 |
| `fp=0.05,0.5` | 0–270: column 36 would put the window outside, so it's pushed to the left edge |

The `y` value has no effect here, because the full height is kept. It only matters when the box is wider than the image's shape and rows are cut instead.

### Other behaviour

- **Light sharpening** runs after any resize that shrinks the image by at least 1.2×. It's set on the server, not in the URL; see [Configuration](#configuration).
- **Metadata is always stripped** from the output (EXIF, XMP, IPTC). The colour is converted to sRGB.
- **EXIF orientation** is applied before resizing, so `w`, `h` and `fp` refer to the upright image. WebP is the exception: browsers ignore the orientation tag in WebP, so PymPix ignores it too.
- **Animated GIF and WebP** are returned unchanged (`X-PymPix-Passthrough: animated`). They aren't resized in this version.
- **Never larger than the original:** if the output is at least as large as the source and wasn't resized, the source itself is returned (`X-PymPix-Passthrough: larger`). This only happens when the client accepts the source format (JPEG, PNG or WebP), and the source has no XMP, no IPTC and no EXIF beyond an orientation tag. Otherwise the re-encoded output is served, because stripping metadata matters more than a few bytes.

### Response headers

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

### Errors

Errors are `application/problem+json` with a `title` and a `detail`:

```json
{ "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1", "title": "Invalid size", "status": 400, "detail": "fit=fill needs both w and h" }
```

| Status | Title | When |
| --- | --- | --- |
| 400 | Bad options | An option couldn't be parsed or is out of range: `fit=sideways`, `w=0`, `q=101`, `fp=2,0.5`. |
| 400 | Invalid size | `fill` or `exact` without both sides, or a box over 40 MP. |
| 400 | Unknown encoder, Encoder mismatch, Unknown metric | `encoder` isn't available, or writes another format than the chosen one; or `metric` isn't available. |
| 404 | | `/img`: the source doesn't exist, the path is unsafe, or no source store is configured. |
| 413 | Too large | The file is over 50 MiB. |
| 415 | Unsupported format | Not one of the [accepted formats](#accepted-files), or camera RAW, which is refused on purpose. |
| 422 | TooManyPixels, TooManyFrames, Corrupt | Over the pixel or frame limits, or the file is damaged. |
| 500 | Encode failed | An encoder failed. |
| 503 | Busy | All job slots are in use and the queue is full; retry later. Cache hits never wait for a slot. |

## Caching

`/img` responses are built to be cached by a CDN and by browsers:

- **`Cache-Control: public, max-age=86400`** by default (`CacheMaxAgeSeconds`). With versioned source URLs (see the design decisions), this can be a year with `immutable`.
- **`ETag`** is the first 32 hex digits of the cache key. A request with a matching `If-None-Match` gets `304 Not Modified` without rendering.
- **`Vary: Accept`** only when the format was negotiated (`fmt=auto`). A CDN should key on the Accept *class* (AVIF, WebP or other) rather than the raw header; `FINDINGS.md` step 5 shows why.
- **The cache key** is a hash of the path, the source version, the parsed options, the focal point used, the Accept class and the server's sharpening settings. Replacing a source or changing its focal point changes the key, so stale outputs are never served from the output cache.
- **Output cache:** with `CacheContainer` set, rendered outputs are stored in Blob storage under the cache key and served from there on the next request (`X-PymPix-Cache: hit`).
- **Request collapsing:** identical requests that arrive while one is rendering wait for it instead of rendering again (`shared`), unless `CollapseRequests` is off.

## Configure and run

### Configuration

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

### Local stack: Blob storage and an edge cache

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
