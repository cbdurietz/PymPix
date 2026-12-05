# Step 5 (local): cache keys, format negotiation and fallback through the stand-in edge.
# Needs the stack from deploy/local/docker-compose.yml, seeded with scripts/seed-azurite.ps1.
# Each experiment uses its own width so it starts cold at both the edge and the Blob cache;
# rerunning needs a fresh stack (docker compose down -v; up -d; seed).
$ErrorActionPreference = 'Stop'
[System.Threading.Thread]::CurrentThread.CurrentCulture = [cultureinfo]::InvariantCulture
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$out = Join-Path $root 'bench-out-step5'
New-Item -ItemType Directory -Force $out | Out-Null
$compose = @('compose', '-f', (Join-Path $root 'deploy/local/docker-compose.yml'))
$report = [System.Collections.Generic.List[string]]::new()
function Say([string] $line) { $report.Add($line); $line }
function Renders([int] $port = 8090) { (Invoke-RestMethod "http://localhost:$port/stats").images }

# Accept values modelled on common clients (illustrative, not an exhaustive survey).
$accepts = [ordered]@{
    'Chrome/Edge'      = 'image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8'
    'Firefox'          = 'image/avif,image/webp,image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5'
    'Firefox 65-92'    = 'image/webp,*/*'
    'Safari 17+'       = 'image/webp,image/avif,image/jxl,image/heic,image/heic-sequence,video/*;q=0.8,image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5'
    'Safari 14-16'     = 'image/webp,image/png,image/svg+xml,image/*;q=0.8,video/*;q=0.8,*/*;q=0.5'
    'Chrome <85'       = 'image/webp,image/apng,image/*,*/*;q=0.8'
    'fetch()'          = 'image/avif,image/webp,*/*'
    'Safari 13'        = 'image/png,image/svg+xml,image/*;q=0.8,video/*;q=0.8,*/*;q=0.5'
    'curl'             = '*/*'
    'no Accept'        = ''
    'crawler'          = 'image/*'
    'mail proxy'       = 'image/jpeg,image/png,image/*;q=0.8'
}
function Get-Img([string] $url, [string] $accept, [hashtable] $extra = @{}) {
    $h = @{} + $extra
    if ($accept) { $h['Accept'] = $accept }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-WebRequest $url -Headers $h -SkipHttpErrorCheck
    [pscustomobject]@{
        Status = [int]$r.StatusCode; Type = ($r.Headers['Content-Type'] -join ''); Bytes = $r.RawContentLength
        Edge = ($r.Headers['X-Edge-Cache'] -join ''); Api = ($r.Headers['X-PymPix-Cache'] -join '')
        Fallback = ($r.Headers['X-Edge-Fallback'] -join ''); ETag = ($r.Headers['ETag'] -join ''); Ms = $sw.Elapsed.TotalMilliseconds
    }
}

$kodak = 1..10 | ForEach-Object { 'kodak/kodim{0:00}.png' -f $_ }

# ---- E1: Accept fragmentation and wrong formats -----------------------------
Say '## E1: 10 images x 12 Accept values, per edge'
Say ''
Say '| Edge | Requests | Origin requests (edge misses) | API renders | Wrong format (WebP to a client without it) | JPEG/PNG to a WebP client |'
Say '| --- | ---: | ---: | ---: | ---: | ---: |'
$edges = [ordered]@{ 'naive (URL key)' = @(8081, 640); 'Vary: Accept honoured' = @(8082, 600); 'normalized key' = @(8083, 560) }
foreach ($name in $edges.Keys) {
    $port, $w = $edges[$name]
    $before = Renders
    $rows = for ($i = 0; $i -lt $kodak.Count; $i++) {
        $keys = @($accepts.Keys)
        for ($j = 0; $j -lt $keys.Count; $j++) {
            $client = $keys[($i + $j) % $keys.Count]   # rotate which client asks first
            $a = $accepts[$client]
            $r = Get-Img "http://localhost:$port/img/$($kodak[$i])?w=$w" $a
            $webpOk = $a -match 'image/webp'
            $r | Add-Member Client $client -PassThru | Add-Member Wrong ($r.Type -eq 'image/webp' -and -not $webpOk) -PassThru |
                Add-Member Missed ($r.Type -ne 'image/webp' -and $webpOk) -PassThru
        }
    }
    $after = Renders
    $rows | Export-Csv (Join-Path $out ("e1-{0}.csv" -f $port))
    Say ("| {0} | {1} | {2} | {3} | {4} | {5} |" -f $name, $rows.Count, @($rows | Where-Object Edge -ne 'HIT').Count,
        ($after.renders - $before.renders), @($rows | Where-Object Wrong).Count, @($rows | Where-Object Missed).Count)
}

# ---- E2: latency per layer -----------------------------------------------------
Say ''
Say '## E2: latency per layer (client-side ms; warm = median of 5)'
Say ''
Say '| Image | Render (API miss) | Blob cache hit (API) | Edge hit |'
Say '| --- | ---: | ---: | ---: |'
foreach ($img in @('kodak/kodim11.png?w=400', 'phone/20161011_085541.jpg?w=1600')) {
    $cold = (Get-Img "http://localhost:8090/img/$img" 'image/webp').Ms
    $blob = (1..5 | ForEach-Object { (Get-Img "http://localhost:8090/img/$img" 'image/webp').Ms } | Sort-Object)[2]
    Get-Img "http://localhost:8083/img/$img" 'image/webp' | Out-Null
    $edge = (1..5 | ForEach-Object { (Get-Img "http://localhost:8083/img/$img" 'image/webp').Ms } | Sort-Object)[2]
    Say ("| {0} | {1:0} | {2:0.0} | {3:0.0} |" -f $img, $cold, $blob, $edge)
}

