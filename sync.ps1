# Pushes this project to the running setup in one go:
#   - regenerates the settings panel (rainmeter\gen-settings-ini.ps1) and rebuilds WeatherFetch.exe / WifiInfo.exe if
#     their source changed
#   - copies the Rainmeter skin to Documents\Rainmeter\Skins\Loopscape, keeping what lives only there:
#       Settings.inc values (new keys are added), widget layout (SnapAttach, SnapPlace, SnapSize, View), the panel's last tab (Tab),
#       and the bundled fonts (Rainmeter locks them; copied only if missing)
#   - rebuilds and restarts Loopscape if its source (wallpaper\Loopscape\) changed (or with -RebuildLoopscape); new Loopscape.ini keys are added
#   - refreshes the widgets
#   - saves this folder as sourceFolder= in Loopscape.ini, so the tray's Update Loopscape can update from it (update.ps1)
#   .\sync.ps1            .\sync.ps1 -DryRun            .\sync.ps1 -RebuildLoopscape
#   -Progress also prints "progress <percent> <step>" lines, which update.ps1 shows as its progress bar
param([switch]$DryRun, [switch]$RebuildLoopscape, [switch]$Progress)
$ErrorActionPreference = 'Stop'
$root    = $PSScriptRoot
$skinSrc = Join-Path $root 'rainmeter\Loopscape'
$skinDst = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Rainmeter\Skins\Loopscape'
$lwDir   = Join-Path $env:USERPROFILE 'Loopscape'
$rm      = "$env:ProgramFiles\Rainmeter\Rainmeter.exe"
$runtimeKeys = 'SnapAttach', 'SnapPlace', 'SnapSize', 'View', 'Tab'     # written by the skins at runtime: the live value wins
$changed = New-Object System.Collections.Generic.List[string]
# Loopscape runs once per Windows session: stop, start and look for this session's copy only. Another signed-in
# user's copy can't be stopped from here, and with $ErrorActionPreference = 'Stop' trying would end the sync.
$session = (Get-Process -Id $PID).SessionId
function Get-OurLoopscape { @(Get-Process Loopscape -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session }) }
function Say($m) { if ($DryRun) { "[dry run] $m" } else { $m } }
function Step($percent, $what) { if ($Progress) { "progress $percent $what" } }

function Read-Text($path) {
  $bytes = [IO.File]::ReadAllBytes($path)
  $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
  @{ Text = [Text.Encoding]::UTF8.GetString($bytes, $(if ($bom) { 3 } else { 0 }), $bytes.Length - $(if ($bom) { 3 } else { 0 })); Bom = $bom }
}
function Write-Text($path, $text, $bom) { if (-not $DryRun) { [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding $bom)) } }
function Get-Keys($text) {
  $d = [ordered]@{}
  foreach ($line in $text -split "`r?`n") { if ($line -match '^\s*([^;#\[\s][^=]*?)\s*=(.*)$' -and -not $d.Contains($Matches[1])) { $d[$Matches[1]] = $Matches[2] } }
  $d
}
# Adds keys the live file lacks (with the comment lines just above them in the source); never changes existing values
function Merge-NewKeys($src, $dst) {
  $s = (Read-Text $src).Text; $d = Read-Text $dst
  $have = Get-Keys $d.Text
  $add = New-Object System.Collections.Generic.List[string]; $comments = New-Object System.Collections.Generic.List[string]
  foreach ($line in $s -split "`r?`n") {
    if ($line -match '^\s*;') { $comments.Add($line); continue }
    if ($line -match '^\s*([^;#\[\s][^=]*?)\s*=' -and -not $have.Contains($Matches[1])) { $add.AddRange($comments); $add.Add($line) }
    $comments.Clear()
  }
  if ($add.Count -eq 0) { return }
  $changed.Add("$dst (+$(@($add | Where-Object { $_ -notmatch '^\s*;' }).Count) keys)")
  Write-Text $dst ($d.Text.TrimEnd("`r", "`n") + "`r`n" + ($add -join "`r`n") + "`r`n") $d.Bom
}

