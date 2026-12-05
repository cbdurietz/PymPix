# Image Optimization Service — Design

Dec 4, 2026 · @CB Du Rietz

## Purpose and scope

PymPix is a self-hosted image service on Azure, written in C# with NetVips, that serves resized, cropped and compressed images to our website. It takes a source image (usually JPEG or PNG) plus options, and returns the smallest file that still looks right, in the best format the visitor's browser accepts.

**This is a private pre-study.** The goal is to learn the internals (encoders, quality search, perceptual metrics, edge cases, hardening) before building a separate corporate image-compression service. The value is in measurements and written findings that carry over, so experiments and benchmarks come before production polish. Findings go in `FINDINGS.md`.

In scope: resize and crop, format conversion (AVIF, WebP, JPEG, PNG), per-image quality selection, metadata stripping, caching and CDN delivery. Out of scope for now: image editing, watermarking and video.

## The hard problems

The hardest part is choosing encoder quality per image. A fixed setting such as "q80" is wasteful on flat graphics and causes banding on photos with smooth gradients. Encoding to a target perceptual score is what gets small files without visible loss.

| Problem | What goes wrong if ignored | Approach |
| --- | --- | --- |
| Per-image quality | Files too large, or visible artifacts | Binary-search the quality setting against a SSIMULACRA2 score threshold |
| Color management | Washed-out or oversaturated colors (Display P3, Adobe RGB sources) | Convert to sRGB using the embedded ICC profile, then strip it |
| EXIF orientation | Phone photos appear sideways; crop coordinates are off | Auto-rotate before any resize or crop, then strip metadata. Except WebP, where browsers ignore the tag (see Decisions) |
| Resampling | Soft, muddy or darkened detail; memory spikes on large inputs | Downscale with libvips `thumbnail` (shrink-on-load, Lanczos) in gamma space, add light sharpening |
| Chroma subsampling | Smeared red edges and colored text in lossy WebP | Use sharp YUV, or lossless mode for graphics |
| Untrusted input | Decompression bombs, decoder exploits, memory spikes | Cap file size and pixel count before decoding; run in containers |

## Processing pipeline

Every request runs the same six steps, in this order:

1. **Intake and limits.** Read the original from the source store by path, or from the request body (`POST /optimize`), plus options (size, crop mode, format, lossy or lossless). Reject inputs over the file-size cap and canvases over the pixel cap before decoding. Originals get into the source store outside the request path; the sketch has no ingestion step yet (see Next steps).
2. **Normalize.** Apply EXIF rotation (not for WebP sources; see Decisions), convert to sRGB from the embedded ICC profile, and strip metadata.
3. **Resize and crop.** Support these strategies: exact, fit (contain), fill (cover plus crop) and auto. Crop around the image's focal point when one is set; otherwise use libvips' attention-based smart crop instead of center crop (see Decisions). Downscale with `thumbnail` in gamma space so JPEGs shrink while decoding (see Decisions), then sharpen lightly.
4. **Encode.** libwebp with sharp YUV for WebP, mozjpeg for JPEG, libavif for AVIF, pngquant then oxipng for PNG, gifsicle for GIF.
5. **Quality search.** Binary-search quality across roughly q40–90 in 4–5 encodes. Score each result against the resized source with SSIMULACRA2 and keep the smallest file above the threshold.
6. **Guardrails and caching.** If the output is larger than the input, return the original. Store the result under a hash of input bytes plus options.

The quality search multiplies encode cost by about 4–5, so it belongs off the request path for batch work.

## Stack decision

We stay in C#, using NetVips (`NetVips` plus `NetVips.Native` from NuGet). The heavy work runs inside native libraries (libvips, libwebp, mozjpeg), so the host language barely affects throughput. NetVips gives us orientation, ICC conversion, smart crop and all major encoders behind one API.

| Option | Verdict | Reason |
| --- | --- | --- |
| C# + NetVips | Chosen | Team's language; near-native speed via libvips |
| Rust | Possible later, for parts | Memory-safe decoders, in-process quality loop, single binary; more assembly work |
| Go + libvips | Not needed | Proven (imgproxy), but no gain over NetVips for us |
| Node + sharp | Not needed | Fastest to prototype, but outside our stack |
| ImageSharp | Avoid | Pure managed and slower; Six Labors split license needs a paid license for larger commercial users |
| System.Drawing | Avoid | Not supported on Linux |

Helper binaries without .NET equivalents (ssimulacra2, oxipng, pngquant) ship in the container and run as subprocesses. If profiling shows subprocess overhead matters, a small Rust library exposing `encode_with_target_quality()` can be called via P/Invoke.

