# The bench tool and scripts

`tools/PymPix.Bench` produced every measurement in `FINDINGS.md`. It's a console app with one mode per experiment. Each mode reads a folder of images and writes CSV files, with Markdown summaries or contact sheets for some modes. `--help` prints every option.

## Where to run it

| Where | Encoders | Metrics | Use for |
| --- | --- | --- | --- |
| Windows, `dotnet run` | Built into libvips: `vips-jpeg`, `vips-webp`, `vips-avif`, `vips-png8`, `vips-png`, `vips-webp-lossless` | SSIM | Quick checks |
| Linux container `pympix-bench` | Also `mozjpeg`, `cwebp`, `avifenc`, `pngquant+oxipng`, `oxipng`, plus jpegtran and webpmux | SSIM, DSSIM, SSIMULACRA2 | Anything you want to compare with `FINDINGS.md` |

```powershell
docker build -f Dockerfile.bench -t pympix-bench .
```

Every container example below mounts `images/` read-only at `/images` and an output folder at `/out`. Locally the same command is `dotnet run --project tools/PymPix.Bench -c Release -- <options>`, with local paths. Always use `-c Release` for timings.

## Test images

```powershell
./scripts/fetch-kodak.ps1     # the 24 Kodak photos (768x512 PNG) into images/kodak
```

`images/` is gitignored. The other sets in `FINDINGS.md` are `phone`, `graphics`, `product` and `edge`: your own files in folders of those names. `--images` takes a comma-separated list of folders where noted.

## Modes

### Fixed-quality sweep (step 1)

Encodes every image with every encoder at a range of qualities, scores each output, and reports the smallest file per score target.

```powershell
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out:/out" pympix-bench --images /images/kodak --out /out
```

Add `--width 1600` for larger photos, to measure at a realistic delivery size.

Writes:
- `results.csv`: one row per image, encoder and quality, with bytes, time and scores.
- `summary.md`: per encoder, the median bytes needed to reach each target.

Useful options:
- `--qualities 50,70,90`: which qualities to encode.
- `--encoders vips-webp,cwebp`: which encoders to run.
- `--keep-outputs`: keep every encoded file under `<out>/files`.
- `--no-ssimulacra2`: skip the slowest metric.

To rebuild the summary with other targets, without encoding again:

```powershell
dotnet run --project tools/PymPix.Bench -- --summarize bench-out/results.csv --targets 70,80,90
```

### Quality search (step 2)

For each image, encoder and target, finds the lowest quality that meets the target by bisection.

```powershell
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-search:/out" pympix-bench --images /images/kodak --out /out --search --metric dssim --targets 0.0015,0.0025,0.004
```

- Writes `search-<metric>.csv`.
- `--tolerance` and `--qrange 40-95` set how far the search goes.
- `--analyze` compares searches with each other and, with `--sweep`, with a fixed-quality sweep, and writes `search-analysis.md`:

```powershell
dotnet run --project tools/PymPix.Bench -- --analyze bench-out-search/search-dssim.csv,bench-out-search/search-ssimulacra2.csv --sweep bench-out/results.csv
```

`./scripts/run-step2.ps1` runs the full step 2 set one container at a time, so timings don't interfere.

### Intake, limits and decoding (step 3)

```powershell
# Every file through intake → decode → downscale → WebP: outcome, time and peak memory
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-intake:/out" pympix-bench --intake --images /images/edge --out /out

# Compare decode strategies on the same files
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-decode:/out" pympix-bench --decode-compare --images /images/kodak --out /out
```

- `--intake` writes `intake.csv` and `intake-summary.md`.
- `--decode-compare` writes `decode.csv` and `decode-summary.md`.
- Options: `--strategy`, `--fail-on error|truncated|warning|none`, `--max-pixels` and `--width` (default 1600).
- `--images` may be a single file. `./scripts/run-step3-memory.ps1` runs one container per file, so memory left by earlier images doesn't hide the cost of later ones.

### Process overhead and load (step 4)

```powershell
# Cost of starting external tools compared with built-in encoders and scorers
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-overhead:/out" pympix-bench --overhead --images /images/kodak --out /out

# Load test against a running API: POSTs every file to /optimize
dotnet run --project tools/PymPix.Bench -c Release -- --load http://localhost:8080 --images images/kodak --out bench-out-load `
    --requests 500 --concurrency 8 --warmup 20 --query "w=1600&fmt=webp" --label webp-1600
