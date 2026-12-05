# Builds the live renderer experiment (Visual Studio's C++ compiler and the Windows SDK's fxc):
#   out\loopscape-live.exe           the renderer
#   out\loopscape-live-testhost.exe  a stand-in for the tray app's desktop window, for tests
# Shaders are compiled here, at build time, into headers, so users' PCs never compile shaders.
# The C runtime is linked in (/MT), so the exe needs nothing installed besides Windows.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$out = Join-Path $here 'out'
New-Item -ItemType Directory -Force $out | Out-Null

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with the C++ tools is needed' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$steps = @(
  'fxc /nologo /T vs_5_0 /E VS /O3 /Vn g_test_vs /Fh out\test_vs.h shaders\test.hlsl',
  'fxc /nologo /T ps_5_0 /E PS /O3 /Vn g_test_ps /Fh out\test_ps.h shaders\test.hlsl',
  'fxc /nologo /T ps_5_0 /E PS /O3 /Vn g_rain_ps /Fh out\rain_ps.h shaders\rain.hlsl',
  'cl /nologo /std:c++17 /O2 /MT /W4 /EHsc /DUNICODE /D_UNICODE main.cpp /Fo:out\ /Fe:out\loopscape-live.exe /link /SUBSYSTEM:WINDOWS user32.lib shell32.lib',
  'cl /nologo /std:c++17 /O2 /MT /W4 /EHsc /DUNICODE /D_UNICODE testhost.cpp /Fo:out\ /Fe:out\loopscape-live-testhost.exe /link /SUBSYSTEM:WINDOWS user32.lib shell32.lib'
)
$cmd = "`"$vcvars`" >nul && cd /d `"$here`" && " + ($steps -join ' && ')
cmd /c $cmd
if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
Get-ChildItem $out -Filter *.exe | ForEach-Object { '{0}  {1:N0} KB' -f $_.Name, ($_.Length / 1KB) }
