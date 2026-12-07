# Compiles the project's programs with the C# compiler that ships with Windows (.NET Framework 4.x).
# Used by sync.ps1 (development) and the release workflow; end users get these prebuilt in the installer.
#   .\build\build.ps1                 -> build\out\Loopscape.exe, LoopscapeSettings.exe, WeatherFetch.exe, WifiInfo.exe, Render.exe
#   .\build\build.ps1 -OutDir C:\x
param([string]$OutDir = (Join-Path $PSScriptRoot 'out'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "C# compiler not found: $csc" }
$icon = Join-Path $root 'rainmeter\Loopscape.ico'
New-Item -ItemType Directory -Force $OutDir | Out-Null

# name, source (a file, or a wildcard for a program made of several files), extra csc arguments
# (System.Web.Extensions: the JSON reader InstallerUpdate.cs uses for GitHub's answers; the resources are the
# settings templates DefaultSettings.cs adds new keys from, and the build ID)
# The build ID Loopscape.exe logs and shows in its update window (Updates.cs BuildId): the tag on a release build,
# otherwise git describe (the last v tag, the commits since it and the commit, "-dirty" with uncommitted changes)
$buildId = $null
if ($env:GITHUB_REF_TYPE -eq 'tag') { $buildId = $env:GITHUB_REF_NAME }
else { try { $buildId = git -C $root describe --tags --match 'v[0-9]*' --always --dirty 2>$null } catch { } }   # no git: 'unknown'
if (-not $buildId) { $buildId = 'unknown' }
$buildIdFile = Join-Path $OutDir 'BuildId.txt'
[IO.File]::WriteAllText($buildIdFile, $buildId.Trim(), (New-Object Text.UTF8Encoding $false))
$templates = @("/resource:$(Join-Path $root 'wallpaper\Loopscape.ini'),Loopscape.ini",
               "/resource:$(Join-Path $root 'rainmeter\Loopscape\@Resources\Settings.inc'),Settings.inc",
               "/resource:$buildIdFile,BuildId.txt")
$targets = @(
  @('Loopscape.exe',     'wallpaper\Loopscape\*.cs',     (@('/target:winexe', '/optimize+', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', "/win32icon:$icon") + $templates)),
  @('LoopscapeSettings.exe', 'wallpaper\Settings\*.cs', @('/target:winexe', '/optimize+', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', "/win32icon:$icon")),
  @('WeatherFetch.exe', 'rainmeter\WeatherFetch.cs',    @('/target:exe', '/r:System.Device.dll', '/r:System.Windows.Forms.dll', "/win32icon:$icon")),
  @('WifiInfo.exe',     'rainmeter\WifiInfo.cs',        @('/target:exe', "/win32icon:$icon")),
  @('Render.exe',       'wallpaper\styles\Render.cs',   @('/target:exe', '/optimize+'))
)
foreach ($t in $targets) {
  $out = Join-Path $OutDir $t[0]
  $extra = $t[2]
  $sources = @(Resolve-Path (Join-Path $root $t[1]) | ForEach-Object { $_.Path })
  & $csc /nologo @extra "/out:$out" @sources
  if ($LASTEXITCODE -ne 0) { throw "$($t[0]) failed to compile" }
}
"Built into $OutDir"