# ---- 1. generated / compiled files in the project ----
Step 0 'Preparing the Settings panel'
if (-not $DryRun) { & (Join-Path $root 'rainmeter\gen-settings-ini.ps1') | Out-Null }
# Programs are compiled by build\build.ps1 (the same build the installer uses) when a source or the icon is newer
# than the copy in use. WeatherFetch / WifiInfo go into the skin's @Resources, Loopscape into %USERPROFILE%\Loopscape.
$icon  = Join-Path $root 'rainmeter\Loopscape.ico'
$built = Join-Path $root 'build\out'
# True when $exe is missing or older than any of its sources ($src may be a wildcard) or the icon
function Test-Stale($exe, $src) {
  if (-not (Test-Path $exe)) { return $true }
  $built = (Get-Item $exe).LastWriteTime
  [bool](@(Get-Item $src) + (Get-Item $icon) | Where-Object { $_.LastWriteTime -gt $built })
}
$wfExe = Join-Path $skinSrc '@Resources\WeatherFetch.exe'; $wiExe = Join-Path $skinSrc '@Resources\WifiInfo.exe'
$lwExe = Join-Path $lwDir 'Loopscape.exe'
# installed with the setup program: update that copy
$installedLw = Join-Path $env:LOCALAPPDATA 'Programs\Loopscape\Loopscape.exe'
if (Test-Path $installedLw) { $lwExe = $installedLw }
$staleWf = Test-Stale $wfExe (Join-Path $root 'rainmeter\WeatherFetch.cs')
$staleWi = Test-Stale $wiExe (Join-Path $root 'rainmeter\WifiInfo.cs')
$staleLw = $RebuildLoopscape -or (Test-Stale $lwExe (Join-Path $root 'wallpaper\Loopscape\*.cs'))
if ($staleWf -or $staleWi -or $staleLw) {
  Step 10 'Building Loopscape and the widget helpers'
  Say 'building (build\build.ps1)'
  if (-not $DryRun) { & (Join-Path $root 'build\build.ps1') -OutDir $built | Out-Null }
  if ($staleWf) { Say 'updated WeatherFetch.exe'; if (-not $DryRun) { Copy-Item (Join-Path $built 'WeatherFetch.exe') $wfExe -Force } }
  if ($staleWi) { Say 'updated WifiInfo.exe'; if (-not $DryRun) { Copy-Item (Join-Path $built 'WifiInfo.exe') $wiExe -Force } }
}

# ---- 2. skin files ----
Step 60 'Copying the widgets'
# a new widget folder: Rainmeter only knows the configs it found at start, so it has to rescan (step 4)
$newConfigs = @(Get-ChildItem $skinSrc -Directory | Where-Object { $_.Name -ne '@Resources' -and -not (Test-Path (Join-Path $skinDst $_.Name)) })
foreach ($f in Get-ChildItem $skinSrc -Recurse -File) {
  $rel = $f.FullName.Substring($skinSrc.Length + 1)
  $dst = Join-Path $skinDst $rel
  if ($rel -eq '@Resources\Settings.inc') { if (Test-Path $dst) { Merge-NewKeys $f.FullName $dst; continue } }
  if ($rel -like '@Resources\Fonts\*' -and (Test-Path $dst)) { continue }
  if ((Test-Path $dst) -and (Get-FileHash $f.FullName).Hash -eq (Get-FileHash $dst).Hash) { continue }
  if ($f.Extension -eq '.ini' -and (Test-Path $dst)) {
    # keep the live runtime values
    $live = Get-Keys (Read-Text $dst).Text
    $new = Read-Text $f.FullName; $text = $new.Text
    foreach ($k in $runtimeKeys) {
      if (-not $live.Contains($k)) { continue }
      if ($text -match "(?m)^$k=") { $text = [regex]::Replace($text, "(?m)^$k=.*$", "$k=$($live[$k])") }
      else { $text = [regex]::Replace($text, '(?m)^\[Variables\]\s*$', "[Variables]`r`n$k=$($live[$k])", 1) }
    }
    if ($text -eq (Read-Text $dst).Text) { continue }
    $changed.Add($rel); Write-Text $dst $text $new.Bom; continue
  }
  $changed.Add($rel)
  if (-not $DryRun) { New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null; Copy-Item $f.FullName $dst -Force }
}

