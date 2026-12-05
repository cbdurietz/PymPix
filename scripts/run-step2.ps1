# Step 2 benchmark runs, one at a time so timings are not disturbed by each other.
# Requires the pympix-bench image (see Dockerfile.bench). Output: bench-out-step2/<set>/
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$images = Join-Path $root 'images'
$out = Join-Path $root 'bench-out-step2'

# Every 2nd quality from 40 to 94, plus 95: dense enough for a fair fixed-quality comparison.
$dense = ((40..94 | Where-Object { $_ % 2 -eq 0 }) + 95) -join ','

$sets = @(
    @{ Name = 'kodak'; Args = @() },
    @{ Name = 'phone'; Args = @('--width', '1600') }
)

function Invoke-Bench([string]$set, [string[]]$benchArgs) {
    $dir = Join-Path $out $set
    New-Item -ItemType Directory -Force $dir | Out-Null
    $log = Join-Path $dir ("{0}.log" -f ($benchArgs -join '_' -replace '[^\w-]', ''))
    docker run --rm -v "${images}:/images:ro" -v "${dir}:/out" pympix-bench --images "/images/$set" --out /out @benchArgs *> $log
    "{0:HH:mm} {1} {2}: exit {3}" -f (Get-Date), $set, ($benchArgs -join ' '), $LASTEXITCODE
}

foreach ($s in $sets) {
    Invoke-Bench $s.Name (@('--search', '--metric', 'ssimulacra2') + $s.Args)
    Invoke-Bench $s.Name (@('--search', '--metric', 'ssim') + $s.Args)
}

foreach ($s in $sets) {
    Invoke-Bench $s.Name (@('--encoders', 'vips-jpeg,vips-webp,vips-avif', '--qualities', $dense) + $s.Args)
}