```

- `--overhead` writes `overhead.csv` and `overhead-summary.md`.
- `--load` appends a row to `load.csv`: latency percentiles, throughput, and the server's memory from `/stats`. `--idle 30` reads the memory again after a pause.
- `./scripts/run-step4-load.ps1` starts a fresh container (4 CPUs, 8 GB) for each experiment. `-Only <name>` runs one experiment.

### Stripping stored originals

```powershell
# Lossless JPEG stripping with jpegtran: rotate by EXIF, drop metadata, keep ICC
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-strip:/out" pympix-bench --strip --images /images/phone --out /out

# The same for WebP with webpmux
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-strip-webp:/out" pympix-bench --strip-webp --images /images/phone --out /out
```

- `--strip` writes `strip.csv` and `fallback.csv`.
- `--strip-webp` writes `strip-webp.csv` and `strip-webp-damaged.csv`.
- `--strip-source /images/kodak/kodim01.png` adds synthetic test files: JPEGs in all 8 orientations, or for WebP lossy, lossless, alpha, animated and damaged files.
- `scripts/check-orientation-chrome.ps1` and `scripts/check-webp-orientation-chrome.ps1` open those files in headless Chrome or Edge. They check how a real browser shows them.

### Smart crop

```powershell
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-crop:/out" pympix-bench --crop --images /images/kodak,/images/product --out /out
```

- Every image goes into 1:1, 16:9, 9:16 and 4:5 boxes with centre, entropy and attention crop.
- `crop.csv` holds the window positions and the cost compared with a plain fit.
- `<out>/sheets` has one contact sheet per image, to judge the crops by eye.

### Sharpening

```powershell
# Fixed quality: cost, file size and edge strength for none, light, libvips default and strong
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-sharpen:/out" pympix-bench --sharpen --images /images/kodak,/images/product --out /out