# ---- 3. Loopscape ----
if ($staleLw) {
  Step 75 'Restarting Loopscape'
  $changed.Add('Loopscape.exe (rebuilt, restarted)')
  if (-not $DryRun) {
    New-Item -ItemType Directory -Force $lwDir | Out-Null
    # ask the running copy to quit (it stops its mpv); stop it if it doesn't
    if (Test-Path $lwExe) { Start-Process $lwExe '--quit' -Wait -ErrorAction SilentlyContinue }
    Get-OurLoopscape | Stop-Process -Force
    # this session's wallpaper mpv only (its pipe is loopscape-<session>, or loopscape before that was added)
    Get-CimInstance Win32_Process -Filter "Name='mpv.exe' AND SessionId=$session" | Where-Object { $_.CommandLine -like '*pipe\loopscape*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
    Start-Sleep -Milliseconds 500
    Copy-Item (Join-Path $built 'Loopscape.exe') $lwExe -Force
  }
}
$lwIni = Join-Path $lwDir 'Loopscape.ini'
if (Test-Path $lwIni) { Merge-NewKeys (Join-Path $root 'wallpaper\Loopscape.ini') $lwIni }
# Update Loopscape (tray menu, Settings panel) runs update.ps1 from the clone named here
if ((Test-Path $lwIni) -and (Test-Path (Join-Path $root '.git'))) {
  $ini = Read-Text $lwIni
  $line = "sourceFolder=$root"
  if ($ini.Text -notmatch "(?m)^sourceFolder=$([regex]::Escape($root))\r?$") {
    $text = if ($ini.Text -match '(?m)^sourceFolder=') { [regex]::Replace($ini.Text, '(?m)^sourceFolder=[^\r\n]*', $line.Replace('$', '$$')) }
            else { $ini.Text.TrimEnd("`r", "`n") + "`r`n" + $line + "`r`n" }
    $changed.Add("$lwIni (sourceFolder)"); Write-Text $lwIni $text $ini.Bom
  }
}
if (-not $DryRun -and (Get-OurLoopscape).Count -eq 0) {
  # start it through Explorer, like at sign-in (a copy started by this shell could end up inside an app sandbox)
  & explorer.exe $lwExe
}

# ---- 4. refresh the widgets ----
Step 90 'Refreshing the widgets'
if (-not $DryRun -and $changed.Count -gt 0 -and (Test-Path $rm)) {
  $rmIni = Join-Path $env:APPDATA 'Rainmeter\Rainmeter.ini'
  $rmText = if (Test-Path $rmIni) { [IO.File]::ReadAllText($rmIni) } else { '' }
  if ($newConfigs.Count -gt 0) { & $rm !RefreshApp; Start-Sleep -Seconds 2 }
  foreach ($cfg in (Get-ChildItem $skinSrc -Directory | Where-Object Name -ne '@Resources' | ForEach-Object { "Loopscape\$($_.Name)" })) {
    # only configs that are open (refreshing a closed one is an error in Rainmeter's log)
    if ($rmText -match "(?ms)^\[$([regex]::Escape($cfg))\]\s*\r?\nActive=([1-9])") { & $rm !Refresh $cfg }
  }
}
# The tray menu and the Settings panel say "up to date" from what update.ps1 last found (updatestatus.txt). That was
# about one commit: once this installs another one (a git pull or checkout by hand), the saved status no longer holds.
# update.ps1 saves a new one after it runs this.
$statusFile = Join-Path $env:LOCALAPPDATA 'Loopscape\updatestatus.txt'
if (-not $DryRun -and (Test-Path $statusFile) -and (Test-Path (Join-Path $root '.git'))) {
  # when git can't say which commit this is, drop the status too: better no "up to date" than a wrong one
  $head = $null
  try {
    $git = (Get-Command git.exe -ErrorAction SilentlyContinue).Source
    if (-not $git) { $git = "$env:ProgramFiles\Git\cmd\git.exe" }
    if (Test-Path $git) { $head = (& $git -C $root rev-parse HEAD | Select-Object -First 1) }
  } catch { }
  $saved = (Get-Content -LiteralPath $statusFile | Where-Object { $_ -like 'commit=*' } | Select-Object -First 1) -replace '^commit=', ''
  if (-not $head -or $saved -ne $head) { Remove-Item -LiteralPath $statusFile -Force -ErrorAction SilentlyContinue }
}
if ($changed.Count -eq 0) { Say 'Everything is already up to date.' }
else { Say "Updated:"; $changed | ForEach-Object { "  $_" } }
Step 100 'Done'