## Azure architecture

The service runs as a Linux container on Azure Container Apps, behind Azure Front Door, with Blob Storage as both source store and cache.

&#91;embedded content: Azure architecture · 6 components\]

Only cache misses reach the image API; slow work such as AVIF variants goes through a queue to separately scaled workers.

- **Hosting:** Container Apps scales to zero and autoscales on HTTP load or queue length (KEDA). AKS works if we already run a cluster; Azure Functions is fussier with native dependencies and cold starts.
- **Cache key:** A hash of input bytes plus options, which doubles as the Blob path for outputs.
- **Sizing:** Give containers generous memory relative to CPU and cap input pixel count. One huge image is a likelier failure than CPU saturation. Limit concurrent jobs per container by memory (see Decisions for the per-job figures).

## Output format policy

When no format is requested, the service picks one from the browser's `Accept` header: AVIF first, then WebP, then JPEG (or PNG for images with transparency). An explicit format parameter always wins.

AVIF comes first once background generation exists; until then WebP comes first (`EnableAvif` off, see Decisions).

- **Caching:** The same URL returns different bytes per browser. Normalize the negotiated format into the cache key (for example `photo-800.avif`) rather than relying on `Vary: Accept`, and test how Front Door handles it. Step 5 confirmed this locally: a URL-only key served WebP to clients without WebP support, and honouring Vary turned every request into a miss. Whether Front Door can key on an Accept class is still unverified.
- **AVIF cost:** AVIF encodes much slower than WebP. Generate AVIF variants in the background and serve WebP until they are ready.
- **Off-site images:** Social previews (`og:image`) and email images stay JPEG or PNG, because some crawlers and mail clients handle WebP and AVIF poorly. Templates set this explicitly.
- **Downloads:** Consider serving the original format on download links.

## Local development setup

Everything runs on one machine with Docker; only storage needs an Azure emulator.

| Component | Purpose | Notes |
| --- | --- | --- |
| .NET 10 SDK | ASP.NET Core minimal API | Current LTS |
| NetVips + NetVips.Native | Image processing | Bundles prebuilt libvips for Windows, macOS, Linux |
| Docker Desktop or Podman | Run the service as in production | The default Ubuntu-based .NET 10 image works; so does chiseled, for libvips only (no CLI tools) |
| ssimulacra2 | Perceptual scoring | `cargo install ssimulacra2_rs`, or build from libjxl tools |
| oxipng, pngquant | PNG optimization | Release binaries, Homebrew/apt, or `cargo install oxipng` |
| Azurite | Blob and Queue storage emulator | Runs in Docker; standard Azure SDK clients |
| Azure Service Bus emulator | Queue emulator | Only if we choose Service Bus over Storage Queues |
| Azure Storage Explorer | Browse emulated storage | Optional |
| docker-compose | Wire API, Azurite and queue emulator together | Mimics the Container Apps setup |

**Docker images.** `Dockerfile.api` builds `pympix-api` (Ubuntu, all CLI tools, 696 MB) and, with `--target api-chiseled`, `pympix-api-chiseled` (libvips only, 216 MB). `Dockerfile.bench` builds `pympix-bench` (889 MB). All three were last rebuilt and smoke-tested on 2026-12-05, after the demo page was added; both API images serve it.

**Running it.** `README.md` has a quick start; `docs/api.md` covers starting the API (Docker, chiseled or `dotnet run`), adding images, every option, configuration and the local Azurite and edge stack. The port depends on how the API is started (5080 with `dotnet run`, 8080 in Docker); `docs/api.md` has the table. `/demo.html` (`src/PymPix.Api/wwwroot`, served by the API with static files) renders one image with each URL option side by side, and lets you set a focal point by clicking. It's a pre-study tool: the corporate service should keep it out of the production image or behind a setting. Its focal point picker is a starting point for the focal point editor (see the `fill` crop decision).

**Measuring.** Two tools, described in `docs/bench.md`:
- `tools/PymPix.Bench` measures output quality: bytes at a quality score, quality search, intake limits, memory, load and stripping.
- `tools/PymPix.Benchmarks` (BenchmarkDotNet) measures how long the request path takes: intake, resize and crop, sharpening, the built-in encoders and the whole pipeline. Use it to compare timings before and after a change.

