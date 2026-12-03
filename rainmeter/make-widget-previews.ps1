# Makes the pictures on the Settings panel's Widgets tab (Loopscape\@Resources\WidgetPreviews\<Widget>[-<view>].png)
# from the installed widgets, filled with the same sample data every time instead of what's on this computer: 12:00 on
# Thursday 31 December 2026, cloudy at 18 degrees, "Home Wi-Fi", and so on. Prints the PIC_GEOMETRY lines for
# Settings\settings.lua (where each widget window's top-left sits in its picture, before the picture is scaled to the
# card).
#
# For each widget: switches it on if it's off, swaps its data sources for sample ones (in the widget's own Lua
# scripts, so the widget lays the samples out itself), takes a picture of each view on black (PrintWindow), then puts
# the view back and refreshes the widget, which brings its real data back. Widgets that were off are switched off
# again, and widgets that were on are moved back if anything nudged them.
#
# The black background becomes transparency (the widgets are light text and lines, so a pixel's brightest channel
# is how much of the widget covers it), with the text's 1 px drop shadow added back, and the result is centred on a
# canvas shaped like the card's picture box (190:98, at least 380 x 196), then scaled to 190 x 98.
#
#   powershell -ExecutionPolicy Bypass -File rainmeter\make-widget-previews.ps1
param(
  [string]$Out = (Join-Path $PSScriptRoot 'Loopscape\@Resources\WidgetPreviews'),
  [string]$Work = (Join-Path $env:TEMP 'loopscape-previews'),
  [string[]]$Only = @()
)
$ErrorActionPreference = 'Stop'
$rm = 'C:\Program Files\Rainmeter\Rainmeter.exe'
$skins = "$env:USERPROFILE\Documents\Rainmeter\Skins\Loopscape"
New-Item -ItemType Directory -Force $Out, $Work | Out-Null

Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Runtime.InteropServices; using System.Text; using System.Drawing; using System.Drawing.Imaging;
public static class PreviewCap {
  public delegate bool EP(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EP f, IntPtr l);
  [DllImport("user32.dll")] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct RECT { public int L, T, R, B; }
  static IntPtr Find(string part) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => { var c = new StringBuilder(256); GetClassName(h, c, 256); var t = new StringBuilder(512); GetWindowText(h, t, 512);
      if (c.ToString() == "RainmeterMeterWindow" && t.ToString().EndsWith(part)) { found = h; return false; } return true; }, IntPtr.Zero);
    return found;
  }
  public static string Pos(string part) { IntPtr h = Find(part); if (h == IntPtr.Zero) return null; RECT r; GetWindowRect(h, out r); return r.L + "," + r.T; }
  public static string Shot(string part, string file) {
    IntPtr h = Find(part); if (h == IntPtr.Zero) return "not found";
    RECT r; GetWindowRect(h, out r); int w = r.R - r.L, ht = r.B - r.T;
    using (var bmp = new Bitmap(w, ht, PixelFormat.Format32bppArgb)) {
      using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
      bmp.Save(file, ImageFormat.Png);
    }
    return w + "x" + ht;
  }
  // black background -> transparency, plus the 1 px drop shadow (black at 170/255, down-right, like StringEffect=Shadow)
  public static Bitmap Matte(Bitmap src) {
    int w = src.Width, h = src.Height;
    var d = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var px = new byte[w * h * 4]; Marshal.Copy(d.Scan0, px, 0, px.Length); src.UnlockBits(d);
    var a = new double[w * h]; var fr = new double[w * h]; var fg = new double[w * h]; var fb = new double[w * h];
    for (int i = 0; i < w * h; i++) {
      double b = px[i*4], g = px[i*4+1], r = px[i*4+2], m = Math.Max(r, Math.Max(g, b));
      a[i] = m / 255.0;
      if (m > 0) { fr[i] = r * 255 / m; fg[i] = g * 255 / m; fb[i] = b * 255 / m; }
    }
    var o = new byte[w * h * 4];
    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
      int i = y * w + x;
      double sa = (x > 0 && y > 0) ? a[(y-1) * w + (x-1)] * 170.0 / 255.0 : 0, ta = a[i], oa = ta + sa * (1 - ta);
      if (oa <= 0) continue;
      o[i*4] = (byte)Math.Round(fb[i] * ta / oa); o[i*4+1] = (byte)Math.Round(fg[i] * ta / oa); o[i*4+2] = (byte)Math.Round(fr[i] * ta / oa);
      o[i*4+3] = (byte)Math.Round(oa * 255);
    }
    var res = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    var rd = res.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    Marshal.Copy(o, 0, rd.Scan0, o.Length); res.UnlockBits(rd);
    return res;
  }
  // the box around everything brighter than near-black: x, y, w, h (w = 0 when there's nothing)
  public static int[] Bounds(Bitmap b) {
    int w = b.Width, h = b.Height;
    var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var px = new byte[w * h * 4]; Marshal.Copy(d.Scan0, px, 0, px.Length); b.UnlockBits(d);
    int x0 = w, y0 = h, x1 = -1, y1 = -1;
    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
      int i = (y * w + x) * 4;
      if (px[i] + px[i+1] + px[i+2] > 60) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
    }
    return x1 < 0 ? new int[] { 0, 0, 0, 0 } : new int[] { x0, y0, x1 - x0 + 1, y1 - y0 + 1 };
  }
}
'@
[PreviewCap]::SetProcessDPIAware() | Out-Null   # window rects in real pixels, as Rainmeter's !Move takes them

