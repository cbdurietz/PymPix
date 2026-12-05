# Findings

Measured results from the pre-study, newest step first. Each entry states the setup, so numbers can be reproduced with `PymPix.Bench`.

## Follow-up: quality bar

**Answer:** The quality bar is SSIMULACRA2 70 ("high") on every image, and the API's default qualities now meet it.
- The lowest fixed qualities that reached 70 on every photo at every served size are JPEG q80, WebP q84 and AVIF q60.
- JPEG and AVIF already used those values. WebP rises from q80 to q84, which costs 21% more bytes. At q80, 5 of 69 cases fell below 70 (worst 67.9).
- Quality search pays for itself: at the same bar, it would save a median 19% (JPEG), 31% (WebP) and 15% (AVIF) against the fixed qualities.
- Background search should use DSSIM 0.0018, not the 0.0025 step 2 calibrated. 0.0018 never let an image below 70; at 0.0025, 16–28% fell below.

Setup:
- `PymPix.Bench --quality-bar`, the built-in libvips encoders.
- Each image went through the request path: gamma-space resize, then light sharpening.
- Sizes:
  - each image at its own size when it's at most 1600 px wide;
  - also 1600, 1200 and 600 px wide, skipping sizes that would upscale or repeat.
- Images and cases:
  - the 24 Kodak photos (own size, and 600 px for the 18 landscapes);
  - the 3 product shots (own size);
  - 8 phone photos (1600, 1200 and 600 px);
  - 69 cases per encoder in all.
- Qualities: JPEG and WebP q56–94, AVIF q36–80, in steps of 2. 4,347 encodes.
- Scored with SSIMULACRA2, DSSIM and SSIM against the encoder's input, as quality search does.
- Raw data: `bench-out-quality-bar/kodak/quality-bar.csv` and `bench-out-quality-bar/phone/quality-bar.csv`.

**Lowest quality that reaches 70, per case** (median / highest), and the worst score at the new default:

| Images | n | JPEG | WebP | AVIF | Worst at JPEG q80 / WebP q84 / AVIF q60 |
| --- | ---: | --- | --- | --- | --- |
| Kodak, own size | 24 | q74 / q78 | q76 / q84 | q58 / q60 | 72.2 / 73.9 / 70.9 |
| Kodak, 600 px | 18 | q74 / q80 | q76 / q82 | q58 / q60 | 71.2 / 74.4 / 70.7 |
| Phone, 1600 px | 8 | q68 / q74 | q78 / q82 | q52 / q56 | 74.8 / 72.7 / 72.0 |
| Phone, 1200 px | 8 | q68 / q76 | q76 / q80 | q51 / q56 | 73.3 / 74.5 / 74.2 |
| Phone, 600 px | 8 | q68 / q78 | q69 / q76 | q52 / q56 | 72.6 / 77.0 / 74.3 |
| Product shots, own size | 3 | q68 / q74 | q64 / q66 | q48 / q50 | 74.4 / 82.5 / 76.6 |

- **Kodak sets the defaults.** Its detailed, noisy scans need the highest qualities. The phone photos and product shots reach 70 several steps lower.
- **WebP at q80 missed the bar on 5 cases:** 2 Kodak at their own size, 1 at 600 px and 2 phone photos at 1600 px. The worst was 67.9. At q84, the worst is 72.7.
- **q84 against q80 costs 21% in WebP bytes.** That's the median per case; the range is 14–50%, and the total over all cases is also 21%.
- **Step 2 on the stored originals** pointed to the same values: JPEG q78, WebP q84, AVIF q60. Resizing and sharpening move JPEG by one step and leave the others alone.

**What quality search would save** at the same bar: bytes at the lowest passing quality against bytes at the fixed default, per case.

| | JPEG | WebP | AVIF |
| --- | ---: | ---: | ---: |
| Median saving | 19% | 31% | 15% |
| Mean saving | 22% | 30% | 18% |

This is the grid's best case. A bisection with tolerance 3 lands within 0–5% of it (step 2).

**Why 70 and not 80:** reaching 80 instead of 70 takes a median 66% more bytes per case for JPEG, 56% for WebP and 64% for AVIF (each case's smallest passing file at either bar).

**DSSIM target for the search.** For each case: the lowest quality whose DSSIM is at or below the target, then its SSIMULACRA2 score.

| DSSIM target | Below 70: JPEG / WebP / AVIF | Worst SSIMULACRA2 |
| --- | --- | ---: |
| 0.0015 | 0 / 0 / 0 of 69 | 73.6 |
| 0.0018 | 0 / 0 / 0 of 69 | 70.4 |
| 0.0020 | 3 / 2 / 2 of 69 | 68.2 |
| 0.0025 | 19 / 11 / 17 of 69 | 63.2 |

- Step 2 calibrated 0.0025 ≈ 70 by the median. That's right for a typical image but far too loose for a bar every image must meet.
- Step 2 also suggested 0.0020 as a margin. That still lets 3–4% through, down to 68.2.
- The smallest DSSIM of any encode scoring below 70 was 0.00182, so 0.0018 is the loosest target that held. It has no margin to spare: on new kinds of images, confirm the chosen file with SSIMULACRA2, or use 0.0015.

**Not covered:**
- **Palette PNG** stays at q80. Its quality is libimagequant's, and it serves flat graphics, where SSIMULACRA2 against a photo bar means little.
- **Graphics and screenshots** weren't in the sweep. Whether the photo defaults meet the bar on them is untested; graphics with transparency go to palette PNG anyway.

## Follow-up: palette PNG effort

**Answer:** libvips' palette PNG now uses quantisation effort 7 (libvips' default) instead of 10, its slowest.
- On every image tried, effort 7 gave the same file size (within about 1%) and the same SSIMULACRA2 score (within about 1 point) at 56–75% of the time.
- Lower efforts are a false economy: effort 1–5 gives larger files and lower scores.
- It also explains why palette PNG looked slow in the benchmarks. Quantisation time depends on the colours in the image, not its pixel count, so the earlier predictions scaled from step 1 by pixel count were wrong.

Setup:
- `PymPix.Bench --png-effort` in the bench image, Linux, one libvips thread (`VIPS_CONCURRENCY=1`), 4 CPUs.
- Images: all 24 Kodak photos at their own size and, for landscapes, resized to 600×400 as the API would. Also the 3 product shots (550×550) and the 5 graphics.
- Settings: palette PNG at q80, effort 1, 3, 5, 7 and 10, zlib compression 6 and 9. Time is the median of 3 encodes.
- Scored with SSIMULACRA2 against the encoder's input.
- Raw data: `bench-out-png-effort/png-effort.csv`.
- The Docker images were rebuilt and smoke-tested during the last few minutes of the run, so some late timings were contended. The medians and ratios below barely move without those images.

**Effort 7 against effort 10** (compression 9; ratio and difference per image, then the median; worst case in brackets):

| Images | n | Median ms, effort 10 → 7 | Time | Bytes | SSIMULACRA2 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Kodak 768×512, own size | 18 | 343 → 187 | ×0.68 | ×1.002 (×1.011) | −0.10 (−1.1) |
| Kodak resized to 600×400 | 18 | 518 → 270 | ×0.56 | ×1.004 (×1.007) | +0.01 (−1.2) |
| Kodak 512×768, own size | 6 | 211 → 157 | ×0.71 | ×1.002 (×1.004) | −0.19 (−0.5) |
| Product shots 550×550 | 3 | 236 → 133 | ×0.61 | ×1.005 (×1.006) | −0.38 (−1.3) |
| Graphics | 5 | 32 → 24 | ×0.75 | ×1.001 (×1.007) | +0.26 (−0.2) |

**Lower efforts:**
- Effort 1 and 3 produced identical files: libvips maps both to the same libimagequant speed.
- Against effort 10, effort 1 is 3–10× faster on photos, but the files are larger (about 10% on Kodak, 30% on the product shots), and Kodak scores 3–4 points lower. The worst Kodak image lost 9 points, and the worst graphic 34.
- Effort 5 is in between: about 6% larger on Kodak and 14% on graphics, with single images up to 9 points worse.
- Neither is worth it.

**Compression 6 against 9** (zlib level, at effort 7): up to 7% faster but 3–5% larger. Compression stays at 9, because the zlib step is a small part of the time.

**Why the earlier predictions were wrong:**
- At effort 10, the 600×400 resized Kodak images took *longer* than the same images at their own 768×512 (median 518 against 343 ms across the same 18 images). For kodim23 it was 701 against 517 ms.
- Resampling blends neighbouring pixels, which probably gives the quantiser more distinct colours to choose from. Either way, the time doesn't follow the pixel count.
- So the BenchmarkDotNet entry's prediction (step 1's median scaled to 600×400) was meaningless, and so was the code review's correction of it (kodim23's step 1 time scaled down).
- The benchmark's 605–700 ms was simply kodim23, resized, at effort 10.

**Graphics are where palette PNG belongs.** At effort 7:
- flat graphics take 3–24 ms (300×125, 600×443 and 605×447);
- the two more photographic ones take 217 ms (600×400) and 582 ms (1500×1000).
- On photos palette PNG scores poorly: kodim23 reaches only 66–69 at q80 and effort 7, so it's both slow and poor there. That fits step 1: palette PNG is the wrong format for photos.

**What changed:** `VipsPngPaletteEncoder` uses `effort: 7` (was 10), with `compression: 9` unchanged. The API images were rebuilt. In the API image, a 600×400 palette PNG of kodim23 now encodes in about 380 ms, against 681 ms at effort 10 in the benchmark.

**For the corporate service:**
- Use libvips' default quantisation effort (7) for palette PNG. The maximum costs up to twice the time for nothing.
- Keep palette PNG for flat graphics. On photographic content it's slow (0.2–0.6 s) and scores poorly, so the format choice should keep photos away from it, for example with a "photo or graphic" check before choosing PNG.
- Don't predict encode times by scaling with pixel count for quantised formats. Measure on representative images.

## Follow-up: BenchmarkDotNet timings

