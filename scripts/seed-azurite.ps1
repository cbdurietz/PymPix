# Upload test images to Azurite's "sources" container (anonymous read, for the outage fallback).
param([string[]] $Sets = @('kodak', 'phone', 'graphics', 'product'))
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$cs = 'DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;'

az storage container create --name sources --public-access blob --connection-string $cs -o none
foreach ($set in $Sets) {
    az storage blob upload-batch --destination sources --destination-path $set --source (Join-Path $root "images/$set") `
        --overwrite --connection-string $cs -o none
    "uploaded $set"
}
