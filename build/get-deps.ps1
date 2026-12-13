# Downloads the files listed in build\deps.json (mpv, Rainmeter's installer) and, from the styles release listed in
# installer\styles-SHA256SUMS.txt, what the installer bundles (loop.mp4, stills.zip and the videos of deps.json's
# bundledStyles, picked as stage.ps1 picks them) into build\deps, checking every SHA-256. Used by the release workflow.
param([string]$Out = (Join-Path $PSScriptRoot 'deps'), [switch]$SkipStyles, [string]$StyleFormat = 'hevc')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = Split-Path $PSScriptRoot -Parent
New-Item -ItemType Directory -Force $Out | Out-Null

function Get-Checked($url, $sha, $dest) {
  if (-not $url.StartsWith('https://')) { throw "not an https URL: $url" }
  if ((Test-Path $dest) -and (Get-FileHash $dest -Algorithm SHA256).Hash.ToLowerInvariant() -eq $sha) { return }   # already here
  "downloading $url"
  Invoke-WebRequest $url -OutFile $dest -UseBasicParsing
  $got = (Get-FileHash $dest -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($got -ne $sha) { Remove-Item $dest; throw "checksum mismatch for $url`n  expected $sha`n  got      $got" }
}

$deps = Get-Content (Join-Path $PSScriptRoot 'deps.json') -Raw | ConvertFrom-Json
foreach ($name in 'mpv', 'rainmeter') {
  $d = $deps.$name
  if ($d.sha256 -eq 'TODO' -or $d.url -like 'TODO*') {
    if ($d.url -like 'https://*') {
      $tmp = Join-Path $Out ([IO.Path]::GetFileName($d.url))
      Invoke-WebRequest $d.url -OutFile $tmp -UseBasicParsing
      throw "deps.json: $name has no sha256 yet. Fetched file: $tmp  sha256 $((Get-FileHash $tmp -Algorithm SHA256).Hash.ToLowerInvariant())"
    }
    throw "deps.json: fill in the url and sha256 for $name"
  }
  Get-Checked $d.url $d.sha256.ToLowerInvariant() (Join-Path $Out ([IO.Path]::GetFileName($d.url)))
}

if (-not $SkipStyles) {
  $lines = Get-Content (Join-Path $root 'installer\styles-SHA256SUMS.txt')
  $tag = ($lines[0] -replace '^#\s*', '').Trim()
  $dir = Join-Path $Out 'styles'
  New-Item -ItemType Directory -Force $dir | Out-Null
  # videos: only the bundled styles', in the format the installer bundles or H.264 for a style without one
  # (Loopscape downloads the rest itself)
  $manifest = @((Get-Content (Join-Path $root 'installer\styles.json') -Raw | ConvertFrom-Json).styles | Where-Object { $_.name })
  $want = @{}
  foreach ($b in $deps.bundledStyles) {
    $e = @($manifest | Where-Object { $_.name -eq $b -and $_.format -eq $StyleFormat })
    if (-not $e) { $e = @($manifest | Where-Object { $_.name -eq $b -and $_.format -eq 'h264' }) }
    if (-not $e) { throw "bundled style $b is not in installer\styles.json" }
    $want[$e[0].file] = $true
  }
  foreach ($l in $lines | Select-Object -Skip 1) {
    if ($l -notmatch '^([0-9a-f]{64})\s+(\S+)$') { continue }
    $sha = $Matches[1]; $file = $Matches[2]
    if ($file -match '\.(h264|hevc|av1)\.mp4$' -and -not $want.ContainsKey($file)) { continue }
    Get-Checked "https://github.com/choco-mazapan/loopscape/releases/download/$tag/$file" $sha (Join-Path $dir $file)
  }
}
"Dependencies in $Out"