**Answer:** `tools/PymPix.Benchmarks` measures the code paths with BenchmarkDotNet (warm-up, 10 measured iterations, medians, managed allocations), so timings can be compared between commits.
- With all cores, the numbers confirm the earlier measurements: attention crop adds about 5 ms to a plain fit, entropy about 15 ms, and light sharpening 4–8 ms.
- Intake costs 0.06–0.3 ms; request parsing and the cache key take under a microsecond.
- **In the Linux container with one libvips thread, as deployed:** a typical WebP request takes 70–110 ms, about 1.4–1.5× the time with all cores.
  - A 1200 px JPEG from the 12 MP source takes 2× as long, because decode and resize dominate it, and those steps use threads.
  - AVIF is hit hardest: 430 ms instead of 124 ms for a 600×400 image, because it's the only encoder that uses libvips' threads.
  - JPEG, WebP and PNG encode in the same time either way.
- Palette PNG took 0.6–0.7 s for a 600×400 image on both Windows and Linux. That was at effort 10 and has since been halved; see "Follow-up: palette PNG effort" above.

Setup:
- First run: Windows, .NET 10, NetVips 3.2.0 (libvips 8.18.8), libvips using all 16 cores. Linux runs: see "In the Linux container" below.
- `dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter '*'`: 35 cases, about 8 minutes.
- Sources:
  - `kodak`: `images/kodak/kodim23.png`, 768×512 PNG.
  - `phone`: the same picture enlarged to 4032×3024 and saved as a q90 JPEG in memory, so JPEG shrink-on-load is measured.
- libvips' operation cache is off (`Cache.Max = 0`). With it on, repeating an operation on the same input returns the cached result, and the benchmark would measure a lookup.
- Raw output: `BenchmarkDotNet.Artifacts/results/` (not committed).

**Resize into a 400×400 box** (`ImageDecoder.Decode`, unsharpened, median ms):

| Source | fit | fill, centre | fill, focal point | fill, attention | fill, entropy |
| --- | ---: | ---: | ---: | ---: | ---: |
| Kodak PNG, 768×512 | 8.7 | 10.7 | 9.7 | 13.8 | 23.4 |
| 12 MP JPEG | 23.8 | 31.7 | 28.9 | 36.1 | 47.1 |

- A focal point crop costs about as much as `fit` (+1 to +5 ms): there's no image analysis. That was assumed in the smart crop entry but not measured until now.
- The 12 MP JPEG decodes into a 400 px box in 24 ms, only about 3× the time of a 0.4 MP PNG for 30× the pixels. That's shrink-on-load at work.

**Sharpening** (decode plus sharpen; the phone photo to 800 px, Kodak to 400 px; median ms):

| Source | off | light (m2 1) | libvips default (m2 3) |
| --- | ---: | ---: | ---: |
| Kodak | 8.7 | 12.3 | 13.5 |
| 12 MP JPEG | 31.1 | 39.6 | 39.9 |

- Light and default cost the same. The strength changes the bytes (light sharpening entry), not the time.

