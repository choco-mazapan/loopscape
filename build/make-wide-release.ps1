# Adds the panorama versions of the styles (Mpv.cs WideVideoFor, StyleDownloads.cs RequestWide) to the styles release:
# build\wide\32x9-<height>p\<style>.<format>.mp4 (AV1 and HEVC only: H.264 is too much for most chips that wide) become
# -Out\<style>.32x9-<height>p.<format>.mp4. Upload those to the release installer\styles.json's baseUrl points at, then
# commit installer\styles.json and installer\styles-SHA256SUMS.txt. The wide entries in both are replaced; everything
# else stays as it is. make-styles-release.ps1 runs this too, so a new styles release keeps them.
param(
  [string]$WideDir = (Join-Path $PSScriptRoot 'wide'),
  [string]$Out = (Join-Path $PSScriptRoot 'wide-release')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$wideName = '^[a-z0-9][a-z0-9-]*\.32x9-[1-9][0-9]{2,3}p\.(hevc|av1)\.mp4$'
New-Item -ItemType Directory -Force $Out | Out-Null
Get-ChildItem $Out -File | Where-Object { $_.Name -match $wideName } | Remove-Item

$files = @()
$entries = @()
if (Test-Path $WideDir) {
  foreach ($d in Get-ChildItem $WideDir -Directory | Where-Object { $_.Name -match '^32x9-[1-9][0-9]{2,3}p$' } | Sort-Object Name) {
    foreach ($m in Get-ChildItem $d.FullName -Filter *.mp4 | Where-Object { $_.Name -match '^[a-z0-9][a-z0-9-]*\.(hevc|av1)\.mp4$' } | Sort-Object Name) {
      $name, $format = $m.BaseName -split '\.'
      $file = "$name.$($d.Name).$format.mp4"
      Copy-Item $m.FullName (Join-Path $Out $file)
      $h = (Get-FileHash $m.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
      $files += "$h  $file"
      $entries += "    { `"wide`": `"$name`", `"folder`": `"$($d.Name)`", `"format`": `"$format`", `"file`": `"$file`", `"size`": $($m.Length), `"sha256`": `"$h`" }"
    }
  }
}

# styles.json: one entry per line between "styles": [ and ]
$manifest = Join-Path $root 'installer\styles.json'
$lines = [IO.File]::ReadAllLines($manifest)
$open = [Array]::FindIndex($lines, [Predicate[string]]{ param($l) $l -match '"styles"\s*:\s*\[' })
$close = [Array]::FindLastIndex($lines, [Predicate[string]]{ param($l) $l.Trim() -eq ']' })
if ($open -lt 0 -or $close -le $open) { throw "can't read $manifest" }
$keep = @($lines[($open + 1)..($close - 1)] | Where-Object { $_.Trim().Length -gt 0 -and $_ -notmatch '"wide"\s*:' } | ForEach-Object { $_.TrimEnd().TrimEnd(',') })
$json = (@($lines[0..$open]) -join "`r`n") + "`r`n" + (@($keep) + $entries -join ",`r`n") + "`r`n" + (@($lines[$close..($lines.Count - 1)]) -join "`r`n") + "`r`n"
$utf8 = New-Object Text.UTF8Encoding $false
[IO.File]::WriteAllText($manifest, $json, $utf8)
$null = $json | ConvertFrom-Json   # (still valid)

$sumsPath = Join-Path $root 'installer\styles-SHA256SUMS.txt'
$sums = @([IO.File]::ReadAllLines($sumsPath) | Where-Object { $_.Length -gt 0 -and ($_ -split '\s+')[-1] -notmatch $wideName })
[IO.File]::WriteAllText($sumsPath, ((@($sums) + $files) -join "`n") + "`n", $utf8)

$size = (Get-ChildItem $Out -File | Where-Object { $_.Name -match $wideName } | Measure-Object Length -Sum).Sum
"$($files.Count) wide videos ($([math]::Round($size / 1MB)) MB) in $Out - upload them to the release styles.json points at"
"Updated installer\styles.json and installer\styles-SHA256SUMS.txt - commit them"
