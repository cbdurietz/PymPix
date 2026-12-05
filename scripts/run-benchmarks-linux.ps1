# Runs tools/PymPix.Benchmarks (BenchmarkDotNet) in the Linux .NET SDK image, the same OS and libvips build
# as the API image. BenchmarkDotNet compiles a project per run, so this needs the SDK image, not the API image.
# The repository is mounted read-only and copied inside the container without bin/ and obj/, so Windows build
# output never mixes with the Linux build.
#
# Two runs by default:
#   threads-1:  PYMPIX_VIPS_CONCURRENCY=1, as the API image runs (VIPS_CONCURRENCY=1): the deployed numbers
#   threads-all: libvips' default (one thread per core), comparable with a run on a developer machine
# Each run's folder is emptied first, so it only ever holds that run's results:
#   bench-out-benchmarks-linux/<run>/results/*.md (and .csv, .html)
#
# Examples:
#   ./scripts/run-benchmarks-linux.ps1
#   ./scripts/run-benchmarks-linux.ps1 -Runs threads-1 -Filter '*Encode*', '*Resize*'
param(
    [string[]] $Runs = @('threads-1', 'threads-all'),
    [string[]] $Filter = @('*'),   # BenchmarkDotNet --filter patterns; several are allowed
    [string] $Cpus = '4'           # like the step 4 load tests (a large Container Apps replica)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'bench-out-benchmarks-linux'
if (-not (Test-Path (Join-Path $root 'images/kodak/kodim23.png'))) { throw 'images/kodak/kodim23.png missing: run ./scripts/fetch-kodak.ps1' }

# Single-quoted: PowerShell substitutes nothing, so $BENCH_FILTER and the quotes are bash's alone. The patterns
# arrive in an environment variable, one per line, and become a bash array: a pattern can hold any character.
# The working copy has CRLF line endings (.gitattributes); bash needs LF, so strip the CRs.
$bashScript = @'
set -e
mkdir -p /work && cd /src
tar --exclude='./**/bin' --exclude='./**/obj' --exclude='./images' --exclude='./bench-out*' --exclude='./BenchmarkDotNet.Artifacts' --exclude='./.git' --exclude='./.vs' -cf - . | tar -xf - -C /work
mkdir -p /work/images/kodak && cp /src/images/kodak/kodim23.png /work/images/kodak/
cd /work
mapfile -t filters <<< "$BENCH_FILTER"
dotnet run -c Release --project tools/PymPix.Benchmarks -- --filter "${filters[@]}" --artifacts /out
'@ -replace "`r", ''

foreach ($run in $Runs) {
    $dir = Join-Path $out $run
    if (Test-Path $dir) { Remove-Item -Recurse -Force (Join-Path $dir '*') }
    New-Item -ItemType Directory -Force $dir | Out-Null
    $dockerEnv = @('-e', "BENCH_FILTER=$($Filter -join "`n")")
    if ($run -eq 'threads-1') { $dockerEnv += @('-e', 'PYMPIX_VIPS_CONCURRENCY=1') }
    Write-Host "== $run (filter $($Filter -join ' '), $Cpus CPUs) =="
    docker run --rm --cpus $Cpus -v "${root}:/src:ro" -v "${dir}:/out" @dockerEnv mcr.microsoft.com/dotnet/sdk:10.0 bash -c $bashScript
    if ($LASTEXITCODE -ne 0) { throw "$run failed" }
}

# Only the runs just made.
$Runs | ForEach-Object { Get-ChildItem (Join-Path $out "$_/results") -Filter '*-report-github.md' } | Select-Object FullName