# Quality search: bytes at the same target, unsharpened, light and libvips default
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-sharpen:/out" pympix-bench --sharpen-search --images /images/kodak,/images/product --out /out
```

- `--sharpen` writes `sharpen.csv` and zoomed contact sheets in `<out>/sheets`. Each sheet holds the most detailed tile of the image, at 3×, one column per strength.
- `--sharpen-search` writes `sharpen-search.csv`.

### Palette PNG settings

```powershell
docker run --rm -e VIPS_CONCURRENCY=1 -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-png-effort:/out" pympix-bench --png-effort --images /images/kodak,/images/graphics --out /out
```

- Encodes each image as palette PNG at q80 with quantisation effort 1, 3, 5, 7 and 10 and zlib compression 6 and 9. Images wider than 600 px are also resized to 600 px.
- Writes `png-effort.csv` with the median time of 3 encodes, the bytes, and the score against the input (SSIMULACRA2, or SSIM with `--no-ssimulacra2`).
- It's the basis for the encoder's effort 7.

### Quality bar

```powershell
docker run --rm -v "${PWD}/images:/images:ro" -v "${PWD}/bench-out-quality-bar:/out" pympix-bench --quality-bar --images /images/kodak,/images/product --out /out
```

- Sends each image through the request path (gamma-space resize, light sharpening) at its own size if that's at most 1600 px wide, and at 1600, 1200 and 600 px. Sizes that would upscale or repeat are skipped.
- Encodes JPEG and WebP at q56–94 and AVIF at q36–80, in steps of 2, with the built-in libvips encoders.
- Writes `quality-bar.csv` with the bytes and the SSIMULACRA2, DSSIM and SSIM scores against the encoder's input, that is, the resized and sharpened image.
- It's the basis for the API's default qualities and the DSSIM target for quality search.

## Timing benchmarks (BenchmarkDotNet)

`tools/PymPix.Benchmarks` measures how long code paths take and how much they allocate, with BenchmarkDotNet's warm-up and statistics. `PymPix.Bench` answers "how many bytes at what quality"; this project answers "how fast is it", in a form you can compare between commits.

```powershell
dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter '*'            # everything, about 8 minutes
dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter '*Resize*'     # one class
dotnet run -c Release --project tools/PymPix.Benchmarks -- --list flat             # what's there
dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter '*' --job dry  # run each once, to check they work
```

Results go to `BenchmarkDotNet.Artifacts/results/` (Markdown, CSV and HTML; gitignored). Always use `-c Release`: BenchmarkDotNet refuses Debug builds.

| Class | Measures | Parameters |
| --- | --- | --- |
| `IntakeBenchmarks` | `FormatSniffer.Detect` and `ImageIntake.Check` (header only) | source |
| `ResizeBenchmarks` | `ImageDecoder.Decode` into a 400×400 box, unsharpened, pixels forced | source × `fit`, `fill` with centre, attention, entropy or a focal point |
| `SharpenBenchmarks` | Decode plus sharpening | source × off, light, libvips default |
| `EncodeBenchmarks` | The built-in encoders on a decoded 600×400 image in memory, at the API's default quality | `vips-jpeg`, `vips-webp`, `vips-avif`, `vips-png8`, `vips-webp-lossless` |
| `PipelineBenchmarks` | `ImagePipeline.Process` end to end, as `/optimize` runs it, without HTTP | source × `w=600`, `w=400&h=400`, `w=1200&fmt=jpeg`, an SSIM quality search |
| `RequestBenchmarks` | `ImageRequest.Parse` and the cache key hash | none |

**Sources:**
- `kodak`: `images/kodak/kodim23.png` (768×512 PNG), or the file named by `PYMPIX_BENCH_IMAGE`. Without either, a synthetic image is used, with a warning.
- `phone`: the same picture enlarged to 4032×3024 and saved as a q90 JPEG. It's generated in memory at the start of a run, so JPEG shrink-on-load is part of the measurement.

**Things to know:**
- **libvips' operation cache is switched off** (`Cache.Max = 0`) in every setup. Otherwise repeating an operation on the same input returns a cached result, and the benchmark measures a lookup.
- **`Allocated` counts managed memory only.** The pixels live in libvips' native memory, which BenchmarkDotNet doesn't see. Peak memory comes from `PymPix.Bench --intake` and the step 4 load tests instead.
- **libvips threads:** by default libvips uses one thread per core, as on a developer machine. `PYMPIX_VIPS_CONCURRENCY=1` matches the Docker image, where each request gets one thread. Expect longer single-request times and the same throughput.
- **In the Linux container:** `./scripts/run-benchmarks-linux.ps1` runs everything in the .NET SDK image (4 CPUs), once with one libvips thread and once with the default, into `bench-out-benchmarks-linux/<run>/results/`. `-Filter '*Encode*'` runs one class, and `-Runs threads-1` runs one configuration. Each full run takes about 10 minutes.
- **External tools aren't included** (mozjpeg, cwebp, avifenc, pngquant, SSIMULACRA2, DSSIM): their cost is mostly process start and file I/O, which `PymPix.Bench --overhead` measures.
- The default job (3 warm-ups, 10 iterations) gives stable medians in minutes. `--job short` or `--job medium` on the command line replaces it.

## Scripts

| Script | What |
| --- | --- |
| `fetch-kodak.ps1` | Downloads the Kodak test set into `images/kodak`. |
| `run-step2.ps1` | Step 2 search runs, one container at a time. |
| `run-step3-memory.ps1` | Step 3 peak memory, one container per image and decode strategy. |
| `run-step4-load.ps1` | Step 4 load experiments against fresh API containers. |
| `run-step5.ps1` | Step 5 cache and edge measurements against the local stack (needs a fresh stack: `docker compose -f deploy/local/docker-compose.yml down -v`, then `up -d`). |
| `run-benchmarks-linux.ps1` | The BenchmarkDotNet suite in the Linux .NET SDK image, with one libvips thread and with the default. |
| `seed-azurite.ps1` | Uploads `images/kodak`, `phone`, `graphics` and `product` to Azurite's `sources` container. `-Sets kodak` uploads only some. |
| `check-orientation-chrome.ps1` | Checks the orientation-only EXIF fallback for JPEG in headless Chrome or Edge. |
| `check-webp-orientation-chrome.ps1` | Checks whether the browser applies EXIF orientation in WebP (it doesn't). |

## Tool paths

External tools are found on `PATH`. To use another build, set `PYMPIX_TOOL_<NAME>` to its path, for example `PYMPIX_TOOL_CJPEG=/opt/mozjpeg/bin/cjpeg`. This works in the bench and the API alike. The API's `/info` lists the encoders and scorers it found.
