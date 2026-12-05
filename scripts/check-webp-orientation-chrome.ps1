# Does a real browser (headless Chrome or Edge) apply the EXIF orientation in a WebP file?
# Needs the files exported by: PymPix.Bench --strip-webp --strip-source <img> --out bench-out-strip-webp
# (orientation/o<n>.webp with an EXIF orientation tag, o<n>.rot.png = libvips autorotate, o<n>.raw.png = unrotated).
param([string] $Dir = (Join-Path $PSScriptRoot '../bench-out-strip-webp/orientation'))
$ErrorActionPreference = 'Stop'
$Dir = (Resolve-Path $Dir).Path
$browser = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw 'Chrome or Edge not found' }

$list = (Get-ChildItem $Dir -Filter *.webp | ForEach-Object { "'$($_.Name)'" }) -join ','
@"
<!DOCTYPE html><html><body><pre id="out">running</pre><script>
const files = [$list];
function load(src) { return new Promise((res, rej) => { const i = new Image(); i.onload = () => res(i); i.onerror = () => rej(src); i.src = src; }); }
function pixels(img) { const c = document.createElement('canvas'); c.width = img.naturalWidth; c.height = img.naturalHeight; const x = c.getContext('2d'); x.drawImage(img, 0, 0); return x.getImageData(0, 0, c.width, c.height).data; }
function cmp(a, b) { if (a.length !== b.length) return 'size differs'; let max = 0, sum = 0, n = 0; for (let k = 0; k < a.length; k += 4) for (let ch = 0; ch < 3; ch++) { const d = Math.abs(a[k+ch] - b[k+ch]); if (d > max) max = d; sum += d; n++; } return 'max=' + max + ' mean=' + (sum / n).toFixed(3); }
(async () => {
  const lines = ['file | natural size | vs rotated (libvips autorotate) | vs unrotated'];
  for (const f of files) {
    try {
      const img = await load(f), rot = await load(f.replace(/\.webp$/, '.rot.png')), raw = await load(f.replace(/\.webp$/, '.raw.png'));
      const p = pixels(img);
      lines.push(f + ' | ' + img.naturalWidth + 'x' + img.naturalHeight + ' | ' + cmp(p, pixels(rot)) + ' | ' + cmp(p, pixels(raw)));
    } catch (e) { lines.push(f + ' | error ' + e); }
  }
  document.getElementById('out').textContent = lines.join('\n') + '\nDONE ' + navigator.userAgent;
})();
</script></body></html>
"@ | Set-Content (Join-Path $Dir 'index.html') -Encoding utf8

# Canvas reads of file:// images need web security off; a throwaway profile keeps that isolated.
$profile = Join-Path ([IO.Path]::GetTempPath()) "pympix-chrome-$PID"
$url = 'file:///' + ($Dir -replace '\\', '/') + '/index.html'
$dom = & $browser --headless=new --disable-gpu --disable-web-security --allow-file-access-from-files "--user-data-dir=$profile" `
    --virtual-time-budget=60000 --dump-dom $url 2>$null | Out-String
Remove-Item $profile -Recurse -Force -ErrorAction SilentlyContinue
$out = [regex]::Match($dom, '(?s)<pre id="out">(.*?)</pre>').Groups[1].Value -replace '&amp;', '&'
$out | Set-Content (Join-Path (Split-Path $Dir) 'chrome.txt')
$out
