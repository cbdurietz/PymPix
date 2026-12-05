# Runs tools/PymPix.Benchmarks (BenchmarkDotNet) in the Linux .NET SDK image, the same OS and libvips build
# as the API image. BenchmarkDotNet compiles a project per run, so this needs the SDK image, not the API image.
# The repository is mounted read-only and copied inside the container without bin/ and obj/, so Windows build
# output never mixes with the Linux build.
#
# Two runs by default:
#   threads-1:  PYMPIX_VIPS_CONCURRENCY=1, as the API image runs (VIPS_CONCURRENCY=1): the deployed numbers
#   threads-all: libvips' default (one thread per core), comparable with a run on a developer machine
# Results: bench-out-benchmarks-linux/<run>/results/*.md (and .csv, .html)
param(
    [string[]] $Runs = @('threads-1', 'threads-all'),
    [string] $Filter = '*',
    [string] $Cpus = '4'   # like the step 4 load tests (a large Container Apps replica)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'bench-out-benchmarks-linux'
if (-not (Test-Path (Join-Path $root 'images/kodak/kodim23.png'))) { throw 'images/kodak/kodim23.png missing: run ./scripts/fetch-kodak.ps1' }

foreach ($run in $Runs) {
    $dir = Join-Path $out $run
    New-Item -ItemType Directory -Force $dir | Out-Null
    $env = if ($run -eq 'threads-1') { @('-e', 'PYMPIX_VIPS_CONCURRENCY=1') } else { @() }
    Write-Host "== $run (filter $Filter, $Cpus CPUs) =="
    # The working copy has CRLF line endings (.gitattributes); bash needs LF, so strip the CRs.
    $script = @"
set -e
mkdir -p /work && cd /src
tar --exclude='./**/bin' --exclude='./**/obj' --exclude='./images' --exclude='./bench-out*' --exclude='./BenchmarkDotNet.Artifacts' --exclude='./.git' --exclude='./.vs' -cf - . | tar -xf - -C /work
mkdir -p /work/images/kodak && cp /src/images/kodak/kodim23.png /work/images/kodak/
cd /work
dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter '$Filter' --artifacts /out
"@ -replace "`r", ''
    docker run --rm --cpus $Cpus -v "${root}:/src:ro" -v "${dir}:/out" @env mcr.microsoft.com/dotnet/sdk:10.0 bash -c $script
    if ($LASTEXITCODE -ne 0) { throw "$run failed" }
}
Get-ChildItem $out -Recurse -Filter '*-report-github.md' | Select-Object FullName
