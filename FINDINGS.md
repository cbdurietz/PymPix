# Findings

Measured results from the pre-study, newest step first. Each entry states the setup, so numbers can be reproduced with `PymPix.Bench`.

## Step 1: built-in encoders on Windows (partial)

Setup: NetVips 3.2.0 with NetVips.Native 8.18.8 (libvips 8.18.8), Windows 11 x64, Kodak set (24 photos, 768×512), qualities 40–95, metric luma SSIM. External tools and SSIMULACRA2 not installed. Raw data: `bench-out-win/results.csv`.

- **All four built-in encoders work from NuGet alone on Windows:** JPEG, WebP, AVIF (AV1 encoding included) and palette PNG. No system libraries are needed.
- **File size at equal luma SSIM** (median over images):

  | Format | Encoder | Bytes @ 0.95 | vs JPEG | Bytes @ 0.97 | vs JPEG | Median encode ms |
  | --- | --- | ---: | ---: | ---: | ---: | ---: |
  | JPEG | vips-jpeg | 74,936 | 1.00 | 112,420 | 1.00 | 28 |
  | WebP | vips-webp (effort 6, sharp YUV) | 55,761 | 0.74 | 86,628 | 0.77 | 85 |
  | AVIF | vips-avif (effort 4, 4:2:0) | 47,043 | 0.63 | 68,872 | 0.61 | 116 |

- **Encode cost:** for a 0.4-megapixel image, WebP costs about 3× JPEG and AVIF about 4×. A quality search with 4–5 encodes therefore costs about 0.5 s per AVIF variant at this size.
- **JPEG tops out:** luma SSIM 0.99 is never reached even at q95 (0 of 24 images). WebP reaches it on 8 of 24.
- **Palette PNG is a poor fit for photos:** its luma SSIM barely changes with `q`. On 15 of 24 images it is already above 0.95 at q40, and it is still the largest format. Its test belongs on graphics and screenshots, which Kodak doesn't contain.

Caveats:
- Luma SSIM ignores colour. It cannot see chroma subsampling damage, so it flatters all 4:2:0 encoders. SSIMULACRA2 in the Linux run fixes this.
- Kodak holds only photos. Graphics, screenshots, transparency and EXIF cases still need to be added.
- Not yet verified: whether the Windows libvips JPEG encoder really is mozjpeg (trellis and the other options are accepted without error). The comparison against `cjpeg` in the container answers that.

Still open for step 1: the Linux container run (`Dockerfile.bench`) with mozjpeg, cwebp, avifenc, pngquant + oxipng and SSIMULACRA2, which answers the built-in versus external question.
