# Findings

Measured results from the pre-study, newest step first. Each entry states the setup, so numbers can be reproduced with `PymPix.Bench`.

## Step 1 (continued): phone photos, graphics and recompressed product images

Same setup as below. Raw data: `bench-out-phone/`, `bench-out-graphics/`, `bench-out-product/`. The graphics and product sets are only 3 images each, so read them as examples, not statistics.

**Phone photos** (8 of your own, 5–16 MP, 4 rotated by EXIF, downscaled to 1600 px wide = about 1.9 MP):

| | Ratio @ SSIMULACRA2 70 | Ratio @ 80 |
| --- | ---: | ---: |
| WebP vs JPEG | 0.80 | 0.91 |
| AVIF vs JPEG | 0.51 | 0.64 |

- WebP and AVIF gain much more here than on Kodak, where WebP was level with JPEG and AVIF about 20% smaller. A likely reason: phone photos are noise-reduced and get smoother when downscaled, while the Kodak scans are grainy. **The best format depends on the content.** That favours trying candidates per image over one fixed format and quality.
- Built-in versus external tools: same picture as on Kodak.
- Encode time at about 1.9 MP: JPEG about 70 ms, WebP about 275 ms, AVIF about 500 ms. A 4–5-step AVIF quality search is about 2–2.5 s per image.

**Graphics** (your 3 PNGs): smallest file reaching SSIMULACRA2 80, per image.

| Image | JPEG (best) | WebP lossy | AVIF (best) | Palette PNG (best) | Lossless WebP | oxipng | Lossless PNG (libvips) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Flat illustration, 605×447 | 25,152 | 10,908 | **7,368** | 12,387 | 17,172 | 24,455 | 36,890 |
| Flat graphic, 300×125 | 4,114 | 2,076 | 1,422 | **1,107** | 1,624 | 2,025 | 4,009 |
| Photographic content, 1500×1000 | 219,603 | 194,704 | **167,548** | never reaches 80 | 924,626 | 1,277,624 | 1,373,940 |

All sizes are in bytes.

- **JPEG is the wrong format for flat graphics:** 2–4× larger than the best option.
- **Small flat graphics favour palette PNG,** and there pngquant beats libvips' quantizer (1,107 against 1,300 bytes). On the 605×447 illustration it's the other way round (13,310 against 12,387). That's no clear winner, so pngquant isn't clearly needed.
- **Lossless WebP is the best lossless option:** 20–30% smaller than oxipng and 33–59% smaller than libvips' lossless PNG, and fast (about 20 ms against about 220 ms for oxipng). On flat graphics it comes within 1.5–2.3× of the best lossy file while staying exact. On photographic content it's 5× larger, so not worth it there.
- **If the output must be lossless PNG, oxipng earns its place:** 7–50% smaller than libvips' PNG, mainly because it reduces to a palette when an image has 256 colours or fewer.
- **Format choice must depend on content,** a "photo or graphic" decision. Palette PNG can't reach score 80 on the photographic PNG at all, while it wins on the small flat graphic.

**Recompressed product images** (3 product photos, already lossy WebP, 550×550):
- Built-in versus external: unchanged pattern.
- WebP looks about 35% smaller than JPEG. That's mostly an artefact: re-encoding a WebP source as WebP reproduces its existing artefacts cheaply. Scores measure closeness to an already degraded source, so recompressed uploads need their own quality threshold, or a rule never to increase the size (the "return the original if larger" guardrail).

**Updated answer for step 1:**
- JPEG, WebP and AVIF need no external tools.
- pngquant shows no clear advantage over libvips' quantizer.
- oxipng is worth having only if lossless PNG output is required. Lossless WebP beats it wherever WebP is accepted.

## Step 1: built-in versus external encoders (Kodak)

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

Graphics, phone photos and product images: see the section above.
