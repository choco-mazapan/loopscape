# Installs this working copy on this PC, for development (users install and update with the setup program):
#   - builds Loopscape.exe, WeatherFetch.exe and WifiInfo.exe with build\build.ps1 when a source is newer than the copy
#     in use (or with -RebuildLoopscape)
#   - copies the Rainmeter skin's tracked files to Documents\Rainmeter\Skins\Loopscape, plus the helpers just built,
#     and removes the old Rainmeter settings panel (Skins\Loopscape\Settings), as the installer does.
#     What belongs to you there is never replaced: Settings.inc, the widget layouts in @Resources\Layout, and the
#     bundled fonts (Rainmeter locks them; copied only if missing)
#   - restarts this session's Loopscape with the new Loopscape.exe, which adds the settings this version introduced to
#     Loopscape.ini and Settings.inc (DefaultSettings.cs) and creates Loopscape.ini on a new PC
#   - points the Start menu's "Loopscape" at the window and removes "Loopscape settings", as the installer does
#   - refreshes the open widgets
#   .\sync.ps1            .\sync.ps1 -DryRun            .\sync.ps1 -RebuildLoopscape
param([switch]$DryRun, [switch]$RebuildLoopscape)
$ErrorActionPreference = 'Stop'
$root    = $PSScriptRoot
$skinSrc = Join-Path $root 'rainmeter\Loopscape'
$skinDst = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Rainmeter\Skins\Loopscape'
$lwDir   = Join-Path $env:USERPROFILE 'Loopscape'
$rm      = "$env:ProgramFiles\Rainmeter\Rainmeter.exe"
$widgets = 'Clock', 'WiFi', 'NowShowing', 'SunMoon', 'Rain', 'System', 'Calendar'
$changed = New-Object System.Collections.Generic.List[string]
# Loopscape runs once per Windows session: stop, start and look for this session's copy only. Another signed-in
# user's copy can't be stopped from here, and with $ErrorActionPreference = 'Stop' trying would end the sync.
$session = (Get-Process -Id $PID).SessionId
function Get-OurLoopscape { @(Get-Process Loopscape -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session }) }
function Say($m) { if ($DryRun) { "[dry run] $m" } else { $m } }

# ---- 1. compiled files ----
$icon  = Join-Path $root 'rainmeter\Loopscape.ico'
$built = Join-Path $root 'build\out'
# True when $exe is missing or older than any of its sources or the icon. A time in the future can't be trusted
# (installers up to 1.2.0 stamped their files with the build machine's UTC clock read as local time), so it counts too.
function Test-Stale($exe, [string[]]$src) {
  if (-not (Test-Path $exe)) { return $true }
  $time = (Get-Item $exe).LastWriteTime
  if ($time -gt (Get-Date).AddMinutes(5)) { return $true }
  [bool](@(Get-Item $src) + (Get-Item $icon) | Where-Object { $_.LastWriteTime -gt $time })
}
$wfExe = Join-Path $skinDst '@Resources\WeatherFetch.exe'; $wiExe = Join-Path $skinDst '@Resources\WifiInfo.exe'
$lwExe = Join-Path $lwDir 'Loopscape.exe'
# installed with the setup program: update that copy
$installedLw = Join-Path $env:LOCALAPPDATA 'Programs\Loopscape\Loopscape.exe'
if (Test-Path $installedLw) { $lwExe = $installedLw }
$staleWf = Test-Stale $wfExe (Join-Path $root 'rainmeter\WeatherFetch.cs')
$staleWi = Test-Stale $wiExe (Join-Path $root 'rainmeter\WifiInfo.cs')
# the settings templates are compiled into Loopscape.exe too
$staleLw = $RebuildLoopscape -or (Test-Stale $lwExe @((Join-Path $root 'wallpaper\Loopscape\*.cs'), (Join-Path $root 'wallpaper\Loopscape.ini'),
                                                     (Join-Path $root 'wallpaper\Settings\*.cs'),
                                                     (Join-Path $skinSrc '@Resources\Settings.inc')))
if ($staleWf -or $staleWi -or $staleLw) {
  Say 'building (build\build.ps1)'
  if (-not $DryRun) { & (Join-Path $root 'build\build.ps1') -OutDir $built | Out-Null }
}

