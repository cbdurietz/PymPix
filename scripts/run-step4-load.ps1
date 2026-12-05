# Step 4: load tests against the API container. Each experiment starts a fresh container
# limited to 4 CPUs and 8 GB (a large Container Apps replica) and drives it from the host
# with PymPix.Bench --load. Results: bench-out-step4/load/load.csv plus memory over time.
#
# The FINDINGS figures were measured before Dockerfile.api set MALLOC_ARENA_MAX=2 and
# VIPS_CONCURRENCY=1 (commit 0f187fd). Images built now run every experiment with those
# settings unless an experiment overrides them.
param([string[]] $Only)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$out = Join-Path $root 'bench-out-step4/load'
New-Item -ItemType Directory -Force $out | Out-Null
$images = @('phone', 'kodak', 'graphics', 'product' | ForEach-Object { Join-Path $root "images/$_" }) -join ','

dotnet build (Join-Path $root 'tools/PymPix.Bench') -c Release -v q | Out-Null
$bench = Join-Path $root 'tools/PymPix.Bench/bin/Release/net10.0/PymPix.Bench.dll'

function Invoke-Experiment {
    param(
        [string] $Label,
        [string] $Query = 'w=1600&fmt=webp',
        [int] $Concurrency = 8,
        [int] $Requests = 300,
        [string[]] $Env = @(),
        [string] $Image = 'pympix-api',
        [string] $Memory = '8g',
        [int] $Idle = 0
    )
    if ($Only -and ($Only | Where-Object { $Label -like $_ }).Count -eq 0) { return }

    docker rm -f pympix-load 2>$null | Out-Null
    # Defaults keep the limiter out of the way unless an experiment sets it.
    $all = @($Env)
    if (-not ($Env -match '^PymPix__MaxJobs=')) { $all += 'PymPix__MaxJobs=64' }
    if (-not ($Env -match '^PymPix__MaxQueue=')) { $all += 'PymPix__MaxQueue=1000' }
    $envArgs = $all | ForEach-Object { '-e', $_ }
    docker run -d --name pympix-load -p 18080:8080 --cpus 4 --memory $Memory @envArgs $Image | Out-Null
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) {
        try { Invoke-RestMethod http://localhost:18080/healthz | Out-Null; $up = $true } catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $up) { throw "API did not start for $Label" }

    dotnet $bench --load http://localhost:18080 --images $images --out $out --label $Label `
        --query $Query --concurrency $Concurrency --requests $Requests --idle $Idle --accept 'image/webp,*/*' |
        Select-Object -Last 1
    $state = docker inspect pympix-load --format '{{.State.Running}} oom={{.State.OOMKilled}} exit={{.State.ExitCode}}'
    "$Label -> $state"
    docker rm -f pympix-load | Out-Null
}

# A. Concurrency scaling, default glibc malloc.
foreach ($c in 1, 2, 4, 8, 16) {
    Invoke-Experiment -Label "scale-c$c" -Concurrency $c -Requests ([Math]::Max(80, 40 * $c))
}

# B. Allocator: long run, then 30 s idle. glibc default vs 2 arenas vs jemalloc.
Invoke-Experiment -Label 'alloc-glibc' -Requests 1500 -Idle 30
Invoke-Experiment -Label 'alloc-arena2' -Requests 1500 -Idle 30 -Env 'MALLOC_ARENA_MAX=2'
Invoke-Experiment -Label 'alloc-jemalloc' -Requests 1500 -Idle 30 -Env 'LD_PRELOAD=/usr/lib/x86_64-linux-gnu/libjemalloc.so.2'

# C. libvips threads per operation.
foreach ($t in 1, 4) {
    Invoke-Experiment -Label "vipsthreads$t-c1" -Concurrency 1 -Requests 80 -Env "PymPix__VipsConcurrency=$t"
    Invoke-Experiment -Label "vipsthreads$t-c8" -Concurrency 8 -Requests 320 -Env "PymPix__VipsConcurrency=$t"
}

# D. Subprocess encoders through the API: small and large outputs.
foreach ($w in 400, 1600) {
    Invoke-Experiment -Label "enc-vips-webp-w$w" -Query "w=$w&fmt=webp&encoder=vips-webp" -Requests 320
    Invoke-Experiment -Label "enc-cwebp-w$w" -Query "w=$w&fmt=webp&encoder=cwebp" -Requests 320
}

# E. Quality search on the request path (DSSIM ≈ SSIMULACRA2 70).
Invoke-Experiment -Label 'search-dssim-c4' -Query 'w=1600&fmt=webp&target=0.0025&metric=dssim' -Concurrency 4 -Requests 76

# F. Back-pressure: 4 jobs, queue 8, 32 clients.
Invoke-Experiment -Label 'limit-j4-q8-c32' -Concurrency 32 -Requests 400 -Env 'PymPix__MaxJobs=4', 'PymPix__MaxQueue=8'

# G. Memory limit: 1 GB container, 16 parallel jobs vs 6.
Invoke-Experiment -Label 'mem1g-j16' -Concurrency 16 -Requests 320 -Memory '1g' -Env 'PymPix__MaxJobs=16'
Invoke-Experiment -Label 'mem1g-j6' -Concurrency 16 -Requests 320 -Memory '1g' -Env 'PymPix__MaxJobs=6'

# H. Chiseled image (built-in encoders only), same load as scale-c8.
Invoke-Experiment -Label 'chiseled-c8' -Concurrency 8 -Requests 320 -Image 'pympix-api:chiseled'