function Send-Bang { & $rm @args; Start-Sleep -Milliseconds 150 }
# Lua for !CommandMeasure: written over several lines here, sent as one. No double quotes (they don't survive the
# command line), no # or square brackets (Rainmeter would read them as variables).
function Lua($text) { ($text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ }) -join ' ' }

$dot = [char]0xB7; $down = [char]0x2193; $up = [char]0x2191

# Lua prelude: the script's os.time() and os.date() see 12:00 on 31 December 2026 (local time); the rest of os is real
$fakeTime = Lua @'
local r = _G.os
T = r.time({ year = 2026, month = 12, day = 31, hour = 12, min = 0, sec = 0 })
os = setmetatable({ time = function(t) if t then return r.time(t) end return T end,
  date = function(f, t) return r.date(f, t or T) end }, { __index = r })
'@
# Lua: a stand-in for the measure the script reads its helper's output from (OUT, set before this). For scripts that
# keep that measure in a local, Initialize() runs again with SKIN:GetMeasure handing it over.
function Fake-Run($measure, [switch]$ViaInitialize) {
  $f = "F = { GetStringValue = function() return OUT end }"
  if (-not $ViaInitialize) { return "$f mRun = F" }
  return Lua @"
$f
local S = SKIN
SKIN = setmetatable({ GetMeasure = function(_, n) if n == '$measure' then return F end return S:GetMeasure(n) end },
  { __index = function(_, k) return function(_, ...) return S[k](S, ...) end end })
pcall(Initialize)
SKIN = S
"@
}

