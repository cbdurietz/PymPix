# Downloads the Kodak Lossless True Color Image Suite (24 photos, 768x512 PNG)
# into images/kodak. A common, freely usable photo benchmark; it has no graphics,
# screenshots, transparency or EXIF cases, so add your own images for those.
param([string]$Dest = (Join-Path $PSScriptRoot '..\images\kodak'))

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Dest | Out-Null

1..24 | ForEach-Object {
    $name = 'kodim{0:D2}.png' -f $_
    $target = Join-Path $Dest $name
    if (-not (Test-Path $target)) {
        Invoke-WebRequest -Uri "https://r0k.us/graphics/kodak/kodak/$name" -OutFile $target
        Write-Host "fetched $name"
    }
}
