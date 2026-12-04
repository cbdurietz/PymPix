# PymPix

Private pre-study of an image optimization service in C# with NetVips. Design: [Handover.md](Handover.md). Results: [FINDINGS.md](FINDINGS.md).

## Layout

| Path | What |
| --- | --- |
| `src/PymPix.Core` | Normalization (EXIF rotation, ICC to sRGB), resizing, encoders (built-in libvips and external tools), metrics (SSIM, SSIMULACRA2) |
| `tools/PymPix.Bench` | Benchmark: every image × encoder × quality, writes `results.csv` and `summary.md` |
| `tests/PymPix.Core.Tests` | xUnit v3 tests |
| `Dockerfile.bench` | Linux image with mozjpeg, cwebp, avifenc, pngquant, oxipng and ssimulacra2_rs |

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

External tools are found on PATH; `PYMPIX_TOOL_<NAME>` (for example `PYMPIX_TOOL_CJPEG`) overrides one.