**Built-in encoders** (decoded 600×400 image in memory, the API's default quality, median ms):

| vips-jpeg q80 | vips-webp q80 | vips-avif q60 | vips-webp-lossless | vips-png8 q80 (effort 10, before the switch) |
| ---: | ---: | ---: | ---: | ---: |
| 13.0 | 43.3 | 85.0 | 271 | 605 |

- **Compared with step 1:** Linux, 768×512, median over q40–95. Scaled to 61% of the pixels, step 1 predicts JPEG 15 ms, WebP 59 ms and AVIF 120 ms. JPEG matches, and WebP and AVIF are faster here, which fits libvips using more than one thread.
  - **Palette PNG looked like the exception:** scaled the same way, step 1's median predicts about 144 ms, and it took 605 ms.
  - Scaling by pixel count was the mistake. Quantisation time depends on the colours in the image, not on its size; see "Follow-up: palette PNG effort" above.

**The whole pipeline** (`ImagePipeline.Process`, as `/optimize` runs it without HTTP; browser Accept, so WebP; median ms):

| Request | Kodak PNG | 12 MP JPEG |
| --- | ---: | ---: |
| `w=600` | 54 | 75 |
| `w=400&h=400` (attention crop) | 45 | 65 |
| `w=1200&fmt=jpeg` | 30 (no resize: 768 px) | 115 |
| `w=600&fmt=webp&target=0.95&metric=ssim` | 229 | 266 |

- Encoding dominates. A WebP request is about 10 ms of decode and resize plus about 40 ms of encode, so the encoder setting matters more than anything else in the request path.
- An SSIM quality search costs 3.5–4× a fixed-quality request (4–5 encodes plus scoring, while decode is paid once). Step 4 measured about 7× in throughput under load, with DSSIM, which runs as a separate process per probe. SSIM here runs in-process.

**Other:**
- `ImageIntake.Check`: 0.07 ms (PNG) and 0.32 ms (12 MP JPEG), all of it header parsing. `FormatSniffer.Detect` is too fast to measure.
- `ImageRequest.Parse`: 0.2 µs; the SHA-256 cache key: 0.7 µs.
- Managed allocations are small: 10 KB per decode, 35–250 KB per pipeline call. BenchmarkDotNet doesn't see libvips' native memory, which holds the pixels; peak memory is in step 3 and step 4.

**In the Linux container** (`scripts/run-benchmarks-linux.ps1`):
- The same benchmarks run in the .NET 10 SDK image (Ubuntu, the same NetVips.Native libvips as the API image), limited to 4 CPUs like the step 4 load tests.
- Two runs:
  - one libvips thread (`PYMPIX_VIPS_CONCURRENCY=1`, as the API image sets `VIPS_CONCURRENCY=1`);
  - libvips' default thread count. libvips counts the host's 8 cores, not the 4-CPU quota.
- About 10 minutes per run. Raw output: `bench-out-benchmarks-linux/threads-1/` and `threads-all/` (not committed). Median ms throughout.

| | Linux, 1 thread (deployed) | Linux, default threads | Windows, 16 cores |
| --- | ---: | ---: | ---: |
| **Resize, Kodak, 400×400:** fit / centre / focal / attention / entropy | 16.9 / 29.6 / 21.9 / 32.9 / 41.4 | 8.1 / 9.6 / 8.5 / 13.9 / 28.8 | 8.7 / 10.7 / 9.7 / 13.8 / 23.4 |
| **Resize, 12 MP JPEG, 400×400:** fit / centre / focal / attention / entropy | 31.9 / 44.5 / 39.1 / 49.3 / 59.9 | 21.8 / 26.5 / 25.8 / 31.2 / 46.5 | 23.8 / 31.7 / 28.9 / 36.1 / 47.1 |
| **Sharpen** off / light, Kodak to 400 px | 16.8 / 22.5 | 8.2 / 12.1 | 8.7 / 12.3 |
| **Sharpen** off / light, 12 MP JPEG to 800 px | 70.5 / 88.4 | 27.6 / 38.2 | 31.1 / 39.6 |
| **Encode** 600×400: JPEG / WebP / AVIF | 12.5 / 44.0 / 428 | 12.8 / 45.3 / 124 | 13.0 / 43.3 / 85 |
| **Encode** 600×400: lossless WebP / palette PNG (effort 10) | 324 / 681 | 337 / 702 | 271 / 605 |
| **Pipeline, Kodak:** `w=600` / `w=400&h=400` / SSIM search | 85 / 71 / 282 | 58 / 49 / 257 | 54 / 45 / 229 |
| **Pipeline, 12 MP JPEG:** `w=600` / `w=400&h=400` / `w=1200&fmt=jpeg` / SSIM search | 112 / 90 / 220 / 329 | 82 / 66 / 109 / 297 | 75 / 65 / 115 / 266 |
| **Intake:** Kodak / 12 MP JPEG | 0.058 / 0.113 | 0.062 / 0.115 | 0.067 / 0.32 |

- **Linux with default threads is about as fast as Windows with 16 cores** for resizing and whole requests: within about 12%. Some steps are slower on Linux:
  - lossless WebP and palette PNG, by 15–25%;
  - entropy crop, by 23%;
  - AVIF, by 45%: aom uses every core, and Linux had 4 CPUs against 16.
- **Only AVIF among the encoders uses libvips' threads.** JPEG, WebP, lossless WebP and palette PNG take the same time with one thread or many, because libwebp, libjpeg and libimagequant encode on one thread here. AVIF goes from 124 to 428 ms with one thread. Under `VIPS_CONCURRENCY=1`, a 600×400 AVIF costs more than 0.4 s, another reason to keep AVIF off the request path.
- **Decoding, resizing and sharpening do use threads,** so one thread roughly doubles them.
  - Crops pay most: with one thread, `fill` with a centre crop costs 12.6 ms more than `fit` on Kodak, against 1.5 ms with threads. Attention costs 16 ms more and entropy 24.5 ms more.
  - A focal point stays the cheapest fill: +5 ms.
- **Per request in the deployed setting:**
  - a WebP at 600 px takes 85 ms from the Kodak PNG and 112 ms from a 12 MP JPEG;
  - a 1200 px JPEG from a 12 MP JPEG takes 220 ms, mostly decode and resize at that size;
  - an SSIM quality search takes 280–330 ms.
- **These are single-request latencies.** Step 4 found that throughput under load doesn't change with `VIPS_CONCURRENCY=1`, because concurrent requests already fill the CPUs. One thread trades latency per request for less contention, not capacity.
- Intake on the 12 MP JPEG is 3× faster on Linux (0.11 against 0.32 ms). It's still negligible.

**For the corporate service:**
- Keep a BenchmarkDotNet project for the request path and run it before and after changes to encoders, settings or libvips versions. It catches regressions that a load test would only show as noise. Run it in the Linux image with one libvips thread for numbers that match production.
- With one thread per request, a 600 px WebP from a 12 MP JPEG takes about 0.1 s, and a 600×400 AVIF 0.4 s or more. That supports rendering AVIF in the background.
  - The 12 MP source is the Kodak image enlarged, not a real phone photo. Real photos at larger outputs take much longer: step 5 measured about 300 ms decode plus 550 ms encode for a phone photo at `w=1600`. Size capacity from those numbers, not from these.
- Palette PNG: done. Effort 7 halves the time at the same bytes and score (palette PNG effort entry). It's still 0.2–0.6 s on colourful or photographic content, but only 3–25 ms on flat graphics, the content it's meant for.

## Follow-up: demo page

**Answer:** the API now serves `/demo.html`, a page that renders one source image with each URL option side by side. Each picture shows its URL and the size, bytes, encoder, quality and render time from the response headers. Seeing the options beats reading about them: a box drawn around `fit` results, crop windows in tall and wide boxes, a focal point you click, byte bars across formats, and a 3× zoom on quality artefacts. Building it needed one change to the API: static files.

**What's built:**
- `src/PymPix.Api/wwwroot/demo.html`, served with `UseStaticFiles()`. One self-contained file, with no libraries and no build step.
- The page is on the same origin as `/img`, so it can read the `X-PymPix-*` and `Server-Timing` headers, and its relative URLs work on any port. That also sidesteps the port question below.
- Sections: width and height, `fit`, `crop` and `fp` (click the image to move the point), boxes larger than the image, `fmt`, `q`, quality search, errors, and a form to try any combination.
  - The metric and encoder lists come from `/info`. Quality search uses the best metric the server has: DSSIM in the full image, SSIM in the chiseled image and on Windows.
- Requests send a browser's image Accept header, so `fmt=auto` negotiates as a real `<img>` would.
- At most 4 requests run at once, so the page doesn't fill the job queue. `cache: no-store`, so every load renders and the times are real.
- The launch profile opens it on F5. `/demo.html?path=…` shows another image.

**Checked:**
- In headless Chrome against `dotnet run` on Windows: every section rendered, and the three error cards showed the problem JSON.
- Both rebuilt API images serve the page (200, 23 KB). In both, a focal point crop came back at the size asked for.

**What it shows** (`kodak/kodim23.png`, 768×512, Windows, built-in encoders):

| Request | Result |
| --- | --- |
| Original size / `w=600` / `w=300` | 27.2 / 20.4 / 7.9 KB WebP |
| `w=400`: AVIF / WebP / JPEG / palette PNG | 9.5 / 11.7 / 14.6 / 48.0 KB |
| `w=400&fmt=webp`, q10 / q40 / q80 / q95 | 3.3 / 6.2 / 11.7 / 28.7 KB |
| `w=400&fmt=webp`, SSIM search to 0.90 / 0.95 / 0.98 | q43 6.5 KB / q72 9.4 KB / q93 24.1 KB, 4–5 encodes |

- Times from `Server-Timing` with four requests at once on a development machine are only indicative. Most renders took 40–130 ms, a quality search about 250 ms, and the palette PNG 470 ms.
- Halving the width cuts the bytes to about 40%. From q80 to q95 the bytes more than double.
- For SSIM targets 0.90 to 0.98, the search chose q43 to q93. A narrow range of scores spans almost the whole quality scale, as step 2 found for SSIM.

**For the corporate service:**
- A page like this explains the URL contract to designers and editors faster than documentation. Keep one as an internal tool.
- Don't ship it in the production image, or put it behind a setting. It's harmless, but every page load triggers about 35 renders.
- The click-to-set focal point picker is the start of the focal point editor the design still lacks (see the smart crop entry). Saving the point to Blob metadata is the missing step.

## Follow-up: usage documentation

**Answer:** user documentation now lives in `docs/`. `docs/api.md` covers starting the API, adding images, every URL option with curl examples, how `fit`, `crop` and focal points place the window, headers, caching, errors and configuration. `docs/bench.md` covers each bench mode and script. `README.md` is an overview with a quick start. Checking every claim against the code turned up one real gap (no ingestion path) and a few small errors.

**How the docs were checked:**
- Each statement was compared with the code: option parsing, defaults, error titles, headers, the guardrail conditions, the allowed loaders.
- The examples were run against the API with `dotnet run` on Windows: sizes, content types, `Vary`, error bodies and 404s matched.
- The focal point table was checked by comparing outputs:
  - `fp=0.5,0.5` gives the same bytes as `crop=centre`.
  - `fp=0.05,0.5` and `fp=0,0.9` give the same bytes, because the window is pushed to the left edge and `y` doesn't matter when only columns are cut.
  - `fp=0.25,0.5` differs from both.
- Not run: the `mozjpeg`, `cwebp` and DSSIM examples, which need the Linux image.

**What it turned up:**
- **No ingestion path.** The "Add images" section can only say "copy the file into the folder" or "upload a blob". Nothing runs intake or strips metadata when an original is stored, although the design decides to strip on storage. The guardrail stops the API from serving such originals (any EXIF beyond orientation forces a re-encode), but the edge's outage fallback would serve them as stored. Added to the design's next steps.
- **The accepted formats are six:** JPEG, PNG, GIF, WebP, TIFF and HEIF. BMP and SVG are recognised by the sniffer but refused by the loader allow-list. The first draft of the docs had BMP wrong; the code was right.
- **Test images are only 768 px wide:** `w=800` on a Kodak image returns it at 768×512, because nothing upscales. The examples use `w=600`.
- **The `--sharpen-search` help text** still described two variants after the third was added. Fixed.
- **The port depends on how the API is started:**
  - 5080 with `dotnet run` or F5 (`launchSettings.json`);
  - 8080 in Docker (`ASPNETCORE_HTTP_PORTS` from the .NET base image);
  - 8090 and 8091 in the compose stack;
  - 5000 when the built exe or dll is run directly, because `launchSettings.json` is ignored. That also runs in Production mode with no `SourceDir`, so `/img` gives 404.

  The docs now have a table.
- **Every distinct width is a separate render and cache entry.** The docs recommend a small fixed set of `srcset` widths. The URL contract doesn't enforce one; whether the corporate service should is open.

**For the corporate service:**
- Write the user documentation while building, not after: describing "how to add an image" is what exposed the missing ingestion path.
- Keep a worked example of crop window placement in the docs. "Attention" and "entropy" mean little to users without numbers and failure cases.

## Light sharpening after downscale

**Answer:** libvips `sharpen` with its own defaults (sigma 0.5, m1 0, m2 3) gives visibly crisper texture without halos, for about 5 ms per image. Its real cost is file size: about 7–13% more bytes at the same quality setting, and **quality search doesn't win that back: at the same target, sharpened images need 9–16% more bytes**, because a sharper image takes more bytes to reproduce faithfully. Light sharpening (m2 1) costs 3–4% under search but is barely visible. Light is what's configured now (design decision), applied only after a real downscale.

Setup:
- `PymPix.Bench --sharpen` in the bench image: the same 37 images, downscaled through the request path (`fit`): all of them to 400 px wide, and the 9 large enough also to 800 px (46 cases; sizes that wouldn't shrink the image are skipped).
- Variants: none, light (sigma 0.5, m2 1), libvips default (sigma 0.5, m2 3), strong (sigma 1.0, m2 2). All with m1 0, so flat areas stay untouched.
- Measured: time of the sharpen step (median of 5), WebP and JPEG size at q80 relative to no sharpening, and mean Sobel gradient (edge strength) relative to no sharpening.
- Contact sheets: the most detailed 120 px tile of each image, zoomed 3× with nearest neighbour, in all four variants.
- Raw data: `bench-out-sharpen/sharpen.csv`, sheets in `bench-out-sharpen/sheets/`.

| Variant | Time (median, range) | WebP size | JPEG size | Edge strength |
| --- | --- | ---: | ---: | ---: |
| light | 5.0 ms (3.9–9.0) | +4.6% | +2.8% | +1.3% |
| libvips default | 5.0 ms (3.7–8.8) | +11.4% (−1 to +21%) | +7.1% | +3.7% |
| strong | 5.2 ms (3.7–9.6) | +33% (+9 to +45%) | +21% | +20% |

- By group, the default added about 13% (WebP) on Kodak, 7% on the phone photos and 12% on product shots and graphics. Phone photos shrink 5–10×, so there is less fine detail left to sharpen.
- The time doesn't depend on the strength, only on the output size.

**Judged by eye** (3× zoom on Kodak, product and graphics sheets):
- Light is hard to tell from none.
- The default visibly crisps texture (a hat's mesh, motocross helmets and lettering) and still looks natural. On text and flat graphics it adds a slight edge without visible outlines.
- Strong draws halos: light outlines around white text on dark backgrounds, a dark rim around a flat blue circle, and crunchy texture.

**How libvips sharpen behaves** (from building the tests):
- With sigma 0.5 it only acts on very fine detail. A hard edge changed by up to 28 levels and an edge blurred 0.7 px by 5, but an edge blurred 1.5 px or more was not changed at all. It restores crispness; it can't rescue a blurry image.
- m1 0 doesn't protect against strong noise: pixel-to-pixel jumps above the threshold count as edges, and noise with sigma 30 changed by up to 48 levels. After a real downscale, noise is mostly averaged away, which is one reason to sharpen only after shrinking.

**With quality search** (`PymPix.Bench --sharpen-search`, the same 46 downscales, searched without sharpening, with light and with the default; WebP and JPEG; DSSIM ≤ 0.0025 and SSIMULACRA2 ≥ 80; each search scores against its own input, as the pipeline does; raw data `bench-out-sharpen/sharpen-search.csv`):

| | WebP, DSSIM | WebP, SSIMULACRA2 | JPEG, DSSIM | JPEG, SSIMULACRA2 |
| --- | ---: | ---: | ---: | ---: |
| light: bytes vs none (median, 10th–90th percentile) | +3.9% (0–7) | +4.3% (1–8) | +4.0% (1–14) | +3.4% (1–20) |
| default: bytes vs none | +10.5% (4–17) | +8.8% (1–16) | +15.5% (2–27) | +15.1% (5–27) |
| default: quality chosen vs none (median) | same | same | +2 | +2 |

- The search doesn't choose a lower quality for the sharper image. For JPEG it chooses a higher one, so the gap grows from +7% at fixed q80 to +15%. Only 4 of 184 default-sharpened searches came out smaller than without sharpening (WebP, SSIMULACRA2).
- That's the expected direction: the metric compares each encode with its own input, and a sharpened input has more fine detail to reproduce.
- 5 searches missed the target at q95: the two graphics as JPEG at SSIMULACRA2 80, with and without sharpening, as in step 2.

**What's built:**
- `ImageDecoder.Decode` sharpens after resizing and cropping (including focal crops), but only when the image was shrunk at least 1.2× (linear). Never after an upscale or at the original size, and not when `fill` only cropped a small source. The 1.2× threshold is a guess.
- `PymPix:SharpenSigma`, `SharpenM1` and `SharpenM2` in configuration (default 0.5, 0, 1: light; first built with libvips' m2 3, switched after the search results). Sigma 0 turns it off. The settings are part of the cache key, so changing them replaces cached outputs.
- Alpha passes through untouched; only lightness is sharpened.
- Tests: `SharpeningTests` (contrast, format, alpha, off, the shrink threshold, focal crops, culture-independent cache key).

**For the corporate service:**
- Sharpen lightly after downscaling. libvips' default (m2 3) is the most you'd want and costs 9–16% in bytes. Light (m2 1, the setting chosen here) keeps the cost to 3–4% for a barely visible effect. Strong is too much.
- Count the size cost: it's larger with quality search than at a fixed quality. Sharpening is a trade of 9–16% more bytes for visibly crisper texture, not a free improvement.
- Not measured: whether flat graphics should skip sharpening altogether, and where between 1× and 1.5× shrink it starts to help.

## Smart crop, focal points, height and fit

**Answer:** height, fit and crop fit into the same single libvips `thumbnail` call, so shrink-on-load still works and smart crop runs on the already shrunk image. It's cheap: attention adds 4–12 ms per request. It is not reliable, though. Attention clearly beats a centre crop when one subject sits off-centre, but it has no idea what a face is: it chases skin tones and saturated colour, and sometimes cuts faces or drops one of two subjects. Entropy fails differently, and neither wins consistently. Focal points, now built, fixed every attention failure that was tried.

**What's built:**
- `w`, `h`, `fit` and `crop` in the API, all part of the cache key.
- `fit`: `fit` (contain), `fill` (cover plus crop), `exact` (stretch), and `auto`, meaning `fill` when both sides are given and `fit` otherwise. `fill` and `exact` need both sides; a box over 40 MP is refused.
- `crop`: `attention` (default), `entropy` or `centre`.
- Only `exact` upscales. Given a source smaller than the box, libvips' `fill` returned the whole image in the wrong shape: 400×200 for an 800×800 box. PymPix instead shrinks the box proportionally and crops, here to 200×200, so layouts get the shape they asked for.
- The box refers to the upright image (EXIF orientation applied first, except WebP).
- Tests: `ResizeTests` (Core) and `ResizeRequestTests` (API).

Setup:
- `PymPix.Bench --crop` in the bench image: 37 images (24 Kodak, 8 phone photos, 3 product shots, 2 graphics).
- Boxes 400×400, 640×360 (16:9), 270×480 (9:16) and 384×480 (4:5), each with centre, entropy and attention crop, through the request path (`ImageDecoder.Decode`). Boxes larger than the image are skipped.
- Time: median of 3, compared with `fit` into the same box.
- Window position: the crop is located in the image scaled to cover the box, by matching column or row profiles. 0.5 is centred, 0 and 1 are the edges.
- Raw data: `bench-out-crop/crop.csv`; contact sheets in `bench-out-crop/sheets/`. Each row shows a preview with the windows drawn on it (centre white, entropy blue, attention red), then the three crops.

**Cost** (median ms per request, including decode and resize):

| Images | fit | centre | attention | entropy |
| --- | ---: | ---: | ---: | ---: |
| Kodak, 768×512 | 8.4 | 10.6 | 14.8 | 30.2 |
| Product, 550×550 | 10.3 | 13.7 | 18.4 | 33.7 |
| Phone, up to 12 MP | 28.7 | 34.6 | 40.9 | 49.7 |

- Attention costs 4–12 ms over `fit`, entropy 14–23 ms. Both analyse the shrunk image, so the cost barely grows with the source size.

**Where the windows go** (136 crops per mode):
- Attention moved the window more than halfway toward an edge in 92 crops, and all the way to an edge in 64. Entropy did so in 63 and 32.
- Entropy and attention chose roughly the same window (within 10% of the slack) in only 40 of 136 crops, and very different ones (over 50% apart) in 43.

**Judged by eye** (7 Kodak, product and graphics sheets; the phone sheets weren't viewed because they're private photos):
- **Better than centre:** an off-centre single subject in a narrow crop. In the plane photo, attention and entropy keep the nose and propeller in 9:16, where centre cuts them off.
- **Attention failures:**
  - In the square crop of a portrait, it slid toward the neck and scarf and cut off the top of the hat.
  - In the 9:16 crop of a child's portrait, it chose the side with more skin and cut the face through the painted eye.
  - In the square crop of two parrots, it kept one and cut the other off, while centre and entropy kept both.
  - In a graphic, it moved away from the plate toward the handwritten note.
  - On a product shot in 9:16, it moved toward the charging case and cut the box text.
- **Entropy** kept the whole face in both portraits and the main object on the product shot and the graphic. But it disagrees with attention so often that one good set of sheets proves little, and it is the slowest mode.
- **Busy scenes** (motocross): every mode gives an acceptable crop, because there's no single subject.
- With a square source and a square box there is no slack, so all modes are identical.

**Focal points** (added after the run above):
- `fp=x,y` in the query, as fractions of the upright image. Otherwise the point stored with the source applies: Blob metadata `focalpoint`, or a `<image>.focalpoint` sidecar in the folder store. The query wins over the stored point.
- The point used is part of the cache key. Storing it as Blob metadata changes the ETag, and the sidecar's time is part of the folder store's version, so cached outputs follow an edit.
- Still one `thumbnail` call: it scales the image to cover the box, then a plain crop centred on the point, clamped to the edges. There's no image analysis, so it costs about the same as `fit` (not measured separately). Small sources keep the box's shape, as with smart crop.
- Tried on the four crops where attention failed, with points read off the contact sheets:
  - The child's 9:16 portrait keeps the whole face, including the painted eye.
  - The woman's square portrait keeps the hat and face.
  - The parrots keep both heads.
  - The product's 9:16 crop keeps the box text.
- An unreadable stored point is ignored, and the crop falls back to attention rather than failing.
- Tests: `ResizeTests` (crop around the point, clamping, orientation, small sources), `ResizeRequestTests` (parsing, cache key) and `StoredFocalPointTests` (sidecar, query override, cache key follows edits).

**For the corporate service:**
- Keep the one-call design: size, fit and crop in a single `thumbnail`, so smart crop costs only a few milliseconds.
- Don't rely on smart crop for people or editorial images. Store a focal point per source image (set by an editor, or by a face detector if one is added later), crop around it, and use attention only as a fallback when no focal point exists.
- Define what `fill` does with small sources. Keeping the box's shape without upscaling worked better for layouts than libvips' default.
- An editor interface for setting focal points is the missing piece; the storage format (Blob metadata) is ready for it.

## Follow-up: lossless metadata stripping for stored WebP originals (webpmux)

**Answer:** stripping WebP is simpler than JPEG. EXIF and XMP live in their own RIFF chunks, so removing them never touches the image data. `webpmux -strip` does it correctly on every kind of WebP tested, and so do about 40 lines of code that drop the chunks. The real issue is orientation: **Chrome ignores the EXIF orientation in WebP, while libvips applies it.** So today the same phone WebP looks rotated in PymPix's output and unrotated in the browser.

Setup:
- `PymPix.Bench --strip-webp` in the bench image (libwebp 1.3.2 tools from Ubuntu).
- Inputs:
  - The 8 phone JPEGs converted with `cwebp -q 85 -metadata all`. This copies their EXIF verbatim and doesn't rotate, as a phone or app would. 4 of them carry orientation 6 or 8. The phones wrote no ICC profile or XMP.
  - 3 real product WebPs, which carry no metadata.
  - 7 synthetic files from `kodim05`: lossy, lossless, lossy with alpha, lossless with alpha, animated lossy and lossless (3 frames), and lossy without metadata. Each with metadata carries EXIF (orientation 6), XMP and a Display P3 ICC profile.
  - Truncated and corrupted copies of two of them.
- Raw data: `bench-out-strip-webp/` (`strip-webp.csv`, `strip-webp-damaged.csv`, `orientation/`, `chrome.txt`).

**Correctness**, for both `webpmux` and the code version on all 18 files:
- EXIF and XMP are gone, and their VP8X flags are cleared.
- The ICC profile is byte-identical.
- Every other chunk is byte-identical, in order: VP8, VP8L, ALPH, ANIM and ANMF frames. Decoded pixels differ by 0 in every frame.
- `webpinfo` reports every output as valid.
- When nothing extended is left (the phone files: no ICC, no alpha, no animation), `webpmux` drops the VP8X header and writes the simple format, as RFC 9649 recommends (sections 2.5 and 2.6). The code version does the same, and the two outputs have the same size in every case.

**Cost and size:**
- `webpmux` strips one kind per run (`-strip exif`, then `-strip xmp`), so a file with both takes two process starts. That's 1.3–10 ms per run.
- The code version takes 0.1–2.3 ms, with no extra tool and no temporary files.
- Saving: only the metadata, 0.4–3% on phone files (EXIF of 0.8–22 KB including thumbnails) and under 0.6% on the synthetic files.

**Re-encoding instead** (libvips WebP, scored with SSIMULACRA2 against the decoded original): q90 is 3–26% larger than the original and scores 83–86 on phone files. q95 is 36–87% larger and scores 85.5–89. As with JPEG, re-encoding costs a generation of quality and usually bytes too.

**Orientation:**
- libvips reads the EXIF orientation from WebP, and `ImageNormalizer` autorotates. A phone WebP with orientation 6 is therefore served rotated today.
- Headless Chrome 158 draws all 8 orientations exactly as stored: pixel difference 0 against the unrotated reference, in every case. It ignores the tag.
- RFC 9649 doesn't mention orientation at all; EXIF is opaque metadata, and nothing beyond the image chunks is needed to decode.
- Stripping removes the tag, so after stripping libvips matches what browsers already showed for the original. Firefox and Safari were not tested.
- A lossless WebP could be rotated exactly by re-encoding it losslessly. A lossy one can't be rotated without a lossy re-encode, and an orientation-only EXIF block (the JPEG fallback) would be ignored by Chrome.

**Damaged files:**
- Truncated: strict intake rejects them, `webpmux` refuses them ("Failed to create mux object"), and the code version can't parse them.
- Corrupted bitstream with an intact container (64 bytes changed mid-file): **strict intake accepts it.** The VP8 decoder has no checksum, so the result is garbled pixels without an error. Both stripping methods copy the damage faithfully. That's not a stripping problem, but it means strict intake doesn't catch every damaged WebP. The same is likely true for JPEG; this was not measured.

**For the corporate service:**
- Strip WebP originals at upload by dropping the EXIF and XMP chunks. Either `webpmux` (one run per chunk kind) or a small chunk filter in code works; the code is faster and needs no tool.
- Decide whether WebP orientation counts. Two consistent options:
  - Follow the browsers: ignore EXIF orientation for WebP sources, so outputs match what users already see.
  - Follow the tag: rotate before storing, at the cost of a re-encode for lossy files.
  - Either way, autorotating WebP outputs while serving the stored WebP unrotated is the inconsistent choice.
  - **Decided: follow the browsers.** `ImageDecoder` no longer applies EXIF orientation to WebP in any decode strategy (`ImageDecoder.AppliesOrientation`, covered by `DecodeOrientationTests`); every other format still follows the tag.

## Follow-up: API configuration, line endings and image rebuild

**Answer:** standard ASP.NET Core layering covers the service's configuration with no custom code. The repository now pins line endings, and all three Docker images rebuild and pass a smoke test after the change.

**Configuration** (lowest to highest precedence: `appsettings.json`, `appsettings.Development.json`, user secrets in Development, environment variables `PymPix__*`):
- `appsettings.Development.json` is kept out of the publish output with `<Content Update="appsettings.Development.json" CopyToPublishDirectory="Never" />`. Verified: `/app` in the API image holds only `appsettings.json`, so local paths can't leak into a container even if someone sets `ASPNETCORE_ENVIRONMENT=Development` there.
- A relative `SourceDir` is resolved against the content root (the project folder under `dotnet run` and F5), not the working directory, so `../../images` works from both Visual Studio and the CLI.
- `launchSettings.json` is IDE-generated and was briefly committed by accident. It now holds one clean profile (`http://localhost:5080`, Development) and is committed deliberately; anything machine-specific belongs in user secrets.
- Pitfall: `dotnet user-secrets init` rewrites the `.csproj`, including its line endings, so text replacements prepared against the old file silently stopped matching.

**Line endings:**
- With `core.autocrlf=true` and no `.gitattributes`, files written by different tools (PowerShell, `dotnet` CLI, the editor) ended up with mixed endings, which Visual Studio flags on open. The repository content itself was all LF; only working copies were affected.
- Fix: `.gitattributes` with `* text=auto`, plus `eol=lf` for `Dockerfile*` and `deploy/**`, which are read inside Linux containers; `.editorconfig` tells editors the same. Renormalising changed no stored content.

**Docker images, rebuilt 2026-12-05:**

| Image | Size | Smoke test |
| --- | --- | --- |
| `pympix-api` (Ubuntu, CLI tools) | 695 MB | `/healthz`, `/info` (11 encoders, 3 scorers), `/img` as WebP, `POST /optimize` as JPEG, DSSIM quality search, cwebp and mozjpeg overrides: all 200 |
| `pympix-api-chiseled` (libvips only) | 216 MB | `/img` and `POST /optimize`: 200. Search and CLI encoders: 400, as expected without the tools |
| `pympix-bench` | 889 MB | Full run on one Kodak image: 75 encodes in 35 s. jpegtran present, exiftool removed |

- The API images grew by 7 MB since step 4 (688 MB and 209 MB), from the code added since then.
- An encoder override must match the negotiated format: `encoder=cwebp` without `fmt=webp` or a WebP `Accept` header returns 400 "Encoder mismatch", by design.

**For the corporate service:**
- Use the same layering, and keep the Development file out of the publish output. In production, use a managed identity so no layer holds a secret.
- Add `.gitattributes` and `.editorconfig` from the first commit, with LF forced for anything that runs in a Linux container.

## Follow-up: lossless metadata stripping for stored JPEG originals (jpegtran)

**Answer:** jpegtran does what the "strip on storage" decision needs. It rotates by the EXIF orientation and drops EXIF, XMP and IPTC while keeping the ICC profile, without decoding the image. The pixel data is provably unchanged, and files get 1–9% smaller depending on the build. Re-encoding instead costs 9–15 SSIMULACRA2 points even at q95, and the files are often larger. Two conditions apply:
- Run it only on files that passed strict intake.
- When a lossless rotation isn't possible (odd image sizes, not phone photos), keep the orientation as an EXIF tag instead; tested and correct in libvips and Chrome.

Setup:
- `PymPix.Bench --strip` in the bench image (now with mozjpeg's jpegtran and Ubuntu's libjpeg-turbo 2.1.5 jpegtran).
- Command: `jpegtran -copy icc -perfect <transform for the orientation>`, retried with `-trim` if `-perfect` fails. libjpeg-turbo gets `-optimize`; mozjpeg defaults to optimised progressive output.
- Inputs:
  - 8 phone photos, 4 of them rotated by EXIF
  - the 67 MP map
  - 98 conformance JPEGs
  - 32 synthetic JPEGs: one photo in all 8 orientations, 768×512 (block-aligned) and 765×509 (not), 4:2:0 and 4:4:4
- Raw data: `bench-out-strip/strip.csv`; orientation-only fallback in `bench-out-strip-fallback/` (`fallback.csv`, `chrome.txt`).

**Correctness:**
- **Lossless, proven:** for all 40 rotated outputs made with `-perfect`, undoing the rotation with jpegtran gives a file byte-identical to the original rewritten without markers. jpegtran rearranges the compressed blocks; it never decodes.
- **Decoded pixels** differ from libvips' own autorotate by at most 2–3 levels in 3–7% of samples. That comes from the decoder's rounding and chroma upsampling, which aren't symmetric under rotation, not from lost data. Unrotated files are identical (difference 0).
- **Metadata:** in every output EXIF, XMP, IPTC and the orientation tag were gone, and the ICC profile was byte-identical. That held for sRGB, greyscale and CMYK files, with and without a profile.
- Both jpegtran builds behave identically on correctness.

**When lossless rotation isn't possible:** JPEG stores 8×8 or 16×16 blocks. When the width or height isn't a multiple of the block size, the partial edge blocks can't be moved, and `-perfect` refuses.
- All 8 phone photos (2592×1944 to 5312×2988, including 2 that need a 270° rotation) and the map rotated perfectly.
- At 765×509, 6 of 8 orientations failed `-perfect` (all except none and transpose). `-trim` then cuts up to 13 px (4:2:0) or 5 px (4:4:4) from one or two edges. That's a content change, if a small one.
- **Better fallback, tested: keep the orientation as an EXIF tag.** jpegtran `-copy icc` without a transform strips everything, then `OrientationExif.Insert` (in `PymPix.Core/Intake`) adds a 36-byte APP1 segment: "Exif", a big-endian TIFF header and one IFD0 entry, Orientation. It goes after the JFIF segment if there is one, and refuses files that already carry EXIF. Tested on all 32 rotated files (4 phone photos, 28 synthetic, including the 12 where `-perfect` fails):
  - **What gets written:** exactly the one tag. exiftool reads only IFD0 Orientation, with the right value in 32 of 32 files. Its validator reports 0 errors and 4 warnings: the EXIF spec lists XResolution, YResolution, ResolutionUnit and YCbCrPositioning as required in IFD0. Those carry no personal data, and none of the readers tested needs them. No XMP or IPTC; ICC profile byte-identical.
  - **Pipeline:** libvips reads the orientation back in 32 of 32 files, and its autorotate gives pixels identical to rotating the original (difference 0, since nothing was transformed). libvips' `exif-*` fields show extra tags such as ExifVersion, but those are defaults its EXIF parser fills in; the stored block (`exif-data`, 32 bytes) holds only Orientation.
  - **Browser:** headless Chrome 158 draws all 32 at the rotated dimensions, pixel-identical to the libvips reference. As a control, the same files without the tag render unrotated or mirrored (mean difference 47–67 levels). Only Chromium was tested; Firefox and Safari also apply EXIF orientation by default, but that wasn't checked here.
  - **Cost:** jpegtran 3–70 ms; writing the segment takes 0.3 ms on average, with no extra tool. A first version with exiftool (`-Orientation=<n>`) worked too, but added 100 bytes (it writes the four "required" tags itself) and about 100–125 ms of Perl start-up per file.
  - **Knock-on effect in the API, fixed:** the "never larger than the original" guardrail refused originals with any EXIF, so it skipped these files. It now accepts a JPEG whose EXIF holds only Orientation (`OrientationExif.IsOrientationOnly`: one IFD0 entry, no further IFDs, either byte order; anything it can't parse counts as unsafe). The same change fixed a bug: "not resized" compared widths after autorotation, so the guardrail never fired for rotated non-square originals; it now compares pixel counts. Covered by `tests/PymPix.Api.Tests`.

**Damaged files:** jpegtran exits with code 2 when it wrote output but the decoder warned.
- **Harmless case:** 2 of my Samsung phone photos warn ("Invalid SOS parameters for sequential JPEG") and come out fine and lossless. Treating exit code 2 as failure would wrongly reject them.
- **Not harmless:** on the conformance suite, jpegtran also wrote output for 8 truncated or corrupted files, faithfully copying the damage.
- Run stripping only after strict intake (`failOn: Error`): the Samsung files pass it and the damaged ones don't. Then accept exit code 2 on files that passed.

**Size and speed** (per file, inside the container):

| | libjpeg-turbo jpegtran (`-optimize`) | mozjpeg jpegtran (default) |
| --- | --- | --- |
| Phone photo, 1.6–3.8 MB | 68–121 ms; output 1–3% smaller than input | 290–750 ms; output 6–9% smaller |
| 67 MP map, 26 MB | 0.96 s; same size | 5.0 s; 5% smaller |

- The saving is the dropped EXIF (1–22 KB with embedded thumbnails) plus Huffman optimisation. mozjpeg's extra 4–7% comes from its progressive scan search, at 4–5× the time. That's acceptable at upload time; `-fastcrush` would trade some of it back (not measured).

**Re-encoding instead** (libvips: autorotate, convert to sRGB, mozjpeg encoder; scored against the decoded original):

| | q90 | q95 |
| --- | --- | --- |
| Phone photos: size vs original | 25–45% | 45–72% |
| Phone photos: SSIMULACRA2 | 82–87 | 86–91 |
| Map: size vs original, SSIMULACRA2 | 93%, 81.7 | 114%, 85.0 |

- Phone originals are already high quality, so one re-encode costs a visible generation of quality (90 is about "visually lossless"), and every later output is made from the worse copy. On the map, q95 is even larger than the original.

**For the corporate service:**
- At upload: strict intake, then jpegtran `-copy icc -perfect` with the orientation's transform. Accept exit code 2 only for files that passed intake. If `-perfect` fails, strip without rotating and write an orientation-only EXIF block (`OrientationExif.Insert`: correct in libvips, exiftool and Chrome) rather than trimming or re-encoding.
- libjpeg-turbo's jpegtran (one apt package) is fast enough for any upload path. mozjpeg's saves 4–7% more storage at 4–5× the CPU.
- Other formats need their own lossless route. PNG can be stripped by libvips (re-encoding PNG is lossless). WebP needs `webpmux -strip`, not a libvips re-encode (tested since: see the webpmux follow-up), and HEIC has no tool chosen yet. PNG and HEIC were not tested here.

## Step 5: caching, cache keys and format negotiation (local only)

**Answer:**
- **Don't let the CDN rely on `Vary: Accept`; normalise Accept into the cache key.**
  - With a URL-only key, the edge served WebP to clients that can't show it.
  - Honouring Vary made every request a miss: 120 origin requests for 120 requests, because each client sends a different Accept string.
  - A key built from the path, the known options and an Accept class (WebP or legacy) gave correct formats with 6× fewer origin requests (20 instead of 120).
- **Two cache layers pay off.** The Blob output cache keeps edge misses from re-encoding. Request collapsing, at the edge or in the API, keeps a burst of identical cold requests to one render.
- **Front Door itself is unverified.** This step was run locally, with nginx standing in for the edge. Whether Front Door can build such a key (a rule set that rewrites Accept into the URL or a header that's part of the key) still has to be checked in Azure.

Setup:
- `deploy/local/docker-compose.yml`: Azurite (Blob: originals and output cache), the API (`pympix-api`, with the step 4 container settings), and nginx as the edge.
- nginx runs three edge variants on separate ports (`deploy/local/nginx.conf`):
  - naive: the URL is the key, and Vary is ignored
  - Vary honoured: the URL is the key, plus one variant per distinct Accept value
  - normalised: path + known options in fixed order + Accept class; Accept rewritten to a canonical value for the origin; cache lock; original from Blob on outage
- API cache key: SHA-256 of source path + source version (Blob ETag) + normalised options + Accept class (`-` when the format is explicit). It is also the Blob name in the cache container.
- Run with `scripts/seed-azurite.ps1`, then `scripts/run-step5.ps1`. Results: `bench-out-step5/results.md`. 12 Accept values modelled on common browsers and clients (illustrative, not a survey); AVIF off, as decided for v1.

**Accept handling at the edge** (10 Kodak images × 12 Accept values = 120 requests per edge; the first client per image rotates):

| Edge | Origin requests (edge misses) | API renders | WebP to a client without WebP | JPEG/PNG to a WebP client |
| --- | ---: | ---: | ---: | ---: |
| Naive (URL key, Vary ignored) | 10 | 10 | 35 | 21 |
| Vary: Accept honoured | 120 | 20 | 0 | 0 |
| Normalised key (Accept class) | 20 | 20 | 0 | 0 |

- **Naive caching is wrong, not just slow.** Whoever asks first decides what everyone gets: 35 of 120 responses were WebP sent to clients that can't decode it (old Safari, mail proxies, crawlers). Another 21 were JPEG sent to browsers that would have taken WebP.
- **Honouring Vary is correct but caches nothing.** Every distinct Accept string is a separate entry, so all 120 requests went to the origin. The Blob cache behind it kept renders at 20, because the API keys by class, but the edge was useless.
- **The normalised key gives one entry per image and class:** 20 origin requests, 0 wrong formats. With AVIF enabled there would be three classes.
- The origin must see the same canonical Accept as the edge key, or the two layers disagree. The API also does this itself: it maps Accept to a class before negotiating, so its output depends only on the class.

**Query strings** (four spellings of one request: option order swapped, `utm_source`, `fbclid`): the Vary edge missed 4 of 4, and the normalised edge missed 1 of 4. The API rendered once either way, because its key uses parsed options. Tracking parameters on image URLs are common when pages are shared, so the edge key must include only known options.

**Latency per layer** (client-side; warm = median of 5):

| Image | Render (API miss) | Blob cache hit | Edge hit |
| --- | ---: | ---: | ---: |
| Kodak, 400 px | 65 ms | 4.9 ms | 3.0 ms |
| Phone photo, 1600 px | 867 ms | 8.6 ms | 4.4 ms |

- A render of the phone photo is about 300 ms decode + 550 ms WebP encode + 10 ms upload to the cache. That's slower than in step 4 for a single request. `VIPS_CONCURRENCY=1` (one core per request; throughput under load is unchanged) slows the decode and resize. The later BenchmarkDotNet runs showed that WebP encoding takes the same time with one thread or many, so the encode time isn't caused by that setting.
- A Blob hit is about 100× cheaper than a render. Azurite is local, so real Blob Storage will add network latency, but it's still far below a render.

**16 identical requests for a cold URL at once:**

| Path | Renders | Waited for another render | Slowest response |
| --- | ---: | ---: | ---: |
| API with request collapsing | 1 | 15 | 534 ms |
| API without collapsing | 16 | 0 | 1,456 ms |
| Edge without cache lock → API with collapsing | 1 | 15 | 467 ms |
| Normalised edge with cache lock → API | 1 (1 origin request) | 0 | 559 ms |

- Without collapsing, a burst renders the same image 16 times and the slowest response is 3× slower. This happens whenever a page with a new image goes live.
- Either layer prevents it. The API's collapsing only works within one replica, so with several replicas the edge (or a shared lock) has to do it too.

**Revalidation, outage and source changes:**
- `If-None-Match` through the edge gives 304. The ETag is derived from the cache key, so it's known without rendering.
- **API stopped:** cached URLs still come from the edge, and uncached URLs get the original straight from Blob: the same bytes, with `X-Edge-Fallback: original`. This is the "serve originals on outage" decision in DESIGN.md working. Without the fallback rule, the edge returns 502.
  - **Privacy gap:** the fallback serves the original as uploaded, including EXIF (GPS) that the pipeline strips. Either strip metadata when originals are stored, or accept the leak during outages.
- **Source replaced under the same path:** the API sees the new Blob ETag, computes a new key and renders the new image at once. The edge keeps serving the old one until max-age expires (one day here). The URL contract therefore needs either versioned URLs (content hash or version in the path, then `immutable` with a long max-age) or an edge purge on every upload.

**For the corporate service:**
- Define the cache key explicitly: path + source version + known options in fixed order + Accept class. Don't rely on `Vary: Accept` at the CDN. Verify that Front Door (or the chosen CDN) can build that key before committing to Accept negotiation; otherwise put the format in the URL (`photo-800.webp`) and let the page pick it with `<picture>`.
- Keep an output cache in Blob behind the CDN, keyed by the same hash, and collapse identical misses at the edge and per replica.
- Version source URLs or purge on change. With versioned URLs, cache for a year with `immutable`.
- If originals are the outage fallback, store them without metadata.

## Step 4: minimal API in Docker

**Answer:**
- **Subprocess overhead doesn't matter.** Starting a tool costs 1–3 ms. The real cost is writing the input file (32 ms for a 1600 px PNG). Under load, cwebp through the API matches built-in libwebp on throughput.
- **The scorer itself is the cost in quality search, not the subprocess.** An in-process wrapper would save about 40 ms per DSSIM probe at 1600 px and almost nothing for SSIMULACRA2.
- **The native libraries behave well in Linux containers,** including Ubuntu chiseled. Two defaults need changing:
  - glibc's malloc holds on to freed memory, so resident memory roughly doubles.
  - libvips ignores the container's CPU limit when it picks its thread count.

Setup:
- `src/PymPix.Api` (ASP.NET Core minimal API) in `Dockerfile.api`.
- Load from the host with `PymPix.Bench --load`, using `scripts/run-step4-load.ps1`.
- Overhead measured inside the bench container with `--overhead` on the 8 phone photos.
- Each load experiment runs a fresh container limited to 4 CPUs and 8 GB.
- Request: `w=1600&fmt=webp` (q80, effort 6) over 38 mixed files (phone, Kodak, graphics, product); mean output 66 KB.
- Raw data: `bench-out-step4/`.

**The API:**
- `POST /optimize` and `GET /img/{path}`. The request path is intake → `thumbnail` with shrink-on-load → format from `Accept` → fixed quality or quality search → the guardrail.
- One concurrency limiter covers all image work (`MaxJobs` running, `MaxQueue` waiting, 503 beyond that).
- Responses carry a `Server-Timing` header.
- `/stats` reports resident memory, the managed heap and libvips' own memory counter. It's how the memory figures below were read.

**Process start and subprocess cost** (in-container medians):

| | 256 px | 800 px | 1600 px |
| --- | ---: | ---: | ---: |
| Start a tool that exits at once (true, cjpeg, cwebp, avifenc, dssim) | 0.7–2.8 ms | | |
| Write the input as PNG (compression 1) | 1.6 | 8.5 | 31.8 |
| JPEG: libvips / cjpeg | 3.9 / 6.7 | 27 / 31 | 78 / 91 |
| WebP: libvips / cwebp | 12 / 15 | 90 / 85 | 301 / 284 |
| AVIF: libvips / avifenc | 67 / 76 | 172 / 282 | 532 / 702 |
| Score one probe: luma SSIM in-process / DSSIM CLI / SSIMULACRA2 CLI | 15 / 11 / 28 | 22 / 48 / 244 | 43 / 136 / 890 |
| Part of a CLI probe that is decode + PNG write | 3.4 | 13.9 | 38.9 |

- Process start doesn't grow with the parent's memory (0.74 ms with a 1.5 GB parent), and 8 threads manage about 5,000 starts per second.
- An external encoder costs the PNG write plus decoding it again in the tool: 3–13 ms for JPEG. cwebp is as fast as libvips. avifenc's extra time is its own (step 1).
- **For an in-process scorer** (step 2's open question): at 1600 px, a DSSIM probe takes 136 ms, of which about 40 ms is PNG round-tripping. That's about 30% saved. SSIMULACRA2 spends 890 ms computing, and the 40 ms round-trip is about 5%. A native wrapper isn't worth building for speed; choosing DSSIM over SSIMULACRA2 is the 6× lever.

**Throughput against concurrency** (4 CPUs, default settings):

| Clients | Requests/s | p50 / p95 ms | Peak RSS MB |
| ---: | ---: | --- | ---: |
| 1 | 5.2 | 128 / 554 | 559 |
| 2 | 9.8 | 123 / 614 | 782 |
| 4 | 13.5 | 170 / 838 | 1,159 |
| 8 | 14.0 | 368 / 1,561 | 1,383 |
| 16 | 14.1 | 931 / 2,511 | 1,708 |

- Throughput saturates at the CPU count (4). Beyond that, extra parallel jobs only add latency and memory, so `MaxJobs` ≈ CPU count is enough and the rest should queue.
- The same work through cwebp instead of libvips gives the same throughput: 55 requests/s at 400 px and about 14 at 1600 px for both.
- The chiseled image gives the same throughput as Ubuntu (14.3 requests/s at 8 clients).

**Memory allocator** (8 clients, 1,500 requests, then 30 s idle):

| Allocator | Requests/s | Peak RSS MB | End of run | After 30 s idle | After GC + `malloc_trim` |
| --- | ---: | ---: | ---: | ---: | ---: |
| glibc default | 13.2 | 1,868 | 1,565 | 1,423 | 1,043 |
| glibc, `MALLOC_ARENA_MAX=2` | 14.3 | 924 | 787 | 674 | 121 |
| jemalloc (`LD_PRELOAD`) | 12.8 | 1,057 | 648 | 300 | 283 |

- **The memory is native, and it isn't a leak.** The managed heap stays at 25–70 MB. libvips' own counter peaks at 360–480 MB and returns to about 0 after every run. The rest is freed memory that glibc keeps in its per-thread arenas (up to 8 per core).
- With default glibc, resident memory climbs to about 1.7 GB and stays there after the load stops. `MALLOC_ARENA_MAX=2` halves the peak, costs no throughput (slightly faster), and lets `malloc_trim` give back almost everything. jemalloc returns memory by itself when idle (300 MB) but was about 10% slower here.
- For a memory-limited container, this is the difference between budgeting from the 130 MB per job of step 3 and seeing double that.

**libvips threads** (`VIPS_CONCURRENCY`; the default in a 4-CPU container is 8, because libvips counts host cores and not the cgroup quota):

| Threads per operation | 1 client: requests/s, p50 | 8 clients: requests/s, peak RSS |
| ---: | --- | --- |
| 1 | 3.7, 157 ms | 14.5, 1,016 MB |
| 4 | 5.0, 122 ms | 14.3, 1,116 MB |
| 8 (default) | 5.2, 128 ms | 14.0, 1,383 MB |

- Threads inside an operation help a single request, but under load the requests already fill the CPUs. One thread per operation gives the best throughput and 25% less memory. .NET does respect the quota (`ProcessorCount` = 4).

**Other results:**
- **Quality search on the request path:** DSSIM target 0.0025 at 4 clients gives 2.0 requests/s, p50 1.3 s and p95 6.0 s. Fixed quality gives 13.5 requests/s at 170 ms, so the search costs about 7× in throughput. That confirms step 2: search belongs in background workers.
- **Back-pressure:** with 4 jobs, a queue of 8 and 32 clients, requests beyond the queue get an immediate 503, and memory stays at 780 MB.
- **A 1 GB memory limit with 16 parallel jobs** wasn't killed. That's only because Docker Desktop allows swap: resident memory peaked just above the limit, at about 1,080 MB. It was 15% slower with a p99 of 4.3 s. With 6 jobs it ran at full speed with a p99 of 2.3 s. Container Apps has no swap, so this would be an out-of-memory kill.
- **Image size:** `dotnet publish` without `-r linux-x64` ships NetVips.Native for 8 platforms, 140 MB of dead weight. With it, the Ubuntu image with tools is 688 MB and the chiseled image 209 MB (695 MB and 216 MB at the 2026-12-05 rebuild). NetVips.Native needs only glibc, so it runs in chiseled. The external tools and scorers don't, because chiseled has no package manager.
- **Guardrail and privacy:** "return the original if it's smaller" can leak EXIF GPS data, because the original still carries the metadata the pipeline strips. The API only serves the original when it has no EXIF, XMP or IPTC (later relaxed for JPEGs whose EXIF holds only the orientation tag; see the jpegtran follow-up).

**For the corporate service:**
- Use the built-in encoders in-process. Run CLI tools where they add something (oxipng, scorers), and don't worry about the subprocess cost.
- Set `MALLOC_ARENA_MAX=2` (or use jemalloc) and `VIPS_CONCURRENCY=1` in the container, with `MaxJobs` about equal to the vCPU count. With 2 arenas, memory measured as about 120 MB of baseline plus about 100–130 MB per running job (924 MB peak with 8 jobs running). Default glibc needs about twice that.
- Limit image work with an explicit concurrency limiter and queue, and return 503 instead of letting memory decide.
- Keep quality search off the request path, and drive it with DSSIM.
- Publish with an explicit runtime identifier. A chiseled image works for an API that uses only libvips; workers that need CLI tools need a full base image.

## Step 3: edge cases, hardening and limits

**Answer:**
- An intake step that uses only the file bytes and the image header handles every one of 580 test files cleanly: valid images, 537 conformance and fuzz files, camera RAW and a 67 MP image. That's no crashes, no exceptions, no valid image rejected, and every rejection mapped to an HTTP status.
- Memory per job depends far more on the decode strategy than on input size. libvips' shrink-on-load keeps peak memory at about 100–130 MB per job even for a 67 MP JPEG.

Setup: `ImageIntake` + `LoaderPolicy` in `PymPix.Core/Intake`, bench `--intake` and `--decode-compare`, `scripts/run-step3-memory.ps1`. Output: `bench-out-step3/`. Limits used: 50 MiB, 40 MP per frame, 16,384 px per side, 300 frames, 100 MP over all frames, strict decoding (`failOn: Error`).

**Intake outcomes** (all 580 files under `images/`; identical on Windows and in the Linux container):

| Folder | Files | Accepted and processed | Rejected at intake (header only) | Failed during decode (strict) |
| --- | ---: | ---: | --- | ---: |
| kodak, phone, graphics, product | 38 | 38 | – | 0 |
| raw (2 NEF, 2 CR2) | 4 | 0 | 4 camera RAW | 0 |
| large (67 MP map) | 1 | 0 | 1 too many pixels | 0 |
| conformance/png | 254 | 84 | 66 corrupt header, 2 unknown format | 102 |
| conformance/jpg | 98 | 20 | 26 corrupt, 28 unknown format, 4 too many pixels (incl. a 1.35-gigapixel bomb) | 20 |
| conformance/tif | 165 | 40 | 56 corrupt, 4 unknown, 4 too many pixels, 3 too many frames | 58 |
| conformance/gif | 20 | 14 | 3 corrupt, 2 unknown, 1 too many frames (518 frames) | 0 |

- **The loader allow-list works.** NetVips.Native ships SVG (librsvg), UltraHDR, CSV, matrix and vips-native loaders beyond the six image formats we accept. `Operation.Block("VipsForeignLoad", true)` plus unblocking JPEG, PNG, GIF, WebP, TIFF and HEIF closes them off; a test confirms that SVG can't be loaded even directly. **For the corporate service:** block untrusted loaders explicitly; don't rely on format sniffing alone.
- **Camera RAW detection needs care.** The first rule ("camera maker + SubIFDs") flagged 2 legitimate TIFFs: one from a Canon 20D via Photoshop and one from a Motorola phone. The precise signals are: Canon's CR2 marker, DNGVersion, CFA/LinearRaw sensor data in IFD0, or an IFD0 marked as a reduced-size image together with SubIFDs (NEF/ARW). Now 4 of 4 RAW files are caught and 0 of 165 conformance TIFFs are flagged falsely.
- **Format sniffing plus a loader check:** the loader libvips picks must match the format the bytes declare.
- **Header-only limits stop decompression bombs before any pixels are decoded,** including the 1.35-gigapixel JPEG and the 518-frame GIF.

**Strictness** (decided: strict). On the conformance suite: strict accepts 158 files, `Truncated` 216 and lenient (`None`) 271. Of the 87 PNGs that come with expected output, meaning a decoder should handle them, strict decodes 80, `Truncated` 81 and lenient 82; 5 fail even in lenient mode (libpng limitations). Lenient mode also lets 55 deliberately corrupted PNGs through as partial or garbled images.

**Memory and time per decode strategy.** Each image × strategy runs in its own process, measured as peak resident memory above the level after warm-up. The pipeline is intake → decode → downscale to 1600 px wide → WebP q75 (effort 6), so the WebP encode of the output is included and sets a floor of about 95–110 MB.

| Input | Full: ms / peak MB | ThumbnailLinear: ms / peak MB | Thumbnail (shrink-on-load): ms / peak MB |
| --- | --- | --- | --- |
| Phone, 15.9 MP, landscape (2 photos) | 354–378 / 329–333 | 457–466 / 205 | 310–338 / 113–123 |
| Phone, 9.1 MP, landscape (2) | 346–388 / 235–261 | 423–470 / 157–177 | 330–364 / 95–106 |
| Phone, 5.0–8.9 MP, rotated portrait (4) | 450–554 / 93–112 | 512–674 / 115–147 | 467–540 / 102–114 |
| Map, 67.3 MP JPEG | 962 / 333 | 1,349 / 535 | 882 / 129 |
| PNG graphics, 0.04–1.5 MP | 8–295 / 1–39 | 10–285 / 1–48 | 10–300 / 1–49 |

- **Shrink-on-load keeps memory nearly flat:** 95–130 MB for every JPEG photo up to 67 MP, mostly the output encode. Without it, peak memory reaches 235–333 MB on 9–16 MP landscape photos and 333–535 MB on the 67 MP map. The rotated portrait photos stay low with every strategy. Rotation is therefore not the driver; the difference likely comes from linear-light float buffering at larger shrink factors (landscape 3.3×, portrait 1.9×), but that's not confirmed. PNG gains nothing, because PNG has no reduced-size decoding.
- **Linear light costs time and memory:** ThumbnailLinear is the slowest (about 1.2–1.4× Full) and peaks highest on the map.
- **Linear light isn't simply better.** On the map, gamma-space shrink-on-load keeps thin dark lines, text and the red roads legible, while linear light washes them out and lightens the image (mean 161 against 167). Measured against each other, the two differ hugely on the map (SSIMULACRA2 23.9) and little on photos (87–95). Linear light is physically correct for averaging light in photos; gamma space preserves line weight in line art and text.
- **Measuring method matters:** within one process, memory kept from earlier images hid most of the cost of later ones (the same photo showed 79 MB in one run and 228 MB in another). Peak-memory figures need one process per image.

**For the corporate service (Q17 and App Service sizing):**
- With shrink-on-load, plan about 130 MB per concurrent job plus runtime overhead; a 40 MP limit is then cheap.
- Without it, peak memory doesn't scale cleanly with megapixels: 21–29 MB per MP on the 9–16 MP landscape photos, but 5–8 MB per MP on the 67 MP map, with absolute peaks of 235–535 MB. Plan about 0.5–1 GB per concurrent job, and confirm it with a load test.
- Cap concurrency per instance from that figure, not from CPU count.

## Step 2: quality search and metric comparison

**Answer:**
- Searching each image for the smallest file that meets a target score saves 7–29% over the lowest fixed quality setting that meets the target on every image.
- Bisection needs 4–5 encodes and lands within 0–5% of the best possible file.
- Luma SSIM is a poor quality bar. DSSIM (multi-scale, in a Lab-like colour space) is a good, cheaper stand-in for SSIMULACRA2.

Setup: `scripts/run-step2.ps1` in the bench image. Built-in encoders vips-jpeg, vips-webp (effort 6) and vips-avif (effort 4). Bisection over q 40–95, tolerance 3. Kodak (24 photos, 0.4 MP) and phone (8 photos downscaled to 1600 px; see the note on portrait images under step 1). Fixed-quality comparison against a sweep of every 2nd quality value. Raw data and full tables: `bench-out-step2/<set>/search-analysis.md`.

**Search versus one fixed quality** (SSIMULACRA2 targets 60 / 70 / 80; saving = 1 − search total / fixed total):

| Set | Encoder | Saving vs fixed meeting every image | Saving vs fixed meeting 90% | Search vs best possible |
| --- | --- | --- | --- | --- |
| Kodak | AVIF | 11% / 9% / 13% | 11% / 9% / 5% | 1.000–1.008 |
| Kodak | JPEG | 16% / 11% / 10% | 9% / 5% / 10% | 1.003–1.010 |
| Kodak | WebP | 21% / 29% / 20% | 17% / 15% / 8% | 1.003–1.018 |
| Phone | AVIF | 7% / 16% / 21% | same (no image missed) | 1.004–1.030 |
| Phone | JPEG | 10% / 12% / 21% | same | 1.005–1.016 |
| Phone | WebP | 16% / 14% / 15% | same | 0.987–1.054 |

- **The right quality varies a lot between images.** For SSIMULACRA2 70 on Kodak, the chosen JPEG quality ranged from q65 to q79 and WebP from q60 to q84. A fixed setting has to be set for the hardest image, so it wastes bytes on all the others. That's where the saving comes from.
- **A 90% fixed setting saves less but misses the target on 1–2 of the 24 images.** The search guarantees every image.
- **Bisection is near-optimal:** files are within 0–5% of the smallest passing file in the dense sweep, mostly under 2%. Values below 1.00 occur because the search can land on odd qualities that the sweep skipped. Tolerance 3 is a good default.

**Choosing the format per image:** on photos AVIF won every image (32 of 32) under every metric and target. That's 17–20% smaller than WebP on Kodak and 25–35% on the phone set, and 21–41% smaller than JPEG. For photos, "always AVIF, then fall back for clients that can't take it" is enough. Choosing the format per image pays off for graphics (step 1), not for photos.

**Metric comparison.** Files chosen by one metric, scored with SSIMULACRA2. A fair metric gives every format the same SSIMULACRA2 score at the same target.

| Driving metric and target | Kodak median SSIMULACRA2: JPEG / WebP / AVIF | Kodak worst image | Phone median: JPEG / WebP / AVIF | Phone worst image |
| --- | --- | ---: | --- | ---: |
| Luma SSIM 0.95 | 80.2 / 75.0 / 75.2 | 67.6 | 72.6 / 70.7 / 72.5 | 61.9 |
| Luma SSIM 0.97 | 86.0 / 83.1 / 82.0 | 79.5 | 84.3 / 83.1 / 82.2 | 78.0 |
| DSSIM 0.0045 (≈ SSIMULACRA2 60) | 62.4 / 62.4 / 62.5 | 57.1 | 59.2 / 59.9 / 63.7 | 55.5 |
| DSSIM 0.0025 (≈ 70) | 71.8 / 72.7 / 72.6 | 68.2 | 70.2 / 70.6 / 71.8 | 63.8 |
| DSSIM 0.0011 (≈ 80) | 80.9 / 82.2 / 81.0 | 79.2 | 80.7 / 82.6 / 80.8 | 78.6 |
| SSIMULACRA2 70 (reference) | 70.8 / 71.1 / 70.9 | 70.0 | 70.7 / 70.5 / 71.0 | 70.0 |

- **Luma SSIM favours WebP and AVIF over JPEG.** At equal SSIM, JPEG files score about 5 SSIMULACRA2 points higher on Kodak, so an SSIM bar lets WebP and AVIF through at lower real quality. One SSIM threshold also maps to a wide quality range: at 0.95, images land anywhere from 62 to 80+. On top of that, SSIM 0.99 is unreachable for JPEG and WebP even at q95.
- **DSSIM is close to format-neutral.** At each target, JPEG, WebP and AVIF land within about 1.5 points of each other on Kodak, and within about 4.5 points on the phone set at the lowest target. Its worst image lands 1–6 points below the SSIMULACRA2 equivalent, so it gives a looser guarantee than driving the search by SSIMULACRA2 itself.
- **Calibration found** (photos): DSSIM 0.0045 ≈ SSIMULACRA2 60, 0.0025 ≈ 70, 0.0011 ≈ 80.
- **For the corporate quality bar (Q5):** use DSSIM, not plain or luma SSIM. If a guarantee per image matters, add a margin, for example DSSIM 0.0020 for a "70" bar, or confirm the final file with SSIMULACRA2.

**Cost.** Scoring, not encoding, dominates the search, because each probe runs an external scorer.

| Set | Driving metric | Median search time per image and encoder |
| --- | --- | --- |
| Kodak (0.4 MP) | SSIM (in-process) | JPEG 0.23–0.32 s, WebP 0.5–0.8 s, AVIF 0.9–1.3 s |
| Kodak | DSSIM (CLI) | JPEG 0.25–0.31 s, WebP 0.58–0.73 s, AVIF 0.86–1.18 s |
| Kodak | SSIMULACRA2 (CLI) | JPEG 1.3 s, WebP 1.4–1.6 s, AVIF 1.6–2.0 s |
| Phone (1.9 MP) | DSSIM (CLI) | JPEG 0.8–1.0 s, WebP 1.6–2.0 s, AVIF 1.9–2.9 s |
| Phone | SSIMULACRA2 (CLI) | JPEG 4.7–5.0 s, WebP 5.1–6.4 s, AVIF 5.6–7.3 s |

- With SSIMULACRA2, scoring takes about 1 s of every 1.3 s search for JPEG on Kodak. DSSIM cuts the search time to about a quarter for JPEG and about half for AVIF, where encoding itself is the larger share.
- A search over all three formats for one 1.9 MP image takes about 5 s with DSSIM and about 17 s with SSIMULACRA2, so it belongs in background work (the queue design), not on the request path.
- Step 4 should measure an in-process scorer. ssimulacra2 and dssim are both Rust libraries that a small native wrapper could call without subprocesses.

## Step 1 (continued): phone photos, graphics and recompressed product images

Same setup as below. Raw data: `bench-out-phone/`, `bench-out-graphics/`, `bench-out-product/`. The graphics and product sets are only 3 images each, so read them as examples, not statistics.

**Phone photos** (8 of your own, 5–16 MP, 4 rotated by EXIF, downscaled to 1600 px):

Note, found in step 3: `ResizeToWidth` fitted images into a 1600×1600 box, so the 4 portrait photos came out 1600 px *tall* (about 900×1600, 1.4 MP), not 1600 px wide. Comparisons stay valid, because every encoder got the same reference. Absolute sizes and times for the phone set are somewhat lower than for 1600 px wide images. The bug is fixed.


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