# ---- E3: 16 identical cold requests at once -------------------------------------
Say ''
Say '## E3: 16 identical requests for a cold URL, sent at once'
Say ''
Say '| Path | Renders | Shared (waited for another render) | Blob hits | Max latency ms |'
Say '| --- | ---: | ---: | ---: | ---: |'
$herd = @(
    @('API, collapsing on', 8090, 8090, 1500),
    @('API, collapsing off', 8091, 8091, 1501),
    @('Edge with Vary, no lock -> API (collapsing on)', 8082, 8090, 1502),
    @('Normalized edge with cache lock -> API', 8083, 8090, 1503)
)
foreach ($h in $herd) {
    $label, $port, $statsPort, $w = $h
    $before = Renders $statsPort
    $url = "http://localhost:$port/img/phone/20161019_213605.jpg?w=$w"
    $lat = 1..16 | ForEach-Object -Parallel {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        Invoke-WebRequest $using:url -Headers @{ Accept = 'image/webp' } | Out-Null
        $sw.Elapsed.TotalMilliseconds
    } -ThrottleLimit 16
    $after = Renders $statsPort
    Say ("| {0} | {1} | {2} | {3} | {4:0} |" -f $label, ($after.renders - $before.renders), ($after.shared - $before.shared),
        ($after.hits - $before.hits), ($lat | Measure-Object -Maximum).Maximum)
}

# ---- E4: query-string variants --------------------------------------------------
Say ''
Say '## E4: four spellings of the same request'
Say ''
$variants = @('?w=500&fmt=auto', '?fmt=auto&w=500', '?w=500&fmt=auto&utm_source=news', '?w=500&fmt=auto&fbclid=abc123')
Say '| Edge | Edge misses | API renders |'
Say '| --- | ---: | ---: |'
foreach ($e in @(@('Vary: Accept honoured', 8082, 'kodak/kodim12.png'), @('normalized key', 8083, 'kodak/kodim13.png'))) {
    $label, $port, $img = $e
    $before = Renders
    $misses = @($variants | ForEach-Object { Get-Img "http://localhost:$port/img/$img$_" 'image/webp' } | Where-Object Edge -ne 'HIT').Count
    Say ("| {0} | {1} of 4 | {2} |" -f $label, $misses, ((Renders).renders - $before.renders))
}

# ---- E5: revalidation and outage ---------------------------------------------------
Say ''
Say '## E5: revalidation and API outage'
Say ''
$cachedUrl = 'http://localhost:8083/img/kodak/kodim14.png?w=400'
$first = Get-Img $cachedUrl 'image/webp'
$reval = Get-Img $cachedUrl 'image/webp' @{ 'If-None-Match' = $first.ETag }
Say "- If-None-Match through the normalized edge: $($reval.Status)"
docker @compose stop api 2>&1 | Out-Null
$hit = Get-Img $cachedUrl 'image/webp'
$fallback = Get-Img 'http://localhost:8083/img/kodak/kodim15.png?w=400' 'image/webp'
$vary = Get-Img 'http://localhost:8082/img/kodak/kodim15.png?w=400' 'image/webp'
$originalBytes = (Get-Item (Join-Path $root 'images/kodak/kodim15.png')).Length
Say "- API stopped, cached URL via normalized edge: $($hit.Status), edge $($hit.Edge)"
Say "- API stopped, uncached URL via normalized edge: $($fallback.Status) $($fallback.Type), $($fallback.Bytes) bytes (original: $originalBytes), fallback header '$($fallback.Fallback)'"
Say "- API stopped, uncached URL via the Vary edge (no fallback): $($vary.Status)"
docker @compose start api 2>&1 | Out-Null
for ($i = 0; $i -lt 40; $i++) { try { Invoke-RestMethod http://localhost:8090/healthz | Out-Null; break } catch { Start-Sleep -Milliseconds 500 } }

# ---- E6: source replaced under the same path ------------------------------------------
Say ''
Say '## E6: source replaced under the same path'
Say ''
$cs = 'DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;'
$u = 'kodak/kodim16.png?w=400'
$apiBefore = Get-Img "http://localhost:8090/img/$u" 'image/webp'
$edgeBefore = Get-Img "http://localhost:8083/img/$u" 'image/webp'
az storage blob upload --container-name sources --name kodak/kodim16.png --file (Join-Path $root 'images/kodak/kodim17.png') --overwrite --connection-string $cs -o none
$apiAfter = Get-Img "http://localhost:8090/img/$u" 'image/webp'
$edgeAfter = Get-Img "http://localhost:8083/img/$u" 'image/webp'
Say "- API: ETag $($apiBefore.ETag) -> $($apiAfter.ETag), $($apiBefore.Bytes) -> $($apiAfter.Bytes) bytes, cache '$($apiAfter.Api)'"
Say "- Edge: ETag $($edgeBefore.ETag) -> $($edgeAfter.ETag), edge '$($edgeAfter.Edge)' (stale until max-age expires or the edge is purged)"
az storage blob upload --container-name sources --name kodak/kodim16.png --file (Join-Path $root 'images/kodak/kodim16.png') --overwrite --connection-string $cs -o none

$report | Set-Content (Join-Path $out 'results.md')