# Per widget: how many views, and what to do once it's on to fill it with the samples
$widgets = [ordered]@{
  Clock = @{ Views = 4; Fill = {
    param($c)
    # Time measures with a Format that has no % codes just show that text
    Send-Bang '!SetOption' 'MeasureTime24' 'Format' '12:00' $c
    Send-Bang '!SetOption' 'MeasureTime12' 'Format' '12:00' $c
    Send-Bang '!SetOption' 'MeasureAmPm' 'Format' 'PM' $c
    Send-Bang '!SetOption' 'MeasureDate' 'Format' 'Thu, 31 December' $c
    Send-Bang '!PauseMeasure' 'MeasureWeatherRun' $c
    $out = 'code=3\nisday=1\ntemp=18\ncity=Lisbon\nsource=city\nfc1=Fri|61|17|11\nfc2=Sat|2|19|12\nfc3=Sun|0|21|13'
    Send-Bang '!CommandMeasure' 'MeasureWeather' ("OUT = '$out' " + (Fake-Run) + ' Update()') $c
  } }
  WiFi = @{ Views = 3; Fill = {
    param($c)
    $out = ('State : connected|SSID : Home Wi-Fi|Band : 5 GHz|Channel : 36|Radio type : 802.11ax|' +
      'Authentication : WPA3-Personal|Receive rate (Mbps) : 1201|Transmit rate (Mbps) : 1201|Signal : 92%|Rssi : -48') -replace '\|', '\n'
    Send-Bang '!CommandMeasure' 'MeasureWifi' ("OUT = '\n$out' " + (Fake-Run) + ' Update()') $c
    foreach ($m in 'MeasureIP', 'MeasurePing', 'MeasureDown', 'MeasureUp') { Send-Bang '!PauseMeasure' $m $c }
    Send-Bang '!SetOption' 'MeterV6' 'Text' '192.168.1.20' $c
    # the Ghost_ copies size the pills and line up the Speeds view, so they get the same text
    foreach ($m in '', 'Ghost_') {
      Send-Bang '!SetOption' "${m}MeterV7" 'Text' '18 ms' $c
      Send-Bang '!SetOption' "${m}MeterTraffic" 'Text' "$down 2.4 MB/s" $c
      Send-Bang '!SetOption' "${m}MeterTrafficUp" 'Text' "$up 312 kB/s" $c
    }
  } }
  NowShowing = @{ Views = 2; Fill = {
    param($c)
    # nowshowing.lua reads Loopscape's wallstatus.txt: hand it a sample one
    $lua = Lua @'
local rio = _G.io
local TXT = 'style=nebula\nname=Nebula\nreason=Day rotation\nrotating=1\npaused=0\nstate=\nnextat=' .. (T + 1200)
io = setmetatable({ open = function(p, m) if p:find('wallstatus') then
  return { lines = function() return TXT:gmatch('%C+') end, close = function() end } end
  return rio.open(p, m) end }, { __index = rio })
Update()
'@
    Send-Bang '!CommandMeasure' 'MeasureNow' "$fakeTime $lua" $c
  } }
  SunMoon = @{ Views = 2; Fill = {
    param($c)
    $run = Fake-Run 'MeasureSunRun' -ViaInitialize
    Send-Bang '!CommandMeasure' 'MeasureSunMoon' "$fakeTime OUT = 'sunrise=07:55\nsunset=16:40\nsunrise2=07:55' $run Update()" $c
  } }
  Rain = @{ Views = 2; Fill = {
    param($c)
    $run = Fake-Run 'MeasureRainRun' -ViaInitialize
    $out = 'rain=2026-12-31T12:00|0,0,0.1,0.2,0.4,0.5,0.4,0.2,0.1,0,0,0,0,0,0,0\ncode=61\ntime=12:00'
    Send-Bang '!CommandMeasure' 'MeasureRain' "$fakeTime OUT = '$out' $run Update()" $c
  } }
  System = @{ Views = 2; Fill = {
    param($c)
    $bar = 'Rectangle (0.5*#Scale#),(0.5*#Scale#),(Max(#BarH#,#BarLen#*{0}/100)),#BarH#,(#BarH#/2) | Fill Color #ColorMain# | StrokeWidth 0'
    $i = 1
    foreach ($v in @(@(12, '12%'), @(41, '41%'), @(48, '256 GB free'))) {
      Send-Bang '!SetOption' "MeterB$i" 'Shape2' ($bar -f $v[0]) $c
      Send-Bang '!SetOption' "MeterV$i" 'Text' $v[1] $c
      $i++
    }
    Send-Bang '!SetOption' 'MeterLine' 'Text' "CPU 12%  $dot  RAM 41%  $dot  C: 256 GB free" $c
  } }
  Calendar = @{ Views = 2; Fill = {
    param($c)
    Send-Bang '!CommandMeasure' 'MeasureCalendar' "$fakeTime Update()" $c
  } }
}

# The view the widget is in: saved in its layout file (@Resources\Layout), else the default in its own ini
function Get-View($n) {
  foreach ($f in "$skins\@Resources\Layout\$n.inc", "$skins\$n\$n.ini") {
    if (-not (Test-Path -LiteralPath $f)) { continue }
    $l = Select-String -LiteralPath $f -Pattern '^View=(\d+)' | Select-Object -First 1
    if ($l) { return [int]$l.Matches[0].Groups[1].Value }
  }
  0
}
function Redraw-Widget($c) {
  Send-Bang '!UpdateMeasure' '*' $c; Send-Bang '!UpdateMeter' '*' $c; Send-Bang '!UpdateMeter' '*' $c; Send-Bang '!Redraw' $c
}