Results are in `FINDINGS.md`, from Windows and from the Linux container (`scripts/run-benchmarks-linux.ps1`):
- Encoding dominates request time.
- With one libvips thread, as deployed, a WebP render takes 70–110 ms. A 600×400 AVIF takes about 0.4 s, because AVIF is the only encoder that uses libvips' threads.
- Palette PNG now uses quantisation effort 7 instead of 10, which halves its time at the same size and score (see Decisions). It still takes 0.2–0.6 s on photographic content, against 3–25 ms on flat graphics, so keep photos away from it.

**Configuration and repository conventions.** See Decisions for service configuration and line endings. `launchSettings.json` holds only the local launch profile; machine-specific settings go in user secrets or environment variables.

**Test image set.** This matters more than the tooling. Include:

- phone photos with EXIF rotation
- Display P3 and Adobe RGB images
- a CMYK JPEG
- PNGs with transparency
- an animated GIF
- flat graphics and screenshots
- one very large image, to test the pixel cap
- a few corrupt files

As a baseline, run the same set through plain `cwebp`, `mozjpeg` and `avifenc` at fixed quality settings. PymPix should produce smaller files at the same SSIMULACRA2 score. Compare file sizes and scores to tune the quality threshold.

## Next steps

The steps are ordered by what carries over to the corporate service. Each step ends with an entry in `FINDINGS.md`.

1. **Processing core and benchmark tool.** A .NET library plus a console tool, no API yet. It runs the test set through NetVips and the external tools and records file size, encode time and quality scores against the fixed-quality baseline.
   - Question to answer: are NetVips' built-in encoders (mozjpeg, libwebp) good enough, or are the external tools needed?
2. **Quality search.** Binary search against SSIMULACRA2 versus fixed quality: file size, encodes per image, time.
   - Question to answer: score with SSIMULACRA2 and SSIM/DSSIM side by side. Do they agree on which file is good enough?
3. **Edge cases.** EXIF rotation, Display P3, Adobe RGB and CMYK sources, transparency, animated GIF, decompression bombs, corrupt files, rejecting camera RAW. Test material: `images/conformance` (decoder suite), `images/raw`, `images/large` (67 MP).
   - Question to answer: what are realistic size, pixel and memory limits? Measure peak memory per encode here.
4. **Thin minimal API in Docker.** Subprocess overhead of the external tools and how the native libraries behave in a Linux container.
5. **Azure, Front Door and caching** (optional). Least transferable part; covers the URL contract, format negotiation and cache keys.

- [x] Step 1: processing core, benchmark tool, test set and baseline (results in `FINDINGS.md`)
- [x] Step 2: quality search and metric comparison (results in `FINDINGS.md`)
- [x] Step 3: edge cases and limits (results in `FINDINGS.md`)
- [x] Step 4: minimal API in Docker (results in `FINDINGS.md`)
- [x] Step 5 (optional), local only: cache keys, Blob output cache, format negotiation and outage fallback behind an nginx stand-in for Front Door (results in `FINDINGS.md`). Not done: verifying Front Door itself in Azure
- [ ] Ingestion path, not built. In the sketch, originals reach the source store by plain copy or Blob upload, so nothing runs intake on them or strips their metadata when they're stored. "Strip on storage" (Decisions) is tested in the bench but not wired in. The corporate service needs an upload endpoint, or a Blob-triggered job, that does the following: runs strict intake, strips metadata losslessly (jpegtran, WebP chunk filter), stores the original under a versioned name, and accepts a focal point. Writing `docs/api.md` made the gap visible: its "Add images" section can only say "copy the file in".

**URL and options contract.** PymPix has its own URL-based contract, suited to a CDN-cached image server, for example `/img/{path}?w=800&h=600&fit=cover&fmt=auto`. The sketch implements `w`, `h`, `fit`, `crop`, `fmt` (`auto`, `jpeg`, `webp`, `png`, `avif`), `q`, `target`, `metric` and `encoder`. `fit` is `fit` (contain), `fill` (cover plus crop), `exact` (stretch) or `auto`, which means `fill` when both `w` and `h` are given and `fit` otherwise; `fill` and `exact` need both. `crop` (for `fill`) is `attention` (default), `entropy` or `centre`; a focal point overrides it: `fp=x,y` in the query, else the one stored with the source (Blob metadata `focalpoint`, or a `<image>.focalpoint` sidecar file in the folder store), both as fractions of the upright image. Only `exact` upscales; `fill` on a source smaller than the box keeps the box's shape at the largest size the source allows. All of it is one libvips `thumbnail` call, so smart crop runs on the shrunk image. After a downscale of at least 1.2×, the image is sharpened lightly (libvips `sharpen`, settings in Decisions). Smart crop, focal point and sharpening results are in `FINDINGS.md`. Its cache key is a hash of path, source version (Blob ETag), the parsed options including the focal point used, the Accept class and the sharpening settings, and it doubles as the Blob name in the output cache. Source URLs are versioned (see Decisions). The user-facing reference, with examples and a description of each `fit` and `crop` mode, is `docs/api.md`; the bench tool is described in `docs/bench.md`.

