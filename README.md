# PymPix

A private pre-study of an image optimisation service in C# with NetVips (libvips). It does the following:
- resizes and crops images on request (with smart crop or focal points);
- picks WebP, JPEG or PNG (and AVIF, if enabled) from the browser's Accept header;
- encodes at a fixed quality, or searches for the smallest file that meets a quality score;
- never serves a result larger than the original.

| Document | What's in it |
| --- | --- |
| [docs/api.md](docs/api.md) | **How to use the API:** starting it, URL options with examples, focal points, headers, caching, errors, configuration, the local stack |
| [docs/bench.md](docs/bench.md) | The benchmark tool and scripts that produced the measurements |
| [DESIGN.md](DESIGN.md) | The service design and the decisions behind it |
| [FINDINGS.md](FINDINGS.md) | What was measured, and the results |

## Quick start

You need Docker. To build and run from source as well, you need the .NET 10 SDK.

```powershell
./scripts/fetch-kodak.ps1                     # 24 free test photos into images/kodak
docker build -f Dockerfile.api -t pympix-api .
docker run --rm -p 8080:8080 -v "${PWD}/images:/images:ro" -e PymPix__SourceDir=/images pympix-api
```

Then, in another terminal:

```powershell
# 600 px wide, in the best format the client accepts
curl.exe -o out.webp -H "Accept: image/avif,image/webp,*/*" "http://localhost:8080/img/kodak/kodim01.png?w=600"

# A 400x400 square crop centred near a focal point
curl.exe -o square.webp -H "Accept: image/webp" "http://localhost:8080/img/kodak/kodim23.png?w=400&h=400&fp=0.5,0.4"

# Optimise a file of your own
curl.exe -o out.jpg --data-binary "@photo.jpg" "http://localhost:8080/optimize?w=1600&fmt=jpeg"
```

You can also open http://localhost:8080/img/kodak/kodim01.png?w=600 in a browser. To see what every option does, open **http://localhost:8080/demo.html**: one image rendered with each option side by side, with sizes and bytes, a clickable focal point and a form to try your own. See [docs/api.md](docs/api.md) for every option.

Without Docker: `dotnet run --project src/PymPix.Api` (or F5 in Visual Studio) serves `images/` on http://localhost:5080, with libvips' built-in encoders only. In the curl examples, replace 8080 with 5080. Running the built exe directly gives port 5000 instead; see [Which port?](docs/api.md#start-it) for all the ways to start it.

## Layout

| Path | What |
| --- | --- |
| `src/PymPix.Core` | Intake and limits, normalisation (EXIF rotation, ICC to sRGB), resize and crop, sharpening, encoders (built into libvips, and external tools), metrics (SSIM, DSSIM, SSIMULACRA2), quality search |
| `src/PymPix.Api` | ASP.NET Core minimal API: `GET /img/{path}`, `POST /optimize`, `/healthz`, `/info`, `/stats`, and the demo page `/demo.html` (`wwwroot/`) |
| `tools/PymPix.Bench` | Benchmarks and load tests ([docs/bench.md](docs/bench.md)) |
| `tools/PymPix.Benchmarks` | BenchmarkDotNet timings of intake, resize and crop, sharpening, encoders and the whole pipeline ([docs/bench.md](docs/bench.md#timing-benchmarks-benchmarkdotnet)) |
| `tests/` | xUnit v3 tests for the core and the API |
| `Dockerfile.api` | The API: Ubuntu with all external tools (default), or chiseled with libvips only (`--target api-chiseled`) |
| `Dockerfile.bench` | The bench, with every encoder, metric and stripping tool |
| `deploy/local/` | Local stack: Azurite, the API and nginx edges standing in for a CDN |
| `scripts/` | Test images, one script per measured step, browser checks |

## Development

```powershell
dotnet build PymPix.slnx
dotnet test --solution PymPix.slnx
```

- `.gitattributes` stores LF in the repository and gives Windows working copies CRLF.
- `Dockerfile*` and `deploy/**` are always LF, because they run in Linux containers. `.editorconfig` tells editors the same.
- Create new files in the editor, or with `[IO.File]::WriteAllText` and explicit line endings. Avoid PowerShell here-strings, which mix them.
