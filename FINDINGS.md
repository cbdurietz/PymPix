# Findings

Measured results from the pre-study, newest step first. Each entry states the setup, so numbers can be reproduced with `PymPix.Bench`.

## Step 1: built-in versus external encoders

**Answer: the built-in libvips encoders match or beat the external tools for JPEG, WebP and AVIF. Only palette PNG favours pngquant + oxipng.** For the corporate service, this suggests JPEG, WebP and AVIF need no subprocesses at all. Whether pngquant + oxipng earns its place has to be tested on graphics, which this image set lacks.

Setup: `Dockerfile.bench` (Ubuntu, .NET 10), NetVips 3.2.0 with NetVips.Native 8.18.8 (libvips 8.18.8), mozjpeg 4.1.5 `cjpeg`, Ubuntu's `cwebp` and `avifenc`, `pngquant`, `oxipng` and `ssimulacra2_rs` from cargo. Kodak set (24 photos, 768×512), qualities 40–95. Raw data: `bench-out-linux/results.csv`.

**File size at equal SSIMULACRA2 score** (median over images; ratio = median per-image size versus the external tool, below 1.00 = built-in is smaller):

| Format | Built-in | External tool | Ratio @ 60 | Ratio @ 70 | Ratio @ 80 | Encode ms, built-in / external |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| JPEG | vips-jpeg | mozjpeg `cjpeg` | 1.00 | 1.00 | 0.95 | 25 / 32 |
| WebP | vips-webp | `cwebp` | 1.00 | 1.00 | 1.00 | 97 / 90 |
| AVIF | vips-avif | `avifenc` | 0.89 | 0.91 | 0.94 | 196 / 464 |
| PNG (palette) | vips-png8 | pngquant + oxipng | 1.16 | 1.08 | 1.10 | 236 / 293 |

- **WebP:** `cwebp` and libvips produce byte-identical files. They use the same libwebp with the same settings (method 6, sharp YUV).
- **JPEG:** NetVips.Native's JPEG encoder is mozjpeg. Both give the same scores and sizes up to about q70. At score 80, libvips is 5% smaller. That gap isn't explained yet; a subsampling or quant-table default is a likely cause.
- **AVIF:** libvips is 6–11% smaller and 2.4× faster than Ubuntu's `avifenc` at nominally matching settings (aom speed 5, 4:2:0). Not explained yet. The two bundle different libaom and libavif versions and may use different tuning defaults. Worth a closer look before trusting `avifenc` as a reference.
- **PNG:** pngquant + oxipng gives 8–16% smaller files, but few photos land inside the sweep (n = 5 to 20). Palette PNG is the wrong format for photos anyway.

**The quality metric changes the conclusions.** This bears on the corporate quality bar (SSIM/DSSIM).

| Format, best encoder | vs JPEG at equal luma SSIM 0.95 / 0.97 (Windows run) | vs JPEG at equal SSIMULACRA2 60 / 70 / 80 |
| --- | ---: | ---: |
| WebP | 0.74 / 0.77 | 0.97 / 1.00 / 0.98 |
| AVIF | 0.63 / 0.61 | 0.79 / 0.80 / 0.81 |

The ratios in this table are medians of file size, not per-image medians.

- Luma SSIM credits WebP with 25% savings over mozjpeg that SSIMULACRA2 doesn't see. Luma SSIM is blind to colour, so it can't see the colour damage that WebP's 4:2:0 encoding causes. Measured with SSIMULACRA2, WebP is on par with mozjpeg on these photos.
- AVIF's advantage holds under both metrics but shrinks: about 20% smaller than JPEG with SSIMULACRA2, against 37–39% with luma SSIM.
- Takeaway for the corporate service: a luma-only SSIM quality bar would over-reward 4:2:0 formats. Use a metric that sees colour (SSIMULACRA2, or DSSIM in Lab), and compare SSIM and DSSIM against SSIMULACRA2 in step 2 before settling the bar.

**Encode cost** (container, 768×512): JPEG about 25 ms, WebP about 95 ms (effort 6), AVIF about 200 ms (effort 4). A quality search with 4–5 encodes costs about 1 s per AVIF variant at this size, so AVIF belongs off the request path.

Earlier Windows-only run (built-in encoders, luma SSIM, `bench-out-win/`): all four built-in encoders also work from NuGet alone on Windows, AVIF encoding included.

Caveats:
- Kodak holds only photos. Graphics, screenshots, transparency and EXIF cases still need to be added; palette PNG and lossless WebP can only be judged on those.
- Container timings run on Docker Desktop's VM and are for comparison only.

Still open for step 1: run the comparison on graphics and screenshots, which decides whether pngquant + oxipng is needed.