## Decisions

| Question | Decision | Reason |
| --- | --- | --- |
| Storage Queues or Service Bus for batch jobs? | Azure Storage Queues | Cheaper, emulated by Azurite, KEDA scales workers on queue length; Service Bus adds nothing at this scale |
| AVIF in the first version? | No. Ship WebP and JPEG first; add AVIF once background generation exists | AVIF encoding is slow and needs the background path |
| Animated GIF and WebP at launch? | Pass through, optimized with gifsicle and the WebP tools; no resizing in v1 | Keeps v1 small while still handling these files |
| Camera RAW (NEF, CR2, etc.)? | Not supported: detect and reject with an explicit "unsupported format" error | libvips has no RAW decoder, but its TIFF loader silently accepts TIFF-based RAW and returns an embedded thumbnail or preview (a NEF came back as 160×120). Proper RAW needs LibRaw and subjective colour rendering; it's an editing format, not a web format |
| Decoder strictness for damaged files? | Strict: libvips `failOn: Error`; any decoder error rejects the upload with a "corrupt" error | On the 537-file conformance suite, strict loses 2 of 87 PNGs that should decode, while lenient (`None`) lets 55 deliberately corrupted PNGs through as partial or garbled images. A clear error beats a grey half-image |
| Resize in linear light or gamma space? | Gamma space with shrink-on-load (libvips `thumbnail`) as the only mode | Peak memory stayed at 95–130 MB for every JPEG up to 67 MP, against 235–535 MB for the linear-light methods, and it was the fastest. On photos the results look the same; on line art and small text, linear light washes out thin dark lines while gamma space keeps them legible |
| Input limits per job | 50 MiB file, 40 MP per frame, 16,384 px per side, 300 frames, 100 MP across all frames; reject before decoding | Checked from the header only. With shrink-on-load, budget about 130 MB per job; inputs that can't shrink while decoding need more, so plan up to about 0.5–1 GB per job, cap concurrent jobs by memory, and confirm with a load test |
| Container runtime settings | `MALLOC_ARENA_MAX=2`, `VIPS_CONCURRENCY=1`, image jobs at once ≈ vCPU count with a queue and 503 beyond it; set in `Dockerfile.api` | Under load, default glibc kept about 1.7 GB of freed native memory; two arenas halved the peak (924 MB) at the same throughput and let memory return to about 120 MB. jemalloc released memory by itself but was about 10% slower and needs an extra package. libvips counts host cores, not the container's CPU quota; one thread per operation gave the same throughput with 25% less memory. Throughput saturates at the vCPU count |
| Owner and fallback if the service is down | Owned by CB Du Rietz; on outage, serve the original from Blob | Visitors always get an image |
| Changed source images | Versioned URLs: a content hash or version in the source path (for example `/img/products/ab12cd/shoe.jpg`), never replaced in place; responses `Cache-Control: public, max-age=31536000, immutable` | In step 5 a source replaced under the same path stayed stale at the edge until max-age expired, while the API already served the new one. Versioning avoids purge calls and lets every cache layer keep outputs for a year; old versions can be cleaned up by age |
| Metadata in stored originals | Strip on storage: originals are auto-rotated (except WebP; see the WebP orientation row) and saved without EXIF, XMP and IPTC (ICC profile kept) when uploaded. WebP: drop the EXIF and XMP chunks, which leaves the image data byte-identical | The outage fallback and the "never larger than the original" guardrail both serve the stored original as is. Stored with metadata, they would leak GPS location and camera details that the pipeline otherwise strips. libvips can only strip by re-encoding, which cost 9–15 SSIMULACRA2 points on phone photos even at q95. JPEGs therefore go through jpegtran (`-copy icc -perfect -optimize` plus the orientation's transform) after strict intake: verified lossless, metadata gone, ICC kept. When `-perfect` fails (sizes not a multiple of the JPEG block), strip without rotating and write an EXIF block holding only the orientation (`OrientationExif.Insert` in PymPix.Core: 36 bytes, no extra tool, verified correct in libvips, exiftool and Chrome) instead of trimming or re-encoding. The guardrail accepts a JPEG original whose only metadata is such an orientation block; any other EXIF, XMP or IPTC forces a re-encode |
| Which jpegtran? | libjpeg-turbo's (Ubuntu package `libjpeg-turbo-progs`), not mozjpeg's | Same lossless result. libjpeg-turbo took 68–121 ms per phone photo and 1 s for a 67 MP map, against 290–750 ms and 5 s for mozjpeg. mozjpeg's progressive scan search saves 4–7% more bytes, which matters little for originals that are stored once and read only on a cache miss or outage. One apt package, nothing to build. New outputs are still encoded with mozjpeg, which is built into libvips |
| Service configuration | Layered ASP.NET Core configuration, lowest to highest precedence: `appsettings.json` (defaults, no paths or secrets), `appsettings.Development.json` (local paths and logging; not published, so never in the container), user secrets in Development, then environment variables (`PymPix__*`) | Each layer has one job: committed defaults, committed local convenience, uncommitted credentials, and deployment settings. Production should use a managed identity instead of a storage connection string, so it holds no secrets at all |
| Line endings | `.gitattributes` with `* text=auto`: the repository stores LF, Windows working copies get CRLF; `Dockerfile*` and `deploy/**` are always LF. `.editorconfig` tells editors the same | Files written by different tools had mixed endings, which Visual Studio flagged. Files read inside Linux containers must stay LF whatever the machine's `core.autocrlf` says |
| EXIF orientation in WebP sources | Ignore it, as browsers do: WebP is decoded and stored as its pixels are stored, never rotated by the tag (`ImageDecoder.AppliesOrientation`). Stripping drops the tag with the rest of the EXIF | Headless Chrome 158 drew all 8 orientations exactly as stored, and RFC 9649 doesn't define orientation. libvips did apply it, so PymPix served phone WebPs rotated while the browser showed the same original upright. Following the tag instead would need a lossy re-encode to rotate stored lossy WebPs, and an orientation-only EXIF block wouldn't help because Chrome ignores it. Firefox and Safari not yet checked |
| What a `fill` crop keeps | A focal point per source image, set by an editor and stored with the source (Blob metadata `focalpoint` = `x,y`, fractions of the upright image); `fp=x,y` in the URL overrides it. Without one, libvips attention crop | Attention is cheap (4–12 ms) but chases skin tones and saturated colour: it cut a child's face in half, dropped one of two parrots and slid away from a product's box text. Focal points fixed all four of those cases. Storing the point as Blob metadata changes the ETag, so cached outputs follow an edit without purging |
| How much to sharpen after a downscale | Light: libvips `sharpen` with sigma 0.5, m1 0, m2 1, only when the image was shrunk at least 1.2×; `PymPix:SharpenSigma`/`SharpenM1`/`SharpenM2` in configuration, sigma 0 turns it off. The settings are part of the cache key | Chosen for bandwidth. Among none, light, libvips' default (m2 3) and strong (sigma 1, m2 2), the default looked best without halos, but it cost 9–16% more bytes at the same quality-search target (7–13% at fixed quality); light costs 3–4% under search for a barely visible effect, and strong draws halos. Each costs about 5 ms per image. Switch to m2 3 if crispness turns out to matter more than bandwidth. The 1.2× threshold is a guess |
| Quality bar | SSIMULACRA2 70 ("high") on every image. Fixed defaults on the request path: JPEG q80, WebP q84, AVIF q60 (palette PNG q80, outside the bar). Background quality search targets DSSIM 0.0018, or SSIMULACRA2 70 directly | The lowest fixed qualities that reached 70 on every photo at every served size, after resize and sharpening (69 cases per format, Kodak, phone and product photos). WebP needed q84, not q80: 5 cases scored below 70 at q80, which costs 21% more bytes. Search at the same bar would save 15–31% (median) and absorbs that cost once background generation exists. DSSIM 0.0018 never let a photo below 70; step 2's 0.0025 let 16–28% through, down to 63. 70 rather than 80 because 80 needs 56–66% more bytes per image (median, same sweep) for a difference few visitors see at normal viewing size; revisit for galleries or zoomable product images |
| Palette PNG encoder settings | libvips `pngsave` with `palette`: quantisation `effort: 7` (libvips' default), `compression: 9`, q80 by default | Effort 10, libvips' maximum, used before, gave the same bytes (within about 1%) and SSIMULACRA2 score (within about 1 point) as 7, at up to twice the time, on 24 Kodak photos, product shots and graphics. Efforts 1–5 are faster but give larger files and lower scores (single images up to 9 points worse, a graphic 34). Compression 6 instead of 9 saves at most 7% of the time for 3–5% more bytes. Quantisation time depends on the image's colours, not its size: 3–25 ms for flat graphics, 0.2–0.6 s for photographic content |
