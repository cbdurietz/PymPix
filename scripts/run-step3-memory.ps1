# Step 3b: peak memory and time per image and decode strategy, each in its own container
# process, so memory kept by earlier images cannot hide the cost of later ones.
# Output: bench-out-step3/memory/<strategy>/<file>/intake.csv and memory.csv (aggregated).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$images = Join-Path $root 'images'
$out = Join-Path $root 'bench-out-step3/memory'

$files = @(Get-ChildItem (Join-Path $images 'phone') -File) +
         @(Get-ChildItem (Join-Path $images 'large') -File) +
         @(Get-ChildItem (Join-Path $images 'graphics') -File)

foreach ($strategy in 'Full', 'ThumbnailLinear', 'Thumbnail') {
    foreach ($f in $files) {
        $rel = [IO.Path]::GetRelativePath($images, $f.FullName).Replace('\', '/')
        $dir = Join-Path $out "$strategy/$($f.BaseName)"
        New-Item -ItemType Directory -Force $dir | Out-Null
        docker run --rm -v "${images}:/images:ro" -v "${dir}:/out" pympix-bench `
            --images "/images/$rel" --out /out --intake --strategy $strategy --max-pixels 100000000 *> (Join-Path $dir 'run.log')
        "{0} {1}: exit {2}" -f $strategy, $rel, $LASTEXITCODE
    }
}

# Aggregate
$rows = foreach ($csv in Get-ChildItem $out -Recurse -Filter intake.csv) {
    $strategy = $csv.Directory.Parent.Name
    Import-Csv $csv.FullName | ForEach-Object { $_ | Add-Member -NotePropertyName strategy -NotePropertyValue $strategy -PassThru }
}
$rows | Select-Object strategy, file, width, height, code, ms, peak_delta_mb | Export-Csv (Join-Path $out 'memory.csv') -NoTypeInformation
