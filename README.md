# PymPix

Private pre-study of an image optimization service in C# with NetVips. Design: [Handover.md](Handover.md). Results: [FINDINGS.md](FINDINGS.md).

## Layout

| Path | What |
| --- | --- |
| `src/PymPix.Core` | Intake and limits, normalization (EXIF rotation, ICC to sRGB), resizing, encoders (built-in libvips and external tools), metrics (SSIM, DSSIM, SSIMULACRA2), quality search |
| `src/PymPix.Api` | Minimal API: `POST /optimize`, `GET /img/{path}`, `/info`, `/stats` |
| `tools/PymPix.Bench` | Benchmarks and load tests for steps 1–4 (`--help` lists the modes) |
| `tests/PymPix.Core.Tests` | xUnit v3 tests |
| `Dockerfile.bench` | Linux image with mozjpeg, cwebp, avifenc, pngquant, oxipng, ssimulacra2_rs and dssim |
| `Dockerfile.api` | The API: Ubuntu with the same tools (default), or chiseled with built-in encoders only (`--target api-chiseled`) |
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
```

## API

```powershell
docker build -f Dockerfile.api -t pympix-api .
docker run --rm -p 8080:8080 -v "${PWD}/images:/images:ro" -e PymPix__SourceDir=/images pympix-api

curl.exe -o out.webp --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=1600&fmt=webp"
curl.exe -o out.img -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim01.png?w=400"
```

Query options: `w` (max width), `fmt` (`auto`, `jpeg`, `webp`, `png`, `avif`), `q` (fixed quality), `target` and `metric` (quality search, for example `target=0.0025&metric=dssim`), `encoder` (override, for example `cwebp`). Responses carry `Server-Timing` and `X-PymPix-*` headers. Settings come from environment variables: `PymPix__MaxJobs`, `PymPix__MaxQueue`, `PymPix__EnableAvif`, `PymPix__VipsConcurrency`, `PymPix__SourceDir`.

External tools are found on PATH; `PYMPIX_TOOL_<NAME>` (for example `PYMPIX_TOOL_CJPEG`) overrides one.
