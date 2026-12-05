# PymPix

Private pre-study of an image optimization service in C# with NetVips. Design and decisions: [DESIGN.md](DESIGN.md). Results: [FINDINGS.md](FINDINGS.md).

## Layout

| Path | What |
| --- | --- |
| `src/PymPix.Core` | Intake and limits, normalization (EXIF rotation, ICC to sRGB), resizing, encoders (built-in libvips and external tools), metrics (SSIM, DSSIM, SSIMULACRA2), quality search |
| `src/PymPix.Api` | Minimal API: `POST /optimize`, `GET /img/{path}`, `/info`, `/stats` |
| `tools/PymPix.Bench` | Benchmarks and load tests for steps 1–4 and the jpegtran follow-up (`--help` lists the modes) |
| `tests/PymPix.Core.Tests` | xUnit v3 tests for the processing core |
| `tests/PymPix.Api.Tests` | xUnit v3 tests for the API's "never larger than the original" guardrail |
| `Dockerfile.bench` | Linux image with mozjpeg, cwebp, avifenc, pngquant, oxipng, ssimulacra2_rs, dssim and two jpegtran builds (mozjpeg and libjpeg-turbo) |
| `Dockerfile.api` | The API: Ubuntu with the same tools and libjpeg-turbo's jpegtran (default), or chiseled with built-in encoders only (`--target api-chiseled`) |
| `deploy/local/` | Step 5 stack: Azurite, the API and an nginx edge standing in for Front Door |
| `scripts/` | One script per measured step |

## Run

```powershell
./scripts/fetch-kodak.ps1                       # 24 test photos into images/kodak
dotnet test --solution PymPix.slnx

# Windows: built-in encoders only, scored with SSIM
dotnet run --project tools/PymPix.Bench -c Release -- --images images/kodak --out bench-out-win

# Linux container: all encoders, scored with SSIMULACRA2 and SSIM
docker build -f Dockerfile.bench -t pympix-bench .
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-linux:/out" pympix-bench --images /images/kodak --out /out

# Rebuild a summary with other targets, without rerunning
dotnet run --project tools/PymPix.Bench -- --summarize bench-out-linux/results.csv --targets 70,80,90

# Smart crop: centre, entropy and attention in four box shapes; contact sheets in bench-out-crop/sheets
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-crop:/out" pympix-bench --crop --images /images/kodak,/images/product --out /out

# Sharpening after downscale: none, light, libvips default, strong; zoomed contact sheets in bench-out-sharpen/sheets
# (--sharpen-search instead: quality search with and without sharpening, bytes at the same target)
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-sharpen:/out" pympix-bench --sharpen --images /images/kodak,/images/product --out /out

# Lossless JPEG stripping with jpegtran (follow-up); --strip-source adds synthetic files in all 8 orientations
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-strip:/out" pympix-bench --strip --images /images/phone --out /out
```

## API

```powershell
docker build -f Dockerfile.api -t pympix-api .                                        # 695 MB, all tools
docker build -f Dockerfile.api --target api-chiseled -t pympix-api-chiseled .         # 216 MB, libvips only
docker run --rm -p 8080:8080 -v "${PWD}/images:/images:ro" -e PymPix__SourceDir=/images pympix-api

curl.exe -o out.webp --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=1600&fmt=webp"
curl.exe -o out.img -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim01.png?w=400"
```

Without Docker: `dotnet run --project src/PymPix.Api` (or F5) starts on http://localhost:5080 in Development, serving `images/` at `/img/...`.

**Configuration**, lowest to highest precedence:

| Source | Holds | Committed |
| --- | --- | --- |
| `appsettings.json` | Defaults for every environment; no paths, no secrets | Yes |
| `appsettings.Development.json` | Local settings: `SourceDir` (relative to the project folder), verbose logging. Not published, so never in the container | Yes |
| User secrets (Development only) | Real credentials, for example a storage connection string: `dotnet user-secrets set "PymPix:BlobConnectionString" "<value>" --project src/PymPix.Api` | No (stored in your user profile) |
| Environment variables | Container and CI settings: `PymPix__MaxJobs`, `PymPix__SourceDir` and so on | No |

Azurite's development connection string is public, so it isn't a secret; production should use a managed identity rather than a connection string.

Query options: `w` and `h` (box; either may be omitted), `fit` (`auto`, `fit`/`contain`, `fill`/`cover`, `exact`; `auto` = `fill` with both sides, else `fit`), `crop` (for `fill`: `attention`, `entropy`, `centre`), `fp` (focal point `x,y` as fractions of the upright image; overrides `crop` and any stored focal point), `fmt` (`auto`, `jpeg`, `webp`, `png`, `avif`), `q` (fixed quality), `target` and `metric` (quality search, for example `target=0.0025&metric=dssim`), `encoder` (override, for example `cwebp`; it must write the negotiated format, so pair it with `fmt=webp` or a WebP `Accept` header, or get 400 "Encoder mismatch"). Responses carry `Server-Timing` and `X-PymPix-*` headers. Settings, in any layer above: `SourceDir`, `MaxJobs`, `MaxQueue`, `EnableAvif`, `VipsConcurrency`, `VipsCacheMax`, `BlobConnectionString`, `SourceContainer`, `CacheContainer`, `CacheMaxAgeSeconds`, `CollapseRequests`, `SharpenSigma`, `SharpenM1`, `SharpenM2` (light sharpening after a downscale; `SharpenSigma=0` turns it off) (see `src/PymPix.Api/ApiOptions.cs`).

### Local stack with Blob cache and edge (step 5)

```powershell
docker compose -f deploy/local/docker-compose.yml up -d
./scripts/seed-azurite.ps1        # test images into Azurite's "sources" container
./scripts/run-step5.ps1           # needs a fresh stack: docker compose ... down -v first
```

API on 8090 (8091 without request collapsing); edges on 8081 (URL key), 8082 (Vary honoured) and 8083 (normalised key with outage fallback). `/img` responses carry `X-PymPix-Cache` (hit, miss, shared) and the edge adds `X-Edge-Cache`.

A focal point can also be stored with the source: Blob metadata `focalpoint` = `0.3,0.4`, or a sidecar file `photo.jpg.focalpoint` holding `0.3,0.4` next to the image in `SourceDir`. Either changes the source version, so cached outputs are replaced.

External tools are found on PATH; `PYMPIX_TOOL_<NAME>` (for example `PYMPIX_TOOL_CJPEG`) overrides one.

## Line endings

`.gitattributes` stores LF in the repository and gives Windows working copies CRLF; `Dockerfile*` and `deploy/**` are always LF because they run in Linux containers. `.editorconfig` tells editors the same. Write new files through the editor or `[IO.File]::WriteAllText` with explicit endings rather than PowerShell here-strings, which mix them.