# ---- 2. the skin ----
# Up to 1.1 each widget kept its view and place in its own .ini, which is replaced below: move them to the widget's
# layout file first, as the installer does (installer\Loopscape.iss MigrateLayouts)
foreach ($w in $widgets) {
  $ini = Join-Path $skinDst "$w\$w.ini"; $layout = Join-Path $skinDst "@Resources\Layout\$w.inc"
  if (-not (Test-Path $ini) -or (Test-Path $layout)) { continue }
  $old = Get-Content -LiteralPath $ini | Where-Object { $_ -match '^(View|SnapAttach|SnapPlace|SnapSize|Tab)=' }
  $changed.Add("@Resources\Layout\$w.inc (from $w.ini)")
  if (-not $DryRun) {
    New-Item -ItemType Directory -Force (Split-Path $layout) | Out-Null
    $text = "; Where this widget is and how it looks, saved as you change it. Updates never replace this file.`r`n[Variables]`r`n"
    if ($old) { $text += ($old -join "`r`n") + "`r`n" }
    [IO.File]::WriteAllText($layout, $text, (New-Object Text.UTF8Encoding $false))
  }
}
# The old settings panel (replaced by the settings window in 1.2): close it if Rainmeter has it open, then remove it,
# as the installer does (installer\Loopscape.iss RemoveOldSettingsPanel)
# Only once Rainmeter.ini says it's closed (deleting a skin Rainmeter has open makes it complain), and only its own
# files: anything else in the folder stays.
$oldPanel = Join-Path $skinDst 'Settings'
$removedPanel = $false
function Test-OldPanelOpen {
  $ini = Join-Path $env:APPDATA 'Rainmeter\Rainmeter.ini'
  (Test-Path $ini) -and ([IO.File]::ReadAllText($ini) -match '(?ms)^\[Loopscape\\Settings\]\s*\r?\nActive=([1-9])')
}
if ((Test-Path $oldPanel) -and -not $DryRun) {
  if ((Test-OldPanelOpen) -and (Get-Process Rainmeter -ErrorAction SilentlyContinue) -and (Test-Path $rm)) {
    & $rm '!DeactivateConfig' 'Loopscape\Settings'
    for ($i = 0; $i -lt 25 -and (Test-OldPanelOpen); $i++) { Start-Sleep -Milliseconds 200 }
  }
  if (Test-OldPanelOpen) { 'The old settings panel is still open in Rainmeter: close it (or start Rainmeter) and sync again to remove it.' }
  else {
    foreach ($f in 'Settings.ini', 'settings.lua') { Remove-Item -LiteralPath (Join-Path $oldPanel $f) -Force -ErrorAction SilentlyContinue }
    if (-not (Get-ChildItem -LiteralPath $oldPanel -Force)) { Remove-Item -LiteralPath $oldPanel -Force }
    Remove-Item -LiteralPath (Join-Path $skinDst '@Resources\Layout\Settings.inc') -Force -ErrorAction SilentlyContinue
    $changed.Add('removed the old settings panel (Settings)')
    $removedPanel = $true
  }
}
elseif (Test-Path $oldPanel) { $changed.Add('removed the old settings panel (Settings)') }
# A new widget folder: Rainmeter only knows the configs it found at start, so it has to rescan (step 4)
$newConfigs = @(Get-ChildItem $skinSrc -Directory | Where-Object { $_.Name -ne '@Resources' -and -not (Test-Path (Join-Path $skinDst $_.Name)) })
# Tracked files only, so nothing left over in the working copy (an old build, a test file) is installed
$tracked = @(git -C $root ls-files -- 'rainmeter/Loopscape')
if ($LASTEXITCODE -ne 0 -or $tracked.Count -eq 0) { throw 'git ls-files failed' }
$files = @($tracked | ForEach-Object { @{ Src = Join-Path $root ($_ -replace '/', '\'); Rel = $_.Substring('rainmeter/Loopscape/'.Length) -replace '/', '\' } })
# the helpers, from this build (git ignores them)
if ($staleWf) { $files += @{ Src = Join-Path $built 'WeatherFetch.exe'; Rel = '@Resources\WeatherFetch.exe' } }
if ($staleWi) { $files += @{ Src = Join-Path $built 'WifiInfo.exe'; Rel = '@Resources\WifiInfo.exe' } }
foreach ($f in $files) {
  $dst = Join-Path $skinDst $f.Rel
  $yours = $f.Rel -eq '@Resources\Settings.inc' -or $f.Rel -like '@Resources\Layout\*' -or $f.Rel -like '@Resources\Fonts\*'
  if ((Test-Path $dst) -and ($yours -or (Get-FileHash $f.Src).Hash -eq (Get-FileHash $dst).Hash)) { continue }
  $changed.Add($f.Rel)
  if (-not $DryRun) { New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null; Copy-Item $f.Src $dst -Force }
}
# The same files in the program folder, as the installer leaves them for the settings window's Get widgets
$widgetsCopy = Join-Path (Split-Path $lwExe) 'widgets'
$copyFiles = @($files) + @(@{ Src = Join-Path $built 'WeatherFetch.exe'; Rel = '@Resources\WeatherFetch.exe' }, @{ Src = Join-Path $built 'WifiInfo.exe'; Rel = '@Resources\WifiInfo.exe' })
foreach ($f in $copyFiles) {
  $dst = Join-Path $widgetsCopy $f.Rel
  if (-not (Test-Path $f.Src) -or ((Test-Path $dst) -and (Get-FileHash $f.Src).Hash -eq (Get-FileHash $dst).Hash)) { continue }
  if (-not $DryRun) { New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null; Copy-Item $f.Src $dst -Force }
}

# ---- 3. Loopscape ----
# The live renderer (built separately: live\renderer\build.ps1) and the live styles' data (tracked files only), as
# build\stage.ps1 lays them out; any that differ from the installed copies are replaced while Loopscape is stopped
$liveFiles = @()
$liveExe = Join-Path $root 'live\renderer\out\loopscape-live.exe'
if (Test-Path $liveExe) {
  $liveDir = Join-Path (Split-Path $lwExe) 'live'
  $liveFiles += @{ Src = $liveExe; Dst = Join-Path $liveDir 'loopscape-live.exe' }
  foreach ($t in @(git -C $root ls-files -- 'live/styles')) {
    $liveFiles += @{ Src = Join-Path $root ($t -replace '/', '\'); Dst = Join-Path $liveDir ($t.Substring('live/'.Length) -replace '/', '\') }
  }
  $liveFiles = @($liveFiles | Where-Object { -not (Test-Path $_.Dst) -or (Get-FileHash $_.Src).Hash -ne (Get-FileHash $_.Dst).Hash })
  if ($liveFiles.Count -gt 0) { $changed.Add("live renderer and styles ($($liveFiles.Count) files)") }
}
if ($staleLw -or $liveFiles.Count -gt 0) {
  if ($staleLw) { $changed.Add('Loopscape.exe (rebuilt, restarted)') }
  if (-not $DryRun) {
    New-Item -ItemType Directory -Force $lwDir | Out-Null
    # ask the running copy to quit (it stops its mpv); stop it if it doesn't
    if (Test-Path $lwExe) { Start-Process $lwExe '--quit' -Wait -ErrorAction SilentlyContinue }
    Get-OurLoopscape | Stop-Process -Force
    # the settings window too, or its exe can't be replaced (it saves as you go, so closing it loses nothing)
    @(Get-Process LoopscapeSettings -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session }) | ForEach-Object {
      $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(2000)) { Stop-Process -Id $_.Id -Force } }
    # this session's wallpaper mpv only (its pipe is loopscape-<session>, or loopscape before that was added)
    Get-CimInstance Win32_Process -Filter "Name='mpv.exe' AND SessionId=$session" | Where-Object { $_.CommandLine -like '*pipe\loopscape*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
    Start-Sleep -Milliseconds 500
    if ($staleLw) {
      Copy-Item (Join-Path $built 'Loopscape.exe') $lwExe -Force
      Copy-Item (Join-Path $built 'LoopscapeSettings.exe') (Join-Path (Split-Path $lwExe) 'LoopscapeSettings.exe') -Force
    }
    foreach ($f in $liveFiles) { New-Item -ItemType Directory -Force (Split-Path $f.Dst) | Out-Null; Copy-Item $f.Src $f.Dst -Force }
  }
}
# The Start menu, as the installer leaves it: one item, "Loopscape", which opens the window (and the window starts the
# wallpaper). Only the items the setup program made, which point at the installed programs.
$menu = [Environment]::GetFolderPath('Programs')
$menuItem = Join-Path $menu 'Loopscape.lnk'; $oldItem = Join-Path $menu 'Loopscape settings.lnk'
if ($lwExe -eq $installedLw -and (Test-Path $menuItem)) {
  $window = Join-Path (Split-Path $lwExe) 'LoopscapeSettings.exe'
  $shell = New-Object -ComObject WScript.Shell
  $link = $shell.CreateShortcut($menuItem)
  if ($link.TargetPath -eq $lwExe) {
    $changed.Add('Start menu: Loopscape opens the window')
    if (-not $DryRun) { $link.TargetPath = $window; $link.Description = 'Animated wallpapers, colors and widgets'; $link.Save() }
  }
  if ((Test-Path $oldItem) -and $shell.CreateShortcut($oldItem).TargetPath -eq $window) {
    $changed.Add('Start menu: removed Loopscape settings')
    if (-not $DryRun) { Remove-Item -LiteralPath $oldItem -Force }
  }
}
# The settings this version introduced, before the widgets are refreshed (Loopscape adds them at start too)
if (-not $DryRun -and (Test-Path $lwExe)) { Start-Process $lwExe '--merge-settings' -Wait }
if (-not $DryRun -and (Get-OurLoopscape).Count -eq 0) {
  # start it through Explorer, like at sign-in (a copy started by this shell could end up inside an app sandbox)
  & explorer.exe $lwExe
}

# ---- 4. refresh the widgets ----
if (-not $DryRun -and $changed.Count -gt 0 -and (Test-Path $rm)) {
  $rmIni = Join-Path $env:APPDATA 'Rainmeter\Rainmeter.ini'
  $rmText = if (Test-Path $rmIni) { [IO.File]::ReadAllText($rmIni) } else { '' }
  if ($newConfigs.Count -gt 0 -or $removedPanel) { & $rm !RefreshApp; Start-Sleep -Seconds 2 }   # (rescan the skin folders)
  foreach ($cfg in (Get-ChildItem $skinSrc -Directory | Where-Object Name -ne '@Resources' | ForEach-Object { "Loopscape\$($_.Name)" })) {
    # only configs that are open (refreshing a closed one is an error in Rainmeter's log)
    if ($rmText -match "(?ms)^\[$([regex]::Escape($cfg))\]\s*\r?\nActive=([1-9])") { & $rm !Refresh $cfg }
  }
}
if ($changed.Count -eq 0) { Say 'Everything is already up to date.' }
else { Say "Updated:"; $changed | ForEach-Object { "  $_" } }
