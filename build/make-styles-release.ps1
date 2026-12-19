# Prepares the styles GitHub release (-Tag, e.g. "styles-v2"): the rendered videos and stills that the installer bundles and Loopscape
# downloads. Run after rendering (wallpaper\make-loop.ps1, wallpaper\styles\build-styles.ps1), then upload every file
# in build\styles-release to the release and commit installer\styles.json + installer\styles-SHA256SUMS.txt.
# Every style is listed once per video format (<style>.<format>.mp4 from build\videos); Loopscape picks one.
# Each style also gets <style>.preview.jpg: 48 small frames (8 x 6, 320x180 each) from the first 8 seconds at 6 per
# second, which the settings window's Browse tab plays at 12 a second before you download the style. They are listed
# as { "preview": <style>, "file", "size", "sha256" } (no "name": older copies of Loopscape skip them).
# Release builds download these files and check them against those checksums, so the installer and the downloads
# are always the same bytes. Re-rendered styles need a new release tag: to change only some, download the current
# release into -VideoDir, replace those videos, and point -StylesDir at a folder with every published style's still
# (the still of a style that isn't in -VideoDir, such as one made from your own photo, is left out).
param(
  [string]$StylesDir = "$env:USERPROFILE\Loopscape\styles",   # the stills (*.png)
  [string]$VideoDir = (Join-Path $PSScriptRoot 'videos'),         # <style>.<format>.mp4
  [string]$LoopMp4 = "$env:USERPROFILE\Loopscape\loop.mp4",
  [string]$Tag = 'styles-v3',
  [string]$Out = (Join-Path $PSScriptRoot 'styles-release')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force $Out | Out-Null

$mp4s = @(Get-ChildItem $VideoDir -Filter *.mp4 | Where-Object { $_.Name -match '^[a-z0-9][a-z0-9-]*\.(h264|hevc|av1)\.mp4$' } | Sort-Object Name)
if ($mp4s.Count -eq 0) { throw "no rendered styles in $VideoDir" }
$mp4s | Copy-Item -Destination $Out
Copy-Item $LoopMp4 (Join-Path $Out 'loop.mp4')
# stills (tray thumbnails, panel previews, battery wallpaper) as one zip, only those of the styles in the release
$stills = @($mp4s | ForEach-Object { ($_.Name -split '\.')[0] } | Sort-Object -Unique | ForEach-Object { Join-Path $StylesDir "$_.png" })
$noStill = @($stills | Where-Object { -not (Test-Path $_) })
if ($noStill.Count) { throw "missing stills: $($noStill -join ', ')" }
Compress-Archive -Path $stills -DestinationPath (Join-Path $Out 'stills.zip') -CompressionLevel Optimal

# preview sheets, made from each style's H.264 video
$ff = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
if (-not $ff) { $ff = (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter ffmpeg.exe | Select-Object -First 1).FullName }
if (-not $ff) { throw 'ffmpeg not found (winget install Gyan.FFmpeg)' }
$previews = foreach ($m in $mp4s | Where-Object { $_.Name -like '*.h264.mp4' }) {
  $name = ($m.Name -split '\.')[0]
  $jpg = Join-Path $Out "$name.preview.jpg"
  & $ff -v error -y -t 8 -i $m.FullName -vf 'fps=6,scale=320:180:flags=area,tile=8x6' -frames:v 1 -q:v 5 $jpg
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path $jpg)) { throw "preview of $name failed" }
  Get-Item $jpg
}

$baseUrl = "https://github.com/choco-mazapan/loopscape/releases/download/$Tag/"
$hashes = @{}
$entries = foreach ($m in $mp4s) {
  $h = (Get-FileHash $m.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  $name, $format = $m.BaseName -split '\.'
  $hashes["$name $h"] = $true
  "    { `"name`": `"$name`", `"format`": `"$format`", `"file`": `"$($m.Name)`", `"size`": $($m.Length), `"sha256`": `"$h`" }"
}
$previewEntries = foreach ($p in $previews) {
  $h = (Get-FileHash $p.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  "    { `"preview`": `"$(($p.Name -split '\.')[0])`", `"file`": `"$($p.Name)`", `"size`": $($p.Length), `"sha256`": `"$h`" }"
}
# Videos of earlier releases that this one replaces: every one the installer\styles.json being replaced listed (as a
# current file or already as retired) that isn't in this release. Loopscape that finds one on disk downloads the current
# version (StyleDownloads.cs IsRetired); older copies of Loopscape skip these entries.
$manifest = Join-Path $root 'installer\styles.json'
$seen = @{}
$retired = @()
if (Test-Path $manifest) {
  foreach ($o in @((Get-Content $manifest -Raw | ConvertFrom-Json).styles)) {
    if ($o.preview) { continue }
    $style = if ($o.retired) { $o.retired } else { $o.name }
    $key = "$style $($o.sha256)"   # (Loopscape matches a style's own file: by style and hash)
    if (-not $style -or -not $o.sha256 -or $hashes.ContainsKey($key) -or $seen.ContainsKey($key)) { continue }
    $seen[$key] = $true
    $retired += "    { `"retired`": `"$style`", `"size`": $($o.size), `"sha256`": `"$($o.sha256)`" }"
  }
}
# Stills of earlier releases (Loopscape replaces one it finds on disk: StyleDownloads.cs OldStill): kept as listed. When a
# style's video is drawn anew, add its old still here by hand: { "oldStill": <style>, "size", "sha256" }, plus
# "design": <style> if the old design stays on as a style of its own.
$oldStills = @()
if (Test-Path $manifest) {
  $oldStills = @((Get-Content $manifest -Raw | ConvertFrom-Json).styles | Where-Object { $_.oldStill } | ForEach-Object {
    "    { `"oldStill`": `"$($_.oldStill)`", `"size`": $($_.size), `"sha256`": `"$($_.sha256)`"" + $(if ($_.design) { ", `"design`": `"$($_.design)`"" }) + ' }'
  })
}
$json = "{`r`n  `"baseUrl`": `"$baseUrl`",`r`n  `"styles`": [`r`n" + (@($entries) + @($previewEntries) + $retired + $oldStills -join ",`r`n") + "`r`n  ]`r`n}`r`n"
$utf8 = New-Object Text.UTF8Encoding $false
[IO.File]::WriteAllText($manifest, $json, $utf8)
$sums = Get-ChildItem $Out -File | Sort-Object Name | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" }
[IO.File]::WriteAllText((Join-Path $root 'installer\styles-SHA256SUMS.txt'), "# $Tag`n" + ($sums -join "`n") + "`n", $utf8)
# the panorama versions (build\wide), if there are any, go in the same release
& (Join-Path $PSScriptRoot 'make-wide-release.ps1') -Out $Out | Out-Null
$size = (Get-ChildItem $Out -File | Measure-Object Length -Sum).Sum
"$((Get-ChildItem $Out -File).Count) files ($([math]::Round($size / 1MB)) MB) in $Out - upload them to the '$Tag' release"
"$($retired.Count) older videos listed as replaced"
"Wrote installer\styles.json and installer\styles-SHA256SUMS.txt - commit them"