$names = @($widgets.Keys | Where-Object { $Only.Count -eq 0 -or $Only -contains $_ })
# Every widget's position, and its .ini (where snap.lua keeps the view, its spot and what it's stacked on): switching
# views can unstack a widget or nudge the others, so all of them are put back at the end
$pos = @{}; $saved = @{}
foreach ($n in $widgets.Keys) {
  $p = [PreviewCap]::Pos("\$n\$n.ini"); if ($p) { $pos[$n] = $p }
  $saved[$n] = [System.IO.File]::ReadAllBytes("$skins\$n\$n.ini")
}
$shots = @()
try {
  foreach ($n in $names) {
    $c = "Loopscape\$n"; $was = Get-View $n
    if (-not $pos[$n]) { Send-Bang '!ActivateConfig' $c "$n.ini"; Start-Sleep -Seconds 6 }
    try {
      & $widgets[$n].Fill $c
      Start-Sleep -Seconds 2
      for ($v = 0; $v -lt $widgets[$n].Views; $v++) {
        Send-Bang '!CommandMeasure' 'MeasureSnap' "SetView($v)" $c; Start-Sleep -Seconds 3
        Redraw-Widget $c; Start-Sleep -Seconds 2   # the panel takes its size from the text widths a tick later
        Redraw-Widget $c; Start-Sleep -Milliseconds 500
        $name = if ($v -eq 0) { $n } else { "$n-$v" }
        $got = [PreviewCap]::Shot("\$n\$n.ini", "$Work\$name.png")
        "$name : $got"
        if ($got -ne 'not found') { $shots += $name }
      }
    } finally {
      # even if something above failed: the widget's own view, and its real data back (or off again)
      Send-Bang '!CommandMeasure' 'MeasureSnap' "SetView($was)" $c; Start-Sleep -Seconds 2
      if ($pos[$n]) { Send-Bang '!Refresh' $c } else { Send-Bang '!DeactivateConfig' $c }
      Start-Sleep -Seconds 3
    }
  }
} finally {
  foreach ($n in $widgets.Keys) {
    $file = "$skins\$n\$n.ini"
    if ([Convert]::ToBase64String([System.IO.File]::ReadAllBytes($file)) -ne [Convert]::ToBase64String($saved[$n])) {
      [System.IO.File]::WriteAllBytes($file, $saved[$n])
      if ($pos[$n]) { Send-Bang '!Refresh' "Loopscape\$n" }
      "put back $n's settings"
    }
  }
  Start-Sleep -Seconds 3
  foreach ($n in $pos.Keys) {
    $now = [PreviewCap]::Pos("\$n\$n.ini")
    if ($now -and $now -ne $pos[$n]) { $x, $y = $pos[$n] -split ','; & $rm '!Move' $x $y "Loopscape\$n"; "moved $n back to $($pos[$n])" }
  }
}

# Pictures: trim, make see-through, centre on a 190:98 canvas, scale to the card's 190 x 98
Add-Type -AssemblyName System.Drawing
''
'PIC_GEOMETRY:'
foreach ($name in $shots) {
  $bmp = [System.Drawing.Bitmap]::FromFile("$Work\$name.png")
  $b = [PreviewCap]::Bounds($bmp)
  if ($b[2] -eq 0) { $bmp.Dispose(); "$name : empty picture, skipped"; continue }
  $m = 10
  $r = New-Object System.Drawing.Rectangle([math]::Max(0, $b[0] - $m), [math]::Max(0, $b[1] - $m), 0, 0)
  $r.Width = [math]::Min($bmp.Width, $b[0] + $b[2] + $m) - $r.X; $r.Height = [math]::Min($bmp.Height, $b[1] + $b[3] + $m) - $r.Y
  $crop = $bmp.Clone($r, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb); $bmp.Dispose()
  $keyed = [PreviewCap]::Matte($crop); $crop.Dispose()
  $cw = [math]::Max([math]::Max($keyed.Width, 380), [math]::Ceiling($keyed.Height * 190 / 98))
  $ch = [math]::Max($keyed.Height, [math]::Round($cw * 98 / 190))
  $ox = [int](($cw - $keyed.Width) / 2); $oy = [int](($ch - $keyed.Height) / 2)
  $small = New-Object System.Drawing.Bitmap(190, 98, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($small); $g.Clear([System.Drawing.Color]::Transparent)
  $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
  $g.DrawImage($keyed, [single]($ox * 190 / $cw), [single]($oy * 98 / $ch), [single]($keyed.Width * 190 / $cw), [single]($keyed.Height * 98 / $ch))
  $g.Dispose(); $keyed.Dispose()
  $small.Save("$Out\$name.png", [System.Drawing.Imaging.ImageFormat]::Png); $small.Dispose()
  $key = if ($name -match '-') { "['$name']" } else { $name }
  "  $key = { $($r.X - $ox), $($r.Y - $oy), $cw, $ch },"
}
