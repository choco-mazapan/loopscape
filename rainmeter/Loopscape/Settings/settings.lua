-- Loopscape settings panel: eight tabs down a sidebar (Wallpaper, Colors, Rotation, Widgets, Config, Look, Profiles,
-- Credits). Widgets shows a card per widget to switch it on or off; Config holds the widgets' settings; Credits says
-- what Loopscape is built on and who took the photos that styles were made from. Shows the current value of each
-- preference and changes it on click. Preferences live in @Resources\Settings.inc (included by both widgets); changing one
-- rewrites that file and applies it to the running widgets.

-- Files shared with Loopscape.exe while it runs (what it plays, commands, colours) live in %LOCALAPPDATA%\Loopscape,
-- outside Documents, which OneDrive may sync. Loopscape.exe creates the folder.
local STATE = (os.getenv('LOCALAPPDATA') or ((os.getenv('USERPROFILE') or '') .. '\\AppData\\Local')) .. '\\Loopscape\\'

-- The widgets: config name (= folder = ini name), its Show<name> setting, and whether it's shown when Settings.inc
-- doesn't say (an older Settings.inc; the installer shows the first three then). In MeterWTile1..N order.
local WIDGET_TILES = {
  { 'Clock', '1' }, { 'WiFi', '1' }, { 'NowShowing', '1' }, { 'SunMoon', '0' }, { 'Rain', '0' }, { 'System', '0' },
  { 'Calendar', '0' },
}
local WIDGETS = {}
for i, w in ipairs(WIDGET_TILES) do WIDGETS[i] = 'Loopscape\\' .. w[1] end
local INC

-- Always animate: Settings.inc's WallAlwaysAnimate wins; while it's empty (a Settings.inc from before the panel had the
-- row), Loopscape uses alwaysAnimate= in %USERPROFILE%\Loopscape\Loopscape.ini, which the tray used to set
local function alwaysAnimateFromIni()
  local f = io.open((os.getenv('USERPROFILE') or '') .. '\\Loopscape\\Loopscape.ini', 'r')
  if not f then return '0' end
  local on = false
  for line in f:lines() do
    local v = line:match('^%s*alwaysAnimate%s*=%s*(%S*)')
    if v then v = v:lower(); on = v == 'true' or v == '1' or v == 'yes' end
  end
  f:close()
  return on and '1' or '0'
end

-- Each row: variable, meter that shows the value, list of { value, label }, value when Settings.inc doesn't have it
-- (a string, or a function that works it out). Optional fields:
--   anyOn = value   a two-option row whose stored value can also be one of several older ones: anything but the
--                   other option counts as this one (Text colour used to have six modes)
--   custom = fn     the value isn't in the list (a typed number): fn(value) gives its label
--   compound        the row sets more than one variable: read() gives the value to show, write(value) the
--                   { variable = value } to store
local ROWS = {
  { 'MatchWidths',   'MeterVal1', { { '1', 'On' }, { '0', 'Off' } } },
  -- read by snap.lua: whether a drop snaps, and how close to a target it has to land (SnapEnabled + SnapRadius)
  { 'SnapEnabled',   'MeterVal2', { { '0', 'Off' }, { '24', 'Within 24 px' }, { '48', 'Within 48 px' }, { '96', 'Within 96 px' } },
    custom = function(v) return 'Within ' .. v .. ' px' end,
    compound = {
      read = function()
        if SKIN:GetVariable('SnapEnabled', '1') == '0' then return '0' end
        local r = SKIN:GetVariable('SnapRadius', '')
        return r ~= '' and r or '48'
      end,
      write = function(v) if v == '0' then return { SnapEnabled = '0' } end; return { SnapEnabled = '1', SnapRadius = v } end,
    } },
  -- read by snap.lua: drops that land near no target move to a grid of this spacing (SnapGrid + SnapGridSize)
  { 'SnapGrid',      'MeterVal20', { { '0', 'Off' }, { '12', '12 px' }, { '24', '24 px' }, { '48', '48 px' } },
    custom = function(v) return v .. ' px' end,
    compound = {
      read = function()
        if SKIN:GetVariable('SnapGrid', '1') == '0' then return '0' end
        local g = SKIN:GetVariable('SnapGridSize', '')
        return g ~= '' and g or '24'
      end,
      write = function(v) if v == '0' then return { SnapGrid = '0' } end; return { SnapGrid = '1', SnapGridSize = v } end,
    } },
  -- read by snap.lua: how far the three bottom snap spots sit above the bottom of the screen. "Custom" opens the text
  -- box for any number of pixels.
  { 'SnapBottomMargin', 'MeterVal19', { { '76', 'Above taskbar (76 px)' }, { '28', 'Over taskbar (28 px)' },
                                        { '8', 'Screen edge (8 px)' }, { '#custom', 'Custom height...' } },
    custom = function(v) return v .. ' px' end },
  -- read by snap.lua: keep the top snap spots (and dragged widgets) below a bar along the top of the screen
  { 'TopBarBuffer',  'MeterVal29', { { '1', 'On' }, { '0', 'Off' } }, '0' },
  { 'WeatherUnit',   'MeterVal3', { { 'fahrenheit', '[\\x00B0]F' }, { 'celsius', '[\\x00B0]C' } } },
  { 'WeatherLocation', 'MeterVal21', { { 'city', 'City' }, { 'windows', 'Windows location' } } },
  { 'PanelAlpha',    'MeterVal4', { { '0', 'Off' }, { '110', 'Light' }, { '150', 'Medium' }, { '200', 'Dark' } } },
  { 'TextEffect',    'MeterVal8', { { 'Shadow', 'Shadow' }, { 'Border', 'Outline' }, { 'None', 'None' } } },
  { 'TextPills',     'MeterVal10', { { '1', 'On' }, { '0', 'Off' } } },
  -- read by the clock's weather.lua (Animate)
  { 'AnimateWeather', 'MeterVal28', { { '1', 'On' }, { '0', 'Off' } }, '0' },
  -- read by every widget through @Resources\Scale.inc: 0 = automatic (from the screen height), or a factor.
  -- Initialize adds the automatic size to the Auto label
  { 'WidgetScale',   'MeterVal27', { { '0', 'Auto' }, { '1', '100%' }, { '1.25', '125%' }, { '1.5', '150%' },
                                     { '1.75', '175%' }, { '2', '200%' }, { '2.5', '250%' } }, '0' },
  -- read by snap.lua in each widget (see BOOST there)
  { 'TextBoost',     'MeterVal18', { { '0', 'Off' }, { '1', '1 Soft shadow' }, { '2', '2 Drop shadow' }, { '3', '3 Halo' },
                                     { '4', '4 Outline + halo' }, { '5', '5 Bold + outline' }, { '6', '6 Maximum' } } },
  -- read by Loopscape (WidgetThemes). On is "smooth": white or dark text from the wallpaper around each widget, checked
  -- every second and faded between. The other modes Loopscape still understands (contrast, tinted, smoothtinted,
  -- perline) were either slower to react or gave less contrast, so the panel offers only this one.
  { 'TextColorMode', 'MeterVal9', { { 'smooth', 'On' }, { 'off', 'Off' } }, 'off', anyOn = 'smooth' },
  { 'ClockFormat',   'MeterVal7', { { '24', '24-hour' }, { '12', '12-hour' } } },
  -- the clock's date line: a Rainmeter Time measure Format (MeasureDate in Clock.ini)
  { 'DateFormat',    'MeterVal6', { { '%a, %#d %B', 'Wed, 25 November' }, { '%a, %m/%d/%y', 'MM/DD/YY' },
                                    { '%a, %d/%m/%y', 'DD/MM/YY' }, { '%a, %m/%d/%Y', 'MM/DD/YYYY' },
                                    { '%a, %d/%m/%Y', 'DD/MM/YYYY' } }, '%a, %#d %B' },
  -- read by snap.lua in each widget (moves them to the wallpaper style's recommended spot)
  { 'AutoPlace',     'MeterVal11', { { '1', 'On' }, { '0', 'Off' } } },
  -- Rotation tab: read by Loopscape straight from Settings.inc
  { 'WallRotateMinutes', 'MeterVal12', { { '15', '15 minutes' }, { '30', '30 minutes' }, { '60', '1 hour' },
                                         { '120', '2 hours' }, { '240', '4 hours' } } },
  { 'WallNight',     'MeterVal13', { { 'fixed', '19:00 [\\x2013] 07:00' }, { 'sun', 'Sunset to sunrise' } } },
  { 'WallWeather',   'MeterVal14', { { '1', 'On' }, { '0', 'Off' } } },
  { 'WallOnBattery', 'MeterVal15', { { 'pause', 'Pause' }, { 'play', 'Keep playing' }, { 'static', 'Still image' } } },
  { 'WallPauseCovered', 'MeterVal16', { { '1', 'On' }, { '0', 'Off' } } },
  -- also in the tray menu, which writes the same key
  { 'WallAlwaysAnimate', 'MeterVal5', { { '1', 'On' }, { '0', 'Off' } }, alwaysAnimateFromIni },
}

-- Rows that do nothing while another setting is in a certain state: drawn greyed out, with the hint saying why, and
-- clicks ignored. Row number n = its MeterLabelN / MeterHintN / MeterValN. The check gets the current value of a
-- variable (with the row's default applied).
local DIMMED = {
  { n = 20, why = 'Snapping is off',                when = function(get) return get('SnapEnabled') == '0' end },
  { n = 22, why = 'Not used with Windows location', when = function(get) return get('WeatherLocation') == 'windows' end },
  { n = 10, why = 'Off while Panel darkness is on', when = function(get) return get('PanelAlpha') ~= '0' end },
  { n = 9,  why = 'Off while Panel darkness is on', when = function(get) return get('PanelAlpha') ~= '0' end },
  { n = 8,  why = 'Not used while Text boost is on', when = function(get) return get('TextBoost') ~= '0' end },
  { n = 15, why = 'Always animate overrides it',    when = function(get) return get('WallAlwaysAnimate') == '1' end },
  { n = 16, why = 'Always animate overrides it',    when = function(get) return get('WallAlwaysAnimate') == '1' end },
}
local dimmed = {}   -- n -> true while greyed out
local HINTS = {}    -- the hints as Settings.ini has them, read in Initialize

-- Wallpaper tiles, in MeterTile1..N order (Settings.ini lays them out: rotate, then day grid, then night grid)
local TILES = { 'rotate',
  'spectrum', 'halftone', 'bluesky', 'pixelclouds', 'sunset', 'riso', 'dunes', 'lake', 'pastel', 'crt', 'shore', 'gradient',
  'nightclouds', 'aurora', 'nebula', 'moon', 'embers', 'deepsea', 'rain', 'bounce' }
local NAMES = { rotate = 'Rotate day/night',
  spectrum = 'Spectrum', halftone = 'Halftone', bluesky = 'Blue sky', pixelclouds = 'Pixel clouds', sunset = 'Sunset strata',
  riso = 'Riso waves', dunes = 'Dunes', lake = 'Lake', pastel = 'Pastel aurora', crt = 'CRT test card', shore = 'Shore', gradient = 'Gradient',
  nightclouds = 'Night clouds', aurora = 'Aurora', nebula = 'Nebula', moon = 'Halftone moon', embers = 'Embers',
  deepsea = 'Deep sea', rain = 'Rainy window', bounce = 'Bouncing logo', loop = 'Gradient' }

local TABS = { 'Wallpaper', 'Colors', 'Rotation', 'Widgets', 'Config', 'Look', 'Profiles', 'Credits' }
local STYLES_DIR = (os.getenv('USERPROFILE') or '') .. '\\Loopscape\\styles\\'

local function excluded()
  local set = {}
  for s in (SKIN:GetVariable('WallExclude', '')):gmatch('[^,%s]+') do set[s:lower()] = true end
  return set
end

local function row(var) for _, r in ipairs(ROWS) do if r[1] == var then return r end end end

-- A setting's value, with the row's default when Settings.inc doesn't have it, and older values folded into anyOn
local function current(var)
  local r = row(var)
  if r and r.compound then return r.compound.read() end
  local v = SKIN:GetVariable(var, '')
  if v == '' and r and r[4] then
    if type(r[4]) == 'function' then v = r[4]() else v = r[4] end
  end
  if r and r.anyOn and v ~= '' and v ~= r[3][2][1] then return r.anyOn end
  return v
end

local function label(r, value)
  for _, opt in ipairs(r[3]) do if opt[1] == value then return opt[2] end end
  if r.custom and value ~= '' then return r.custom(value) end
  return value
end

local function isDimmed(meter)
  local n = tonumber((meter or ''):match('(%d+)$'))
  return n ~= nil and dimmed[n] == true
end

-- Grey out (or restore) the rows in DIMMED. Colours are the panel's own, from its variables.
local function showDimmed()
  local main, sub, pill = SKIN:GetVariable('ColorMain'), SKIN:GetVariable('ColorSub'), SKIN:GetVariable('ColorPill')
  for _, d in ipairs(DIMMED) do
    local on = d.when(current) and true or false
    dimmed[d.n] = on
    local val = 'MeterVal' .. d.n
    SKIN:Bang('!SetOption', 'MeterLabel' .. d.n, 'FontColor', on and '255,255,255,95' or main)
    -- the hint says why the row is off, so it keeps the hint colour; only the label and the button are faded
    SKIN:Bang('!SetOption', 'MeterHint' .. d.n, 'FontColor', sub)
    SKIN:Bang('!SetOption', 'MeterHint' .. d.n, 'Text', on and d.why or (HINTS[d.n] or ''))
    SKIN:Bang('!SetOption', val, 'FontColor', on and '255,255,255,80' or main)
    SKIN:Bang('!SetOption', val, 'SolidColor', on and '255,255,255,10' or pill)
    -- no hover light on a button that does nothing
    SKIN:Bang('!SetOption', val, 'MouseOverAction', on and '' or
      ('[!SetOption ' .. val .. ' SolidColor #ColorPillHover#][!UpdateMeter ' .. val .. '][!Redraw]'))
    SKIN:Bang('!SetOption', val, 'MouseLeaveAction', on and '' or
      ('[!SetOption ' .. val .. ' SolidColor #ColorPill#][!UpdateMeter ' .. val .. '][!Redraw]'))
  end
end

local showProfiles   -- defined with the profiles, below
local showBacks      -- defined with "Playing now", below
local drawFocus, clearFocus   -- defined with the keyboard, at the end
local showColors, refreshColors   -- defined with the Colors tab, below

-- The fixed night hours (darkFrom / darkTo in Loopscape.ini), written the way the clock is: 19:00 - 07:00, or
-- 7:00 PM - 7:00 AM with the 12-hour clock
local function nightHours()
  local hours = { darkFrom = { 19, 0 }, darkTo = { 7, 0 } }
  local f = io.open((os.getenv('USERPROFILE') or '') .. '\Loopscape\Loopscape.ini', 'r')
  if f then
    for line in f:lines() do
      local k, h, m = line:match('^%s*(dark%a+)%s*=%s*(%d+):(%d+)')
      h, m = tonumber(h), tonumber(m)
      if k and hours[k] and h < 24 and m < 60 then hours[k] = { h, m } end
    end
    f:close()
  end
  local twelve = current('ClockFormat') == '12'
  local function at(t)
    if not twelve then return string.format('%02d:%02d', t[1], t[2]) end
    return string.format('%d:%02d %s', t[1] % 12 == 0 and 12 or t[1] % 12, t[2], t[1] < 12 and 'AM' or 'PM')
  end
  return at(hours.darkFrom) .. ' [\x2013] ' .. at(hours.darkTo)
end

local function show()
  row('WallNight')[3][1][2] = nightHours()
  for _, r in ipairs(ROWS) do
    -- a row with more than two options opens a list (Next), and its button says so with a down arrow
    SKIN:Bang('!SetOption', r[2], 'Text', label(r, current(r[1])) .. (#r[3] > 2 and '  [\\x2193]' or ''))
  end
  local city = SKIN:GetVariable('WeatherCity', '')
  SKIN:Bang('!SetOption', 'MeterVal22', 'Text', city ~= '' and city or 'Type a city')
  showDimmed()
  -- with no city yet, the text box shows its prompt in the hint colour, as text boxes do, so it doesn't read as a value
  if city == '' and not dimmed[22] then SKIN:Bang('!SetOption', 'MeterVal22', 'FontColor', SKIN:GetVariable('ColorSub')) end
  showProfiles()
  local cur = SKIN:GetVariable('WallpaperMode', '')
  local ex = excluded()
  for i, id in ipairs(TILES) do
    SKIN:Bang('!SetVariable', 'TileBase' .. i, SKIN:GetVariable(id == cur and 'ColorSel' or 'ColorPill'))
    -- styles left out of the rotation: dimmed and struck through
    SKIN:Bang('!SetVariable', 'TileFont' .. i, ex[id] and '255,255,255,85' or '255,255,255,255')
    SKIN:Bang('!SetOption', 'MeterTile' .. i, 'InlineSetting', ex[id] and 'Strikethrough' or '')
  end
  -- widget cards: lit, with the picture at full strength, while the widget is on screen
  for i, w in ipairs(WIDGET_TILES) do
    local on = SKIN:GetVariable('Show' .. w[1], w[2]) ~= '0'
    SKIN:Bang('!SetVariable', 'WTileBase' .. i, SKIN:GetVariable(on and 'ColorSel' or 'ColorPill'))
    SKIN:Bang('!SetVariable', 'WTileFont' .. i, SKIN:GetVariable(on and 'ColorMain' or 'ColorSub'))
    SKIN:Bang('!SetVariable', 'WPicAlpha' .. i, on and 255 or 90)
    SKIN:Bang('!SetOption', 'MeterWState' .. i, 'Text', on and 'On' or 'Off')
  end
  showBacks(true)
  SKIN:Bang('!UpdateMeter', '*')
  if drawFocus then drawFocus() end   -- a new value can change its button's width, or dim the focused row
  SKIN:Bang('!Redraw')
end

-- ---------- "Playing now" (Loopscape writes %LOCALAPPDATA%\Loopscape\wallstatus.txt) and tile previews ----------
local hovered = 0
local lastStatus = nil

local function readStatus()
  local f = io.open(STATE .. 'wallstatus.txt', 'r')
  if not f then return {} end
  local t = {}
  for line in f:lines() do local k, v = line:match('^(%w+)=(.*)$'); if k then t[k] = v end end
  f:close()
  return t
end

local function setText(m, text) SKIN:Bang('!SetOption', m, 'Text', text) end
-- The styles' first frames are styles\<style>.png. The Gradient (loop.mp4) has none, so the skin ships its own picture.
local colorStill   -- set in the Colors section: the still of a style in its chosen colours, or nil
local function stillOf(id)
  if id == 'gradient' or id == 'loop' then return SKIN:GetVariable('@') .. 'gradient.png' end
  local c = colorStill and colorStill(id)
  if c then return c end
  if id and id ~= '' then return STYLES_DIR .. id .. '.png' end
  return ''
end
local function preview(id)
  SKIN:Bang('!SetOption', 'MeterPreview', 'ImageName', stillOf(id))
end

-- ---------- Widgets tab: each card shows its widget in the view it's in, on the part of the wallpaper it's on ----------
-- The pictures: WidgetPreviews\<name>.png for the full view (View=0), <name>-<n>.png for view n. Screenshots of the
-- widgets, trimmed, centred on a transparent canvas and saved shrunk to the card's picture box (190 x 98: Rainmeter then
-- draws them without scaling, which measurably costs less CPU). Per picture: where the widget window's top-left is on
-- the canvas, and the canvas's size, in screen pixels (before shrinking). rainmeter\make-widget-previews.ps1 makes the
-- pictures, filled with sample data (12:00 on 31 December 2026, ...), and prints these lines.
local PIC_GEOMETRY = {
  Clock = { -21, 21, 431, 222 }, ['Clock-1'] = { 7, 7, 380, 196 }, ['Clock-2'] = { -58, 7, 380, 196 },
  ['Clock-3'] = { -58, -34, 380, 196 },
  WiFi = { -61, 11, 532, 274 }, ['WiFi-1'] = { -77, -57, 380, 196 }, ['WiFi-2'] = { -32, -71, 380, 196 },
  NowShowing = { -97, -51, 380, 196 }, ['NowShowing-1'] = { -62, -56, 380, 196 },
  SunMoon = { -20, -14, 380, 196 }, ['SunMoon-1'] = { -42, -56, 380, 196 },
  Rain = { -64, -24, 380, 196 }, ['Rain-1'] = { -83, -56, 380, 196 },
  System = { -39, -42, 380, 196 }, ['System-1'] = { -36, -73, 380, 196 },
  Calendar = { -67, 2, 380, 196 }, ['Calendar-1'] = { -74, -58, 380, 196 },
}

-- What the running widgets last told us (snap.lua TellPanel): { x, y, view } by widget name
local live = {}
local liveChanged = false
function WidgetAt(name, x, y, view)
  local o = live[name]
  x, y, view = tonumber(x) or 0, tonumber(y) or 0, tonumber(view) or 0
  if o and o[1] == x and o[2] == y and o[3] == view then return end
  live[name] = { x, y, view }
  liveChanged = true
end

-- Ask the widgets that are running (Rainmeter.ini Active, read by widgetPositions; a bang to one that isn't only adds a
-- warning to Rainmeter's log) where they are and which view they show. They answer through WidgetAt.
local active = {}
local askTick = 0
local function askWidgets()
  for _, w in ipairs(WIDGET_TILES) do
    if active[w[1]:lower()] and SKIN:GetVariable('Show' .. w[1], w[2]) ~= '0' then
      SKIN:Bang('!CommandMeasure', 'MeasureSnap', 'TellPanel()', 'Loopscape\\' .. w[1])
    end
  end
end

-- A widget's saved view (View= in its own .ini), for a widget that is off
local function savedView(name)
  local f = io.open(SKIN:GetVariable('SKINSPATH', '') .. 'Loopscape\\' .. name .. '\\' .. name .. '.ini', 'r')
  if not f then return 0 end
  local v = 0
  for line in f:lines() do
    local n = line:match('^%s*View%s*=%s*(%d+)')
    if n then v = tonumber(n); break end
  end
  f:close()
  return v
end
local saved = {}

-- A PNG's width and height, from its header (nil if it isn't a readable PNG)
local function pngSize(path)
  local f = path ~= '' and io.open(path, 'rb')
  if not f then return nil end
  local h = f:read(24) or ''
  f:close()
  if #h < 24 or h:sub(2, 4) ~= 'PNG' then return nil end
  local function u32(i) local a, b, c, d = h:byte(i, i + 3); return ((a * 256 + b) * 256 + c) * 256 + d end
  return u32(17), u32(21)
end

-- Each widget's saved position (Rainmeter.ini WindowX / WindowY of [Loopscape\<name>]), for a widget that is off: one
-- that is on says where it really is (the widgets move each other when they stack, which Rainmeter doesn't save). Also
-- notes which widgets are running (Active) in `active`. Rainmeter writes the file in UTF-16: dropping the zero bytes
-- leaves the section names and keys readable. A percentage is of the screen; other suffixes (R, B: from the right or
-- bottom of something) aren't worked out, so those widgets get a nearby slice.
local function widgetPositions(sw, sh)
  local pos, sec = {}, nil
  local f = io.open(SKIN:GetVariable('SETTINGSPATH', '') .. 'Rainmeter.ini', 'rb')
  if not f then return pos end
  local text = (f:read('*a') or ''):gsub('%z', ''):gsub('^\255\254', '')
  f:close()
  active = {}
  for line in text:gmatch('[^\r\n]+') do
    local s = line:match('^%[(.-)%]%s*$')
    if s then sec = s:lower()
    elseif sec then
      local a = line:match('^Active%s*=%s*(%d+)')
      local short = sec:match('^loopscape\\(.+)$')
      if a and short then active[short] = a ~= '0' end
      local k, n, pct = line:match('^Window([XY])%s*=%s*(%-?[%d%.]+)(%%?)')
      if k then
        n = tonumber(n) or 0
        if pct ~= '' then n = n * (k == 'X' and sw or sh) / 100 end
        pos[sec] = pos[sec] or {}
        pos[sec][k] = n
      end
    end
  end
  return pos
end

local lastBacks = nil
-- Show each card's widget in its current view (MeterWPic), on its slice of the current style's still (MeterWBack):
-- what the wallpaper looks like around the widget. A widget that is on says where it is (askWidgets); one that is off
-- is placed where Rainmeter.ini last saved it. With nothing playing (or no still) the cards stay black. `force`: ask
-- the widgets and read the files again, and redraw even if nothing seems to have changed (show and ShowTab redraw
-- everything themselves afterwards).
local pos = {}
showBacks = function(force)
  local sw = tonumber(SKIN:GetVariable('SCREENAREAWIDTH', '1920')) or 1920
  local sh = tonumber(SKIN:GetVariable('SCREENAREAHEIGHT', '1080')) or 1080
  if force then
    pos = widgetPositions(sw, sh)
    saved = {}
    for _, w in ipairs(WIDGET_TILES) do saved[w[1]] = savedView(w[1]) end
    askWidgets()   -- Rainmeter usually runs the answers right away; if not, the next Update picks them up
  end
  -- by picture, not style name: a new colour for the playing style changes the picture too
  local png = stillOf(readStatus().style or '')
  if png == lastBacks and not liveChanged and not force then return end
  lastBacks, liveChanged = png, false
  local iw, ih = pngSize(png)
  local dir = SKIN:GetVariable('@', '') .. 'WidgetPreviews\\'
  for i, w in ipairs(WIDGET_TILES) do
    local l = live[w[1]]
    local view = l and l[3] or saved[w[1]] or 0
    local pic = view > 0 and (w[1] .. '-' .. view) or w[1]
    if not PIC_GEOMETRY[pic] then pic = w[1] end   -- a view with no picture: the full one
    SKIN:Bang('!SetOption', 'MeterWPic' .. i, 'ImageName', dir .. pic .. '.png')
    local name, crop = '', ''
    local g = PIC_GEOMETRY[pic]
    local p = pos[('Loopscape\\' .. w[1]):lower()] or {}
    local wx, wy = l and l[1] or p.X or 0, l and l[2] or p.Y or 0
    if iw and sw > 0 and sh > 0 then
      -- the wallpaper fills the screen (cropped to its shape): screen pixel -> still pixel
      local s = math.max(iw / sw, ih / sh)
      local ox, oy = (iw - sw * s) / 2, (ih - sh * s) / 2
      local cw, ch = math.min(iw, g[3] * s), math.min(ih, g[4] * s)
      local x = ox + (wx + g[1]) * s
      local y = oy + (wy + g[2]) * s
      x = math.max(0, math.min(iw - cw, x)); y = math.max(0, math.min(ih - ch, y))
      name = png
      crop = string.format('%d,%d,%d,%d', math.floor(x), math.floor(y), math.floor(cw), math.floor(ch))
    end
    SKIN:Bang('!SetOption', 'MeterWBack' .. i, 'ImageName', name)
    SKIN:Bang('!SetOption', 'MeterWBack' .. i, 'ImageCrop', crop)
    if not force then SKIN:Bang('!UpdateMeter', 'MeterWBack' .. i); SKIN:Bang('!UpdateMeter', 'MeterWPic' .. i) end
  end
  if not force then SKIN:Bang('!Redraw') end
end

-- Every few seconds on the Widgets tab: which widgets run now (one may have been closed or opened from elsewhere), and
-- where those are
local function askAgain()
  pos = widgetPositions(tonumber(SKIN:GetVariable('SCREENAREAWIDTH', '1920')) or 1920,
    tonumber(SKIN:GetVariable('SCREENAREAHEIGHT', '1080')) or 1080)
  askWidgets()
end

local function showNow(force)
  if hovered ~= 0 then return end
  local s = readStatus()
  local key = (s.style or '') .. '|' .. (s.reason or '') .. '|' .. (s.next or '') .. '|' .. (s.state or '')
  if key == lastStatus and not force then return end
  lastStatus = key
  setText('MeterNowHead', 'PLAYING NOW')
  setText('MeterNowName', NAMES[s.style or ''] or (s.style ~= '' and s.style) or 'Nothing playing')
  -- the lines under the name, packed together so a missing one leaves no gap. "One style" isn't shown: the
  -- highlighted tile already says the rotation is off.
  local lines = {}
  local reason = s.reason or ''
  if reason ~= '' and reason:lower() ~= 'one style' then lines[#lines + 1] = reason end
  if s.next and s.next ~= '' then lines[#lines + 1] = 'Next change ' .. s.next end
  local state = s.state or ''
  if state ~= '' then lines[#lines + 1] = state:sub(1, 1):upper() .. state:sub(2) end
  setText('MeterNowReason', lines[1] or '')
  setText('MeterNowNext', lines[2] or '')
  setText('MeterNowState', lines[3] or '')
  preview(s.style)
  for _, m in ipairs({ 'MeterNowHead', 'MeterNowName', 'MeterNowReason', 'MeterNowNext', 'MeterNowState', 'MeterPreview' }) do
    SKIN:Bang('!UpdateMeter', m)
  end
  SKIN:Bang('!Redraw')
end

-- Hovering a tile previews it in the "Playing now" box; leaving it goes back to what's playing
function Hover(i)
  i = tonumber(i) or 0
  hovered = i
  if i == 0 then showNow(true); return end
  local id = TILES[i]
  local ex = excluded()
  setText('MeterNowHead', 'PREVIEW')
  setText('MeterNowName', NAMES[id] or id)
  if id == 'rotate' then
    setText('MeterNowReason', 'Day styles by day, night ones after dark')
    setText('MeterNowNext', 'Timing: see the Rotation tab')
    setText('MeterNowState', '')
    preview(readStatus().style)
  else
    setText('MeterNowReason', ex[id] and 'Skipped in the rotation' or 'In the rotation')
    setText('MeterNowNext', 'Click to play it')
    setText('MeterNowState', 'Right-click to ' .. (ex[id] and 'put it back' or 'skip it'))
    preview(id)
  end
  for _, m in ipairs({ 'MeterNowHead', 'MeterNowName', 'MeterNowReason', 'MeterNowNext', 'MeterNowState', 'MeterPreview' }) do
    SKIN:Bang('!UpdateMeter', m)
  end
  SKIN:Bang('!Redraw')
end

-- ---------- dropdown (settings with more than two options) ----------
local DD_MAX = 8
local ddKey = nil    -- what the open list belongs to (a row's variable, or 'profileN')
local ddPick = nil   -- function(i) run when item i is picked
local ddCount = 0    -- how many items the open list shows
local ddSel = 0      -- the lit item: the current value when it opens, then moved by the arrow keys (0: none)
local ddAlt = nil    -- function(i) run when item i is right-clicked, or nil
local pickerChip = nil   -- Colors tab: the chip the colour picker is open for, or nil when it is closed

-- A list or the colour picker is open. Rainmeter still sends mouse-over to meters under them, so the Colors tab's
-- tiles check this and don't light, preview or pick through a popup.
local function popupOpen() return ddKey ~= nil or pickerChip ~= nil end

-- Note: the value buttons have no tooltips on purpose. Rainmeter shows a meter's tooltip even under the dropdown,
-- and changing ToolTipText at runtime leaves orphaned tooltip windows on screen.
function CloseDropdown()
  ddKey, ddPick, ddCount, ddSel, ddAlt = nil, nil, 0, 0, nil
  SKIN:Bang('!HideMeterGroup', 'Dropdown')
  SKIN:Bang('!Redraw')
end

function ShowTab(name)
  if ddKey then CloseDropdown() end
  if PickerClose then PickerClose() end
  if clearFocus then clearFocus() end
  for i, t in ipairs(TABS) do
    local on = (t == name)
    SKIN:Bang(on and '!ShowMeterGroup' or '!HideMeterGroup', 'Tab' .. t)
    SKIN:Bang('!SetVariable', 'TabBase' .. i, SKIN:GetVariable(on and 'ColorSel' or 'ColorPill'))
    SKIN:Bang('!SetVariable', 'TabFont' .. i, SKIN:GetVariable(on and 'ColorMain' or 'ColorSub'))
  end
  SKIN:Bang('!SetVariable', 'Tab', name)
  -- reopen on the same tab next time (the panel's layout file, which updates leave alone)
  SKIN:Bang('!WriteKeyValue', 'Variables', 'Tab', name, SKIN:GetVariable('LayoutFile', SKIN:GetVariable('@') .. 'Layout\\Settings.inc'))
  if name == 'Widgets' then showBacks(true) end   -- the widgets may have moved since
  SKIN:Bang('!UpdateMeter', '*')
  SKIN:Bang('!Redraw')
  ResetScroll()   -- a new tab starts at its top
  if name == 'Colors' then showColors() end   -- after the group is shown: it hides the unused colour tiles again
  if name == 'Credits' then showCredits() end
end

-- ---------- Credits tab ----------
-- styles\credits.txt has a "name<TAB>credit" line per style made from someone's photo (make_style.py --credit). Only
-- styles still in the folder are listed: "postcard-fog" shows as "Postcard fog", its credit indented under it (the
-- meter's InlinePattern greys the indented lines).
local function exists(p) local f = io.open(p, 'rb'); if f then f:close(); return true end; return false end

-- credits.txt is UTF-8 but Rainmeter hands Lua's text to meters as ANSI, so letters outside ASCII (an accented
-- name) go over as Rainmeter character references, [\xHHHH]
local function rmText(s)
  return (s:gsub('[\192-\247][\128-\191]*', function(c)
    local b, n = c:byte(1), #c
    local cp, want
    if b >= 240 then cp, want = b - 240, 4 elseif b >= 224 then cp, want = b - 224, 3 else cp, want = b - 192, 2 end
    if n ~= want then return '?' end
    for k = 2, n do cp = cp * 64 + (c:byte(k) - 128) end
    if cp > 0xFFFF then return '?' end    -- outside what [\xHHHH] can say
    return string.format('[\\x%04X]', cp)
  end):gsub('[\128-\255]', '?'))
end

function creditsText()
  local list = {}
  local f = io.open(STYLES_DIR .. 'credits.txt', 'r')
  if f then
    for line in f:lines() do
      local name, credit = line:gsub('^\239\187\191', ''):match('^([^\t]+)\t(.-)%s*$')
      if name and credit ~= '' and exists(STYLES_DIR .. name .. '.mp4') then
        local shown = name:gsub('[-_]+', ' '):gsub('^%l', string.upper)
        -- one line: the name, then (three spaces, which the skin shows smaller and grey) who took the photo; the
        -- heading already says these are photos, so a leading "Photo:" is dropped
        credit = credit:gsub('^[Pp]hoto%s*:%s*', '')
        list[#list + 1] = shown .. '   ' .. rmText(credit)
      end
    end
    f:close()
  end
  if #list == 0 then return 'None yet. A style you make from a photo lists its photographer here.' end
  return table.concat(list, '#CRLF#')
end

function showCredits()
  SKIN:Bang('!SetOption', 'MeterCreditsPhotos', 'Text', creditsText())
  SKIN:Bang('!UpdateMeter', 'MeterCreditsPhotos'); SKIN:Bang('!UpdateMeter', 'MeterCreditsOwn')
  SKIN:Bang('!Redraw')
  ResetScroll()   -- the list may be taller than the panel
end

-- Third-party notices: the copy installed beside Loopscape.exe, or the one on GitHub
function OpenNotices()
  local la = os.getenv('LOCALAPPDATA') or ''
  for _, p in ipairs({ la .. '\\Programs\\Loopscape\\THIRD-PARTY-NOTICES.txt',
                       (os.getenv('ProgramFiles') or '') .. '\\Loopscape\\THIRD-PARTY-NOTICES.txt' }) do
    if exists(p) then SKIN:Bang('["' .. p .. '"]'); return end
  end
  SKIN:Bang('["https://github.com/choco-mazapan/loopscape/blob/main/THIRD-PARTY-NOTICES.txt"]')
end

-- ---------- Update Loopscape row (Look tab): what the last check found, from %LOCALAPPDATA%\Loopscape\updatestatus.txt ----------
-- Update Loopscape writes it for a copy installed with the setup program (Loopscape.exe's InstallerUpdate.cs);
-- nothing checks GitHub in the background.
local lastUpdateText = nil

local function readUpdateStatus()
  local f = io.open(STATE .. 'updatestatus.txt', 'r')
  if not f then return nil end
  local st = {}
  for line in f:lines() do
    local k, v = line:match('^([%w]+)=(.*)$')
    if k then st[k] = v:gsub('%s+$', '') end
  end
  f:close()
  return st
end

-- "today", "yesterday" or "26 Nov" for the checked= time ("2026-11-26 17:20")
local function checkedDay(stamp)
  local y, m, d = (stamp or ''):match('^(%d+)-(%d+)-(%d+)')
  if not y then return nil end
  local t = os.time({ year = tonumber(y), month = tonumber(m), day = tonumber(d), hour = 12 })
  local today = os.date('*t')
  local days = math.floor((os.time({ year = today.year, month = today.month, day = today.day, hour = 12 }) - t) / 86400 + 0.5)
  if days == 0 then return 'today' elseif days == 1 then return 'yesterday' end
  return tostring(tonumber(d)) .. ' ' .. os.date('%b', t)
end

local function showUpdate(force)
  local st = readUpdateStatus() or {}
  local label, hint, button = 'Update Loopscape', 'Get the latest version from GitHub', 'Update  [\\x203A]'
  local day = checkedDay(st.checked)
  if st.state == 'uptodate' and (st.version or '') ~= '' then
    label = 'Loopscape is up to date'
    hint = 'Version ' .. st.version .. (day and (', checked ' .. day) or '')
    button = 'Check again  [\\x203A]'
  elseif st.state == 'available' and (st.latest or '') ~= '' then
    hint = 'Version ' .. st.latest .. ' is available' .. (day and (', checked ' .. day) or '')
  end
  local key = label .. '|' .. hint .. '|' .. button
  if key == lastUpdateText and not force then return end
  lastUpdateText = key
  SKIN:Bang('!SetOption', 'MeterLabel23', 'Text', label)
  SKIN:Bang('!SetOption', 'MeterHint23', 'Text', hint)
  SKIN:Bang('!SetOption', 'MeterVal23', 'Text', button)
  if not force then
    SKIN:Bang('!UpdateMeter', 'MeterLabel23'); SKIN:Bang('!UpdateMeter', 'MeterHint23'); SKIN:Bang('!UpdateMeter', 'MeterVal23')
    SKIN:Bang('!Redraw')
  end
end

-- The size Auto picks on this screen, worked out as Scale.inc does: the screen height over 1080, in steps of 0.25
-- from 1 to 3 (1440p 125%, 4K 200%)
local function autoScale()
  local h = tonumber(SKIN:GetVariable('SCREENAREAHEIGHT', '1080')) or 1080
  local f = math.floor(h * 4 / 1080 + 0.5) / 4
  return math.max(1, math.min(3, f))
end

-- Rainmeter keeps skin windows off the taskbar and has no window position for a panel that opens in front but can be
-- covered. Loopscape does both (wallpaper\Loopscape\SettingsTaskbar.cs) when asked through wallcmd.txt: on every load,
-- since a refresh undoes it, and by the widgets' and tray's Settings... after they bring the open panel back
-- (OpenSettings in Snap.inc).
function AskLoopscape()
  local f = io.open(STATE .. 'wallcmd.txt', 'a')
  if f then f:write('settings\n'); f:close() end
end

function Initialize()
  INC = SKIN:GetVariable('@') .. 'Settings.inc'
  AskLoopscape()
  row('WidgetScale')[3][1][2] = 'Auto (' .. math.floor(autoScale() * 100 + 0.5) .. '%)'
  for _, d in ipairs(DIMMED) do
    local m = SKIN:GetMeter('MeterHint' .. d.n)
    HINTS[d.n] = m and m:GetOption('Text') or ''
  end
  local tab = SKIN:GetVariable('Tab', 'Wallpaper')
  local known = false
  for _, t in ipairs(TABS) do if t == tab then known = true end end
  show()
  showUpdate(true)   -- before ShowTab, which updates and redraws every meter
  ShowTab(known and tab or 'Wallpaper')
  showNow(true)
end

function Update()
  local tab = SKIN:GetVariable('Tab', '')
  if tab == 'Wallpaper' then showNow(false)
  -- the cards follow the style as it changes, and every few seconds ask the widgets again: one may have moved or
  -- switched views (answers that change something are drawn on the next second)
  elseif tab == 'Widgets' then
    askTick = askTick + 1
    if askTick >= 3 then askTick = 0; askAgain() end
    showBacks(false)
  elseif tab == 'Colors' then refreshColors()
  -- the update window may finish while the panel is open: a small file, read once a second only on this tab
  elseif tab == 'Look' then showUpdate(false) end
  return 0
end

-- Apply a changed setting to the running widgets without refreshing them (a refresh reloads everything:
-- the weather re-fetches, the Wi-Fi details reset and the widgets flicker). Settings.inc is still updated,
-- so the value also holds after the next refresh/restart.
local CLOCK = 'Loopscape\\Clock'

-- Widgets that are switched on (Rainmeter.ini Active=<n>, 0 = off). Bangs to a widget that is off only add
-- warnings to Rainmeter's log. If Rainmeter.ini can't be read, every widget counts as on.
-- (Rainmeter writes the file in UTF-16: dropping the zero bytes leaves the ASCII section names and keys readable.)
local function running()
  local f = io.open(SKIN:GetVariable('SETTINGSPATH', '') .. 'Rainmeter.ini', 'rb')
  local act, sec, found = {}, nil, false
  if f then
    local text = (f:read('*a') or ''):gsub('%z', ''):gsub('^\255\254', '')
    f:close()
    for line in text:gmatch('[^\r\n]+') do
      local s = line:match('^%[(.-)%]%s*$')
      if s then sec = s:lower()
      elseif sec then
        local n = line:match('^Active%s*=%s*(%d+)')
        if n then act[sec] = n ~= '0'; found = true end
      end
    end
  end
  return function(w) return not found or act[w:lower()] == true end
end

local function apply(var, value)
  local shown = var:match('^Show(%w+)$')
  if shown then
    for _, w in ipairs(WIDGET_TILES) do
      if w[1] == shown then
        if value == '1' then SKIN:Bang('!ActivateConfig', 'Loopscape\\' .. shown, shown .. '.ini')
        else
          -- tell the others first: Rainmeter drops the widget from its list at once but runs its OnCloseAction
          -- only after the fade-out, and bangs sent to it in between are logged as warnings
          if running()('Loopscape\\' .. shown) then
            SKIN:Bang('!CommandMeasure', 'MeasureSnap', 'Closing()', 'Loopscape\\' .. shown)
          end
          SKIN:Bang('!DeactivateConfig', 'Loopscape\\' .. shown)
        end
      end
    end
    return
  elseif var == 'WidgetScale' then
    -- the widgets work their sizes out when they load (Scale.inc), so refresh the ones on screen. Each keeps its
    -- snap spot: snap.lua places it again at its new size
    local on = running()
    for _, w in ipairs(WIDGETS) do if on(w) then SKIN:Bang('!Refresh', w) end end
    return
  elseif var == 'TextColorMode' or var:match('^Wall') then
    -- read from Settings.inc by Loopscape, which watches the file and crossfades to a new style by itself
    -- (downloading it first if it isn't on this PC yet)
    return
  end
  -- Everything else is a variable the widgets use with DynamicVariables: set it and redraw. The widgets' meters
  -- only update when asked, so update them twice: their panel and pills come before the text they wrap.
  -- (A widget that is off reads Settings.inc when it is switched on.)
  local on = running()
  if var == 'DateFormat' and on(CLOCK) then
    -- MeasureDate reads the format once, when the clock loads: give it the new one and re-read the date
    SKIN:Bang('!SetOption', 'MeasureDate', 'Format', value, CLOCK)
    SKIN:Bang('!UpdateMeasure', 'MeasureDate', CLOCK)
  end
  local shownWidgets = {}
  for _, w in ipairs(WIDGETS) do if on(w) then shownWidgets[#shownWidgets + 1] = w end end
  for _, w in ipairs(shownWidgets) do
    SKIN:Bang('!SetVariable', var, value, w)
    SKIN:Bang('!UpdateMeasure', 'MeasureNaturalWidth', w)   -- not '*': that would fire the weather/Wi-Fi timers
    SKIN:Bang('!UpdateMeter', '*', w)
    SKIN:Bang('!UpdateMeter', '*', w)
    -- the clock's AM/PM text can move on the second pass, after its pill
    if w == 'Loopscape\\Clock' then SKIN:Bang('!UpdateMeter', 'Pill_MeterAmPm', w) end
    SKIN:Bang('!Redraw', w)
  end
  if var == 'AnimateWeather' and on(CLOCK) then
    SKIN:Bang('!CommandMeasure', 'MeasureWeather', 'Animate()', CLOCK)
  end
  if var == 'SnapBottomMargin' or var == 'TopBarBuffer' then
    -- move widgets parked on a bottom (or top) spot, and anything stacked on them, to the new height
    for _, w in ipairs(shownWidgets) do SKIN:Bang('!CommandMeasure', 'MeasureSnap', 'Resnap()', w) end
  end
  local SUN, RAIN = 'Loopscape\\SunMoon', 'Loopscape\\Rain'
  if var == 'WeatherUnit' or var == 'WeatherLocation' or var == 'WeatherCity' then
    -- show the weather in the new unit / for the new place (only the clock shows weather). A unit change reuses
    -- WeatherFetch's cached result; a new location fetches. The Parameter picks the variables up (set above)
    -- through DynamicVariables
    if on(CLOCK) then
      SKIN:Bang('!UpdateMeasure', 'MeasureWeatherRun', CLOCK)
      SKIN:Bang('!CommandMeasure', 'MeasureWeatherRun', 'Run', CLOCK)
    end
    -- the other widgets that read WeatherFetch: Sun & Moon (sun times), Rain
    if on(SUN) then
      SKIN:Bang('!UpdateMeasure', 'MeasureSunRun', SUN)
      SKIN:Bang('!CommandMeasure', 'MeasureSunRun', 'Run', SUN)
    end
    if on(RAIN) then
      SKIN:Bang('!UpdateMeasure', 'MeasureRainRun', RAIN)
      SKIN:Bang('!CommandMeasure', 'MeasureRainRun', 'Run', RAIN)
    end
  end
  if var == 'ClockFormat' then
    -- times shown by the scripts (not by a Time measure)
    if on(SUN) then SKIN:Bang('!UpdateMeasure', 'MeasureSunMoon', SUN) end
    if on(RAIN) then SKIN:Bang('!UpdateMeasure', 'MeasureRain', RAIN) end
  end
end
local function setValue(var, value)
  SKIN:Bang('!SetVariable', var, value)
  SKIN:Bang('!WriteKeyValue', 'Variables', var, value, INC)
  show()
  apply(var, value)
end

-- A row's choice: one variable, or several for a compound row
local function setRow(r, value)
  if not r.compound then setValue(r[1], value); return end
  for k, v in pairs(r.compound.write(value)) do
    if SKIN:GetVariable(k, '') ~= v then setValue(k, v) end
  end
end

function PickTile(i)
  local id = TILES[i]
  if id and id ~= SKIN:GetVariable('WallpaperMode', '') then setValue('WallpaperMode', id) end
end

-- Widgets tab: show / hide a widget
function ToggleWidget(i)
  local w = WIDGET_TILES[tonumber(i) or 0]
  if not w then return end
  setValue('Show' .. w[1], SKIN:GetVariable('Show' .. w[1], w[2]) ~= '0' and '0' or '1')
end

-- Right-click a style: leave it out of the rotation (or put it back)
function ToggleExclude(i)
  local id = TILES[tonumber(i) or 0]
  if not id or id == 'rotate' then return end
  local ex, list = excluded(), {}
  ex[id] = not ex[id] or nil
  for _, t in ipairs(TILES) do if ex[t] then list[#list + 1] = t end end
  setValue('WallExclude', table.concat(list, ','))
  if hovered == tonumber(i) then Hover(i) end
end

-- ---------- Colors tab: other colours for Halftone, Riso waves, Halftone moon and Code rain ----------
-- Loopscape (ColorVariants.cs) lists the options in %USERPROFILE%\Loopscape\colors\colors.txt, one per line
-- (style|option|name|#swatch,#swatch,#swatch|#all,#its,#colours, "original" first), and makes a preview of each,
-- <style>-<option>.png. The choice is WallColors in Settings.inc ("halftone:ember,riso:original,moon:blood"):
-- Loopscape reads it and recolours the playing video right away.
-- Custom colours: the last tile, Custom, uses colours of the user's own. They are in the option's name, as hex codes
-- in the order ColorVariants.cs expects ("moon:custom-070402-6b3f1a-ffe3a8"), so Loopscape makes their table and
-- preview like a preset's. While Custom is chosen a row of chips shows each colour; a click on one opens the colour
-- picker (Type a code there opens the text box). WallCustomColors keeps each style's last custom colours, so picking a
-- preset doesn't lose them. Under the chips, Gradients fills every chip from a ready-made gradient, and Saved colours
-- keeps named sets of custom colours (@Resources\ColorSets.txt) to load later.
local COLORS_DIR = (os.getenv('USERPROFILE') or '') .. '\\Loopscape\\colors\\'
local COLOR_STYLES = { 'halftone', 'riso', 'moon', 'code-rain' }   -- MeterCSTile1..4
local COLOR_TILES = 7                                  -- MeterCTile1..7: the presets
local CUSTOM_TILE = COLOR_TILES + 1                    -- MeterCTile8: Custom
local CHIPS = 6                                        -- MeterCChip1..6: the custom colours
-- Each style's colours, in ColorVariants.cs's order: the chips' names, which three the Custom tile's swatches show
-- (as its Style.Swatch), its original colours (as colors.txt lists them; Custom starts from these before Loopscape
-- has written colors.txt) and the note under the chips
local CUSTOM = {
  halftone = { names = { 'Back', '1', '2', '3', '4', '5' }, swatch = { 3, 4, 6 },
               original = { '030408', '03050f', '051a4c', '0f52a6', '73b2e0', 'edf2e0' },
               note = 'The background, then the dots from dark (1) to light (5)' },
  riso     = { names = { 'Paper', 'Ink 1', 'Ink 2' }, swatch = { 1, 2, 3 },
               original = { 'f5f0e3', 'f5437d', '0c8491' },
               note = 'The paper and the two inks printed on it' },
  moon     = { names = { 'Sky', 'Dark', 'Light' }, swatch = { 1, 2, 3 },
               original = { '030408', '4c5c8f', 'f2f0db' },
               note = 'The sky, then the moon\'s dots from dark to light' },
  ['code-rain'] = { names = { 'Back', '1', '2', '3', '4', '5' }, swatch = { 3, 4, 6 },
               original = { '05090a', '05090a', '254d40', '44846b', '78bb97', 'cbe8cc' },
               note = 'The background, then the letters from dim (1) to bright (5)' },
}
local colorOpts = {}      -- style -> list of { id, label, sw = swatch colours, all = every colour }
local colorStyle = nil    -- the style whose options are shown
local colorHovered = 0    -- the colour tile under the mouse (0: none)
local lastColorKey = nil

local function fileExists(p) local f = io.open(p, 'rb'); if f then f:close(); return true end; return false end

local function rgb(hex)
  local r, g, b = (hex or ''):match('#(%x%x)(%x%x)(%x%x)')
  if not r then return '0,0,0,0' end
  return tonumber(r, 16) .. ',' .. tonumber(g, 16) .. ',' .. tonumber(b, 16) .. ',255'
end

local colorListOld = false   -- the list has no line with all the colours (written by an older Loopscape)
local function loadColorList()
  colorOpts = {}
  colorListOld = false
  local f = io.open(COLORS_DIR .. 'colors.txt', 'r')
  if not f then return end
  for line in f:lines() do
    local s, id, name, sw, all = line:match('^([%w%-]+)|(%w+)|([^|]*)|([^|]*)|?(.*)$')
    if s then
      colorOpts[s] = colorOpts[s] or {}
      local swatches, colors = {}, {}
      for h in sw:gmatch('#%x+') do swatches[#swatches + 1] = h end
      for h in all:gmatch('#(%x%x%x%x%x%x)') do colors[#colors + 1] = h:lower() end
      table.insert(colorOpts[s], { id = id, label = name, sw = swatches, all = colors })
      if #colors == 0 then colorListOld = true end
    end
  end
  f:close()
end

-- WallColors as a table: style -> option ("original" when it has none). While WallColors is empty, Loopscape uses
-- colors= in %USERPROFILE%\Loopscape\Loopscape.ini: read that, so the panel shows (and keeps) what really plays.
local function colorsFromIni()
  local f = io.open((os.getenv('USERPROFILE') or '') .. '\\Loopscape\\Loopscape.ini', 'r')
  if not f then return '' end
  local v = ''
  for line in f:lines() do v = line:match('^%s*colors%s*=%s*(.-)%s*$') or v end
  f:close()
  return v
end
-- The colours of custom option `id` of `style` ("custom-rrggbb-..."), as a list of 6-digit hex codes, or nil if it
-- isn't one or doesn't have the style's number of colours (Loopscape then plays the style in its own colours)
local function customColors(style, id)
  local c = CUSTOM[style]
  if not c or type(id) ~= 'string' or id:sub(1, 7) ~= 'custom-' then return nil end
  local list = {}
  for h in (id:sub(8) .. '-'):gmatch('([^%-]*)%-') do
    if not h:match('^%x%x%x%x%x%x$') then return nil end
    list[#list + 1] = h:lower()
  end
  return #list == #c.names and list or nil
end
local function customId(colors) return 'custom-' .. table.concat(colors, '-') end

-- Riso waves' inks multiply the paper (ColorVariants.cs Inks), so an ink can only darken it: in red, green or blue,
-- an ink lighter than the paper prints as the paper. An ink no darker than the paper in any of them prints nothing
-- (neon inks on dark paper); one lighter in some of them prints, but darker and duller than chosen (red on grey
-- prints dark red). The note under the chips says which, for the first such ink; nil when both inks print as chosen.
-- A few levels either way (8 of 255 for "nothing", 24 for "duller") don't show.
local function lightInkNote(style, colors)
  if style ~= 'riso' or not colors then return nil end
  local function ch(h, i) return tonumber(h:sub(2 * i - 1, 2 * i), 16) or 0 end
  for k = 2, 3 do
    local darker, lighter = false, false
    for i = 1, 3 do
      local d = ch(colors[k], i) - ch(colors[1], i)
      if d < -8 then darker = true end
      if d > 24 then lighter = true end
    end
    local name = CUSTOM.riso.names[k]
    if not darker then return name .. " is no darker than the paper, so it won't show: inks only darken the paper." end
    if lighter then return name .. ' is lighter than the paper in part, so it prints darker: inks only darken the paper.' end
  end
  return nil
end

-- "halftone:ember,riso:custom-..." as a table: style -> option. Entries that aren't "style:option" through and
-- through, and broken custom colours, are left out, as Loopscape leaves them out (ColorVariants.cs Parse).
local function readChoice(text)
  local t = {}
  for part in (text .. ','):gmatch('([^,]*),') do
    local s, id = part:match('^%s*([%w%-]+)%s*:%s*([%w%-]+)%s*$')
    if s then
      s, id = s:lower(), id:lower()
      if id:sub(1, 7) ~= 'custom-' or customColors(s, id) then t[s] = id end
    end
  end
  return t
end
local function colorChoice()
  local text = SKIN:GetVariable('WallColors', '')
  if text == '' then text = colorsFromIni() end
  return readChoice(text)
end

-- The still of a style in its chosen colours, for the Wallpaper tab's preview and the Widgets tab's cards: the
-- full-size one Loopscape saves for the colours in use, else the small preview; nil for the original colours or a
-- style with no colour options (stillOf then uses the style's own still)
colorStill = function(id)
  local known = false
  for _, s in ipairs(COLOR_STYLES) do if s == id then known = true end end
  if not known then return nil end
  local c = colorChoice()[id]
  if not c or c == 'original' then return nil end
  for _, p in ipairs({ COLORS_DIR .. id .. '-' .. c .. '-full.png', COLORS_DIR .. id .. '-' .. c .. '.png' }) do
    if fileExists(p) then return p end
  end
  return nil
end

local function colorOptions() return colorOpts[colorStyle] or {} end
local function chosenColor() return colorChoice()[colorStyle] or 'original' end
local function isCustom(id) return type(id) == 'string' and id:sub(1, 7) == 'custom-' end

-- A style's custom colours (hex codes, no '#'): the chosen ones, else the ones it had last (WallCustomColors), else
-- those of the option it uses now, so Custom starts from what plays
local function customFor(style)
  local c = CUSTOM[style]
  local chosen = colorChoice()[style]
  local list = customColors(style, chosen) or customColors(style, readChoice(SKIN:GetVariable('WallCustomColors', ''))[style])
  if list then return list end
  for _, want in ipairs({ chosen or 'original', 'original' }) do
    for _, o in ipairs(colorOpts[style] or {}) do
      if o.id == want and #o.all == #c.names then return o.all end
    end
  end
  -- (no colors.txt yet: the original colours. Grey steps gave Riso waves black paper, which no ink shows on.)
  list = {}
  for k, h in ipairs(c.original) do list[k] = h end
  return list
end

-- What colour tile i of the shown style stands for: a preset (1..COLOR_TILES) or Custom (CUSTOM_TILE), or nil
local function tileOption(i)
  if i == CUSTOM_TILE then
    local c = CUSTOM[colorStyle]
    if not c then return nil end
    local colors, sw = customFor(colorStyle), {}
    for k, n in ipairs(c.swatch) do sw[k] = '#' .. colors[n] end
    return { id = customId(colors), label = 'Custom', sw = sw, custom = true }
  end
  if i > COLOR_TILES then return nil end
  return colorOptions()[i]
end

-- The preview of tile i of the shown style (0: the chosen option), with its name under it
local function showColorPreview(i)
  local o = tileOption(i)
  local id = o and o.id or chosenColor()
  if not o then
    if isCustom(id) then o = tileOption(CUSTOM_TILE) end
    for _, x in ipairs(colorOptions()) do if x.id == id then o = x end end
  end
  local png = COLORS_DIR .. colorStyle .. '-' .. id .. '.png'
  local have = fileExists(png)
  SKIN:Bang('!SetOption', 'MeterColorPreview', 'ImageName', have and png or '')
  local missing = ''
  if not have then
    if not fileExists(STYLES_DIR .. colorStyle .. '.png') then
      missing = (NAMES[colorStyle] or colorStyle) .. ' isn\'t on this PC yet. Pick it on the Wallpaper tab to get it.'
    elseif isCustom(id) and id ~= chosenColor() then
      -- (Loopscape makes the table and preview of custom colours only once they are chosen)
      missing = 'Click Custom to use colours of your own'
    else
      missing = 'Making the preview...'
    end
  end
  setText('MeterColorMissing', missing)
  setText('MeterColorCaption', (NAMES[colorStyle] or colorStyle) .. '  [\\x00B7]  ' .. (o and o.label or id))
  local playing = readStatus().style or ''
  setText('MeterColorNote', playing == colorStyle and 'Playing now: a click changes the wallpaper right away'
                            or ('Used whenever ' .. (NAMES[colorStyle] or colorStyle) .. ' plays'))
end

-- Draws the Colors tab: the style tiles, the shown style's colour tiles (lit: the chosen one, or the one under the
-- mouse), the custom colours' chips while Custom is chosen, and the preview. Only while the tab is shown: unused tiles
-- and chips are hidden, and showing them on another tab would put them there.
showColors = function()
  if SKIN:GetVariable('Tab', '') ~= 'Colors' then return end
  if next(colorOpts) == nil then loadColorList() end
  if not colorStyle then
    -- start on the playing style if it has colours
    local playing = readStatus().style
    colorStyle = COLOR_STYLES[1]
    for _, s in ipairs(COLOR_STYLES) do if s == playing then colorStyle = s end end
  end
  for i, s in ipairs(COLOR_STYLES) do
    local on = s == colorStyle
    SKIN:Bang('!SetVariable', 'CSTileBase' .. i, SKIN:GetVariable(on and 'ColorSel' or 'ColorPill'))
    SKIN:Bang('!SetVariable', 'CSTileFont' .. i, SKIN:GetVariable(on and 'ColorMain' or 'ColorSub'))
  end
  local sel = chosenColor()
  for i = 1, CUSTOM_TILE do
    local o, m = tileOption(i), 'MeterCTile' .. i
    if o then
      local lit = o.custom and isCustom(sel) or o.id == sel
      local base = i == colorHovered and 'ColorTileHover' or (lit and 'ColorSel' or 'ColorPill')
      SKIN:Bang('!SetVariable', 'CTileBase' .. i, SKIN:GetVariable(base))
      SKIN:Bang('!SetVariable', 'CSw' .. i .. 'a', rgb(o.sw[1]))
      SKIN:Bang('!SetVariable', 'CSw' .. i .. 'b', rgb(o.sw[2] or o.sw[1]))
      SKIN:Bang('!SetVariable', 'CSw' .. i .. 'c', rgb(o.sw[3] or o.sw[2] or o.sw[1]))
      SKIN:Bang('!SetOption', m, 'LeftMouseUpAction', '[!CommandMeasure MeasureSettings "PickColor(' .. i .. ')"]')
      setText('MeterCTileName' .. i, o.label)
      SKIN:Bang('!ShowMeter', m); SKIN:Bang('!ShowMeter', 'MeterCTileName' .. i)
    else
      -- no click action: the keyboard's Tab skips it too
      SKIN:Bang('!SetOption', m, 'LeftMouseUpAction', '')
      SKIN:Bang('!HideMeter', m); SKIN:Bang('!HideMeter', 'MeterCTileName' .. i)
    end
  end
  -- the chips: one per custom colour, while Custom is chosen
  local c = CUSTOM[colorStyle]
  local colors = c and customColors(colorStyle, sel)
  for k = 1, CHIPS do
    local m = 'MeterCChip' .. k
    if colors and colors[k] then
      SKIN:Bang('!SetVariable', 'CChip' .. k, rgb('#' .. colors[k]))
      SKIN:Bang('!SetOption', m, 'LeftMouseUpAction', '[!CommandMeasure MeasureSettings "PickerOpen(' .. k .. ')"]')
      setText('MeterCChipName' .. k, c.names[k])
      SKIN:Bang('!ShowMeter', m); SKIN:Bang('!ShowMeter', 'MeterCChipName' .. k)
    else
      SKIN:Bang('!SetOption', m, 'LeftMouseUpAction', '')
      SKIN:Bang('!HideMeter', m); SKIN:Bang('!HideMeter', 'MeterCChipName' .. k)
    end
  end
  setText('MeterColorCustomNote', colors and (lightInkNote(colorStyle, colors) or (c.note .. '. Click one to pick a colour, or try a gradient.'))
                                  or 'Custom: pick colours of your own')
  -- Gradients and Saved colours, for any style that has custom colours (hidden ones get no action: Tab skips them)
  for _, p in ipairs({ { 'MeterColorGradients', 'ColorGradients()' }, { 'MeterColorSaved', 'ColorSaved()' } }) do
    SKIN:Bang('!SetOption', p[1], 'LeftMouseUpAction', c and ('[!CommandMeasure MeasureSettings "' .. p[2] .. '"]') or '')
    SKIN:Bang(c and '!ShowMeter' or '!HideMeter', p[1])
  end
  showColorPreview(colorHovered)
  SKIN:Bang('!UpdateMeterGroup', 'TabColors')
  SKIN:Bang('!Redraw')
end

-- Once a second on the Colors tab: the list and the previews appear a little after Loopscape first starts (custom
-- colours' a second or two after they change), and the note under the preview depends on what plays
refreshColors = function()
  local playing = readStatus().style or ''
  -- (a list from before Loopscape last started: read the one it writes now, which Custom starts from)
  if colorListOld then loadColorList() end
  -- the preview shown: the hovered option's, else the chosen one's
  local o = colorStyle and tileOption(colorHovered)
  local shown = o and o.id or (colorStyle and chosenColor())
  local key = playing .. '|' .. tostring(next(colorOpts) ~= nil) .. '|' .. tostring(shown) .. '|' ..
              tostring(colorStyle and fileExists(COLORS_DIR .. colorStyle .. '-' .. shown .. '.png'))
  if key == lastColorKey then return end
  lastColorKey = key
  if next(colorOpts) == nil then loadColorList() end
  showColors()
end

function PickColorStyle(i)
  local s = COLOR_STYLES[tonumber(i) or 0]
  if not s or popupOpen() then return end
  colorStyle, colorHovered = s, 0
  if PickerClose then PickerClose() end
  showColors()
end

function ColorHover(i)
  i = tonumber(i) or 0
  if popupOpen() then i = 0 end   -- under the picker or a list: no preview
  colorHovered = i
  showColors()
end

-- A style tile under the mouse lights up, but not through the picker or a list
function StyleHover(i)
  if popupOpen() then return end
  SKIN:Bang('!SetOption', 'MeterCSTile' .. i, 'SolidColor', SKIN:GetVariable('ColorTileHover'))
  SKIN:Bang('!UpdateMeter', 'MeterCSTile' .. i)
  SKIN:Bang('!Redraw')
end

-- Uses option `id` for `style`
local function chooseColor(style, id)
  local choice = colorChoice()
  choice[style] = id
  -- every style is written, also "original", so the panel's value always overrides colors= in Loopscape.ini
  local parts = {}
  for _, s in ipairs(COLOR_STYLES) do parts[#parts + 1] = s .. ':' .. (choice[s] or 'original') end
  setValue('WallColors', table.concat(parts, ','))
  showColors()
end

-- Uses custom colours for `style`, and keeps them in WallCustomColors for the next time Custom is picked
local function chooseCustom(style, colors)
  local id = customId(colors)
  local keep = readChoice(SKIN:GetVariable('WallCustomColors', ''))
  keep[style] = id
  local parts = {}
  for _, s in ipairs(COLOR_STYLES) do if keep[s] then parts[#parts + 1] = s .. ':' .. keep[s] end end
  local text = table.concat(parts, ',')
  SKIN:Bang('!SetVariable', 'WallCustomColors', text)
  SKIN:Bang('!WriteKeyValue', 'Variables', 'WallCustomColors', text, INC)
  chooseColor(style, id)
end

function PickColor(i)
  local o = tileOption(tonumber(i) or 0)
  if not o or popupOpen() then return end
  if PickerClose then PickerClose() end
  if o.custom then chooseCustom(colorStyle, customFor(colorStyle)) else chooseColor(colorStyle, o.id) end
end

-- A typed colour as 6 hex digits, or nil: "#FF8800", "ff8800", "#f80", "255, 136, 0" or a few names
local COLOR_NAMES = {
  black = '000000', white = 'ffffff', grey = '808080', gray = '808080', silver = 'c0c0c0', red = 'e03131',
  orange = 'ff8a1f', yellow = 'ffd43b', gold = 'e0b030', green = '2f9e44', lime = '94d82d', mint = '63e6be',
  teal = '12a4a4', cyan = '3bc9db', blue = '1c7ed6', navy = '14244f', purple = '7048e8', violet = '9c36b5',
  pink = 'f783ac', magenta = 'e64980', brown = '7a4a26', cream = 'f5f0e3', beige = 'e8dcc0',
}
local function parseColor(text)
  local t = (text or ''):lower():gsub('%s', '')
  if COLOR_NAMES[t] then return COLOR_NAMES[t] end
  t = t:gsub('^#', '')
  if t:match('^%x%x%x%x%x%x$') then return t end
  if t:match('^%x%x%x$') then return (t:gsub('%x', '%0%0')) end
  local r, g, b = t:match('^(%d+),(%d+),(%d+)$')
  r, g, b = tonumber(r), tonumber(g), tonumber(b)
  if r and g and b and r <= 255 and g <= 255 and b <= 255 then return string.format('%02x%02x%02x', r, g, b) end
  return nil
end

-- Custom colour k of the shown style, typed in the text box. Something that isn't a colour changes nothing.
local function setChip(k, text)
  local hex = parseColor(text)
  local colors = colorStyle and customColors(colorStyle, chosenColor())
  if not hex or not colors or not colors[k] or colors[k] == hex then return end
  colors[k] = hex
  chooseCustom(colorStyle, colors)
end

-- Skip to the next wallpaper: Loopscape watches %LOCALAPPDATA%\Loopscape\wallnext.txt
function NextWallpaper()
  local f = io.open(STATE .. 'wallnext.txt', 'w')
  if f then f:write(os.time(), ' ', os.clock(), '\n'); f:close() end
end

-- Update Loopscape: Loopscape picks up "update" in %LOCALAPPDATA%\Loopscape\wallcmd.txt and runs the update (or opens the Releases page)
function UpdateLoopscape()
  local f = io.open(STATE .. 'wallcmd.txt', 'a')
  if f then f:write('update\n'); f:close() end
end

-- ---------- the text box: city, custom bottom spot height, profile names ----------
-- One InputText measure (MeasureTextInput) serves every typed field. EditField places it inside the field's value
-- button; Enter calls FieldEntered (the text is in TextInput), and Enter, Esc and clicking elsewhere all call EndEdit.
local PAD_X, PAD_Y = 12, 5   -- StyleValue's Padding
local FIELDS                 -- name -> { meter, minW, number, place(m), start(), save(text) }; filled in below
local editing = nil          -- the field being typed in

-- the value buttons' normal hover feedback, also restored by EndEdit
local function hoverAction(meter, on)
  local color = on and '#ColorPillHover#' or '#ColorPill#'
  return '[!SetOption ' .. meter .. ' SolidColor ' .. color .. '][!UpdateMeter ' .. meter .. '][!Redraw]'
end

function EditField(name)
  local f = FIELDS[name]
  if not f or (not f.place and isDimmed(f.meter)) then return end
  CloseDropdown()
  if editing then EndEdit() end
  local meterName = f.meter
  local m = SKIN:GetMeter(meterName)
  local x, y, w, h
  if f.place then
    -- a field with no value button (a custom colour's chip): the box goes where place() says
    x, y, w, h = f.place(m)
  else
    -- widen the button leftward (it is right-aligned) when its text is short, so there is room to type
    if m:GetW() < f.minW then
      SKIN:Bang('!SetOption', meterName, 'W', f.minW - 2 * PAD_X)
    end
    -- keep the button as the box's frame: lit, with its text hidden and hover turned off while typing
    SKIN:Bang('!SetOption', meterName, 'SolidColor', SKIN:GetVariable('ColorPillHover'))
    SKIN:Bang('!SetOption', meterName, 'FontColor', '0,0,0,0')
    SKIN:Bang('!SetOption', meterName, 'FontEffectColor', '0,0,0,0')
    SKIN:Bang('!SetOption', meterName, 'MouseOverAction', '')
    SKIN:Bang('!SetOption', meterName, 'MouseLeaveAction', '')
    SKIN:Bang('!UpdateMeter', meterName)
    SKIN:Bang('!Redraw')
    -- right edge from the layout: a right-aligned String meter's GetX depends on how it is asked
    local right = (tonumber(SKIN:GetVariable('PanelWidth')) or 460) - (tonumber(SKIN:GetVariable('Pad')) or 22)
    local bw, bh = m:GetW(), m:GetH()
    x, y, w, h = right - bw + PAD_X, ScreenY(m) + PAD_Y, bw - 2 * PAD_X, bh - 2 * PAD_Y
  end
  SKIN:Bang('!SetVariable', 'TextDefault', f.start())
  SKIN:Bang('!SetOption', 'MeasureTextInput', 'InputNumber', f.number and '1' or '0')
  SKIN:Bang('!SetOption', 'MeasureTextInput', 'X', x)
  SKIN:Bang('!SetOption', 'MeasureTextInput', 'Y', y)
  SKIN:Bang('!SetOption', 'MeasureTextInput', 'W', w)
  SKIN:Bang('!SetOption', 'MeasureTextInput', 'H', h)
  SKIN:Bang('!UpdateMeasure', 'MeasureTextInput')
  editing = name
  SKIN:Bang('!CommandMeasure', 'MeasureTextInput', 'ExecuteBatch 1')
end

function EndEdit()
  if not editing then return end
  local f = FIELDS[editing]
  editing = nil
  if f.place then return end   -- (it changed nothing to put back)
  local meterName = f.meter
  SKIN:Bang('!SetOption', meterName, 'W', '')
  SKIN:Bang('!SetOption', meterName, 'SolidColor', SKIN:GetVariable('ColorPill'))
  SKIN:Bang('!SetOption', meterName, 'FontColor', SKIN:GetVariable('ColorMain'))
  SKIN:Bang('!SetOption', meterName, 'FontEffectColor', SKIN:GetVariable('ColorShadow'))
  SKIN:Bang('!SetOption', meterName, 'MouseOverAction', hoverAction(meterName, true))
  SKIN:Bang('!SetOption', meterName, 'MouseLeaveAction', hoverAction(meterName, false))
  SKIN:Bang('!UpdateMeter', meterName)
  SKIN:Bang('!Redraw')
end

function FieldEntered()
  local f = editing and FIELDS[editing]
  if f then f.save(SKIN:GetVariable('TextInput', '')) end
end

-- letters, digits, spaces and , . ' - only (a city ends up on WeatherFetch's command line), trimmed
local function cleanText(text)
  return ((text or ''):gsub("[^%w%s,%.'%-\128-\255]", ''):gsub('%s+', ' '):match('^%s*(.-)%s*$'))
end

local function setCity(text)
  local city = cleanText(text)
  if city ~= SKIN:GetVariable('WeatherCity', '') then
    setValue('WeatherCity', city)
    -- typing a city means using it
    if city ~= '' and SKIN:GetVariable('WeatherLocation', '') ~= 'city' then setValue('WeatherLocation', 'city') end
  end
end

-- Bottom snap spots, typed: 0 to 400 pixels above the bottom of the screen
local function setBottom(text)
  local px = tonumber((text or ''):match('%d+'))
  if not px then return end
  px = math.max(0, math.min(400, math.floor(px)))
  if tostring(px) ~= SKIN:GetVariable('SnapBottomMargin', '') then setValue('SnapBottomMargin', tostring(px)) end
end

-- older Settings panels called these
function EditCity() EditField('city') end
EndEditCity = EndEdit

-- ---------- dropdown (settings with more than two options, and the profile menus) ----------
-- Opens under (or above) value button `meterName`: items are labels, `sel` is the one to light, pick(i) runs on a click.
-- opts (optional): sw = per item a list of hex colours shown as a strip left of its label (false: none),
-- alt = function(i) run on a right-click, fixed = the button isn't in the scrolling container (the Colors tab)
local SW_W = 72   -- room for an item's strip of colours: DDSw is 64 px wide, 10 px in from the item's left
local function swatchGrad(colors)
  local parts, n = { '180' }, #colors   -- 180: Rainmeter draws angle 0 right to left
  for i, h in ipairs(colors) do
    local c = rgb('#' .. h)
    parts[#parts + 1] = c .. ' ; ' .. string.format('%.3f', (i - 1) / n + (i > 1 and 0.001 or 0))
    parts[#parts + 1] = c .. ' ; ' .. string.format('%.3f', i / n)
  end
  return table.concat(parts, ' | ')
end
local function openList(key, meterName, items, sel, pick, opts)
  opts = opts or {}
  local swW = opts.sw and SW_W or 0
  local value = SKIN:GetMeter(meterName)
  local n = math.min(#items, DD_MAX)
  -- As wide as the longest item: each item is 10 px of padding either side of its text, inside 4 px of list. At least
  -- 210 px, and never wider than the panel's content. The list lines up with the right edge of its button.
  local panelW, pad = tonumber(SKIN:GetVariable('PanelWidth')) or 460, tonumber(SKIN:GetVariable('Pad')) or 22
  local textW, probe = 0, SKIN:GetMeter('DDMeasure')
  if probe then
    for i = 1, n do
      SKIN:Bang('!SetOption', 'DDMeasure', 'Text', items[i])
      SKIN:Bang('!UpdateMeter', 'DDMeasure')
      textW = math.max(textW, probe:GetW())
    end
  end
  local left = tonumber(SKIN:GetVariable('Left')) or pad
  local w = math.min(panelW - pad - left, math.max(210, math.ceil(textW) + 2 * 10 + 2 * 4 + swW))
  local itemH = tonumber(SKIN:GetVariable('DDItemH')) or 28
  local h = n * itemH + 8
  local x = panelW - pad - w
  local top = opts.fixed and value:GetY() or ScreenY(value)   -- (the button may be scrolled)
  local y = top + value:GetH() + 4
  -- open upwards when the list would run past the bottom of the panel
  local panelH = tonumber(SKIN:GetVariable('PanelHeight')) or SKIN:GetMeter('MeterPanel'):GetH()
  if y + h > panelH and top - h - 4 >= 4 then y = top - h - 4 end
  SKIN:Bang('!SetVariable', 'DDX', x); SKIN:Bang('!SetVariable', 'DDY', y)
  SKIN:Bang('!SetVariable', 'DDWidth', w)
  SKIN:Bang('!SetVariable', 'DDBackW', w)
  SKIN:Bang('!SetVariable', 'DDCount', n)
  for i = 1, DD_MAX do
    local m = 'DDItem' .. i
    if i <= n then
      local iw = (opts.sw and opts.sw[i]) and swW or 0   -- room for a swatch only on items that have one
      SKIN:Bang('!SetVariable', 'DDBase' .. i, i == sel and SKIN:GetVariable('ColorPillHover') or '0,0,0,1')
      SKIN:Bang('!SetOption', m, 'Text', items[i])
      SKIN:Bang('!SetOption', m, 'X', x + 4)
      SKIN:Bang('!SetOption', m, 'Y', y + 4 + (i - 1) * itemH)
      SKIN:Bang('!SetOption', m, 'Padding', (10 + iw) .. ',5,10,5')
      SKIN:Bang('!SetOption', m, 'W', iw > 0 and (w - 8 - 20 - iw) or '(#DDWidth#-8-20)')
      SKIN:Bang('!ShowMeter', m)
    else
      SKIN:Bang('!HideMeter', m)
    end
    local sw = i <= n and opts.sw and opts.sw[i]
    if sw then
      SKIN:Bang('!SetOption', 'DDSw' .. i, 'Grad', swatchGrad(sw))
      SKIN:Bang('!SetOption', 'DDSw' .. i, 'X', x + 4 + 10)
      SKIN:Bang('!SetOption', 'DDSw' .. i, 'Y', y + 4 + (i - 1) * itemH + math.floor((itemH - 16) / 2))
      SKIN:Bang('!ShowMeter', 'DDSw' .. i)
    else
      SKIN:Bang('!HideMeter', 'DDSw' .. i)
    end
  end
  SKIN:Bang('!ShowMeter', 'DDCatcher'); SKIN:Bang('!ShowMeter', 'DDBack')
  ddKey, ddPick, ddCount, ddSel = key, pick, n, (sel >= 1 and sel <= n) and sel or 0
  ddAlt = opts.alt
  SKIN:Bang('!UpdateMeter', '*')
  SKIN:Bang('!Redraw')
end

local function openDropdown(r)
  local cur, items, sel = current(r[1]), {}, 0
  for i, opt in ipairs(r[3]) do
    items[i] = opt[2]
    if opt[1] == cur then sel = i end
  end
  openList(r[1], r[2], items, sel, function(i)
    local v = r[3][i] and r[3][i][1]
    if v == '#custom' then EditField('bottom')
    elseif v then setRow(r, v) end
  end)
end

function PickDropdown(i)
  local pick = ddPick
  CloseDropdown()
  if pick then pick(tonumber(i) or 0) end
end

-- A right-click on an item, in a list that has a right-click action (the Colors tab's saved colours: delete)
function PickDropdownAlt(i)
  local alt = ddAlt
  if not alt then return end
  CloseDropdown()
  alt(tonumber(i) or 0)
end

-- ---------- Colors tab: ready-made gradients and saved colour sets ----------
-- Each gradient as every style's custom colours, in ColorVariants.cs's order (see CUSTOM): Halftone's background and
-- dots from dark to light, Riso waves' paper and two inks, Halftone moon's sky and dots from dark to light, Code rain's
-- background and letters from dim to bright (Halftone's colours).
-- Halftone's darkest areas are dots of colour 1, so as in its presets (ColorVariants.cs) colour 1 is the background
-- a quarter of the way to the gradient's darkest colour, and dots 2-5 are the gradient's four brightest colours.
-- A colour 1 far from the background showed up as a field of visible dots where the original is black. Pastel is
-- printed on light paper instead: its dots go from peach to lavender, darker toward the brightest corner, so they
-- stand out from the paper there (light dots on it were barely visible).
-- Riso waves' inks multiply the paper, so an ink can only darken it: no ink here is lighter than its paper in red,
-- green or blue by more than a few levels (Synthwave's neon inks on dark paper printed nothing). Halftone moon's ramp from dark to light brightens
-- all the way (Synthwave's pink is deep, or the dots just past the shadow would darken first).
local GRADIENTS = {
  { name = 'Sunset',    halftone = '1a0b2e 260d39 9c2a5b e0503a f59b42 ffe08a', riso = 'fff1e0 e0503a 5a1a6b', moon = '1a0b2e 9c2a5b ffd38a',
                  ['code-rain'] = '1a0b2e 260d39 9c2a5b e0503a f59b42 ffe08a' },
  { name = 'Ocean',     halftone = '031a2b 042438 0a7c8c 2eb5a8 8de0c8 e6fff5', riso = 'eef7f6 0a6c8c 053050', moon = '031a2b 0a6c8c bff3ec',
                  ['code-rain'] = '031a2b 042438 0a7c8c 2eb5a8 8de0c8 e6fff5' },
  { name = 'Viridis',   halftone = '0d0716 1b0626 3b528b 21918c 5ec962 fde725', riso = 'f7f7e8 21918c 440154', moon = '0d0716 3b528b fde725',
                  ['code-rain'] = '0d0716 1b0626 3b528b 21918c 5ec962 fde725' },
  { name = 'Magma',     halftone = '050310 120628 8c2981 de4968 fe9f6d fcfdbf', riso = 'fcf6e6 de4968 3b0f70', moon = '050310 8c2981 fcfdbf',
                  ['code-rain'] = '050310 120628 8c2981 de4968 fe9f6d fcfdbf' },
  { name = 'Synthwave', halftone = '120024 190332 7a1fa2 ff2e97 ff9e3d fff36b', riso = 'fff5ff ff2e97 22e3ff', moon = '120024 a01e66 22e3ff',
                  ['code-rain'] = '120024 190332 7a1fa2 ff2e97 ff9e3d fff36b' },
  { name = 'Pastel',    halftone = 'fffaf5 fbf1ef ffd6a5 f4b6c2 c3a5d9 9d8fc6', riso = 'fffaf5 f4a6b8 9fc8e8', moon = '3c3f66 b8a4e3 fde2f3',
                  ['code-rain'] = 'fffaf5 e6dfe9 c3a5d9 f4b6c2 ffd6a5 fdffb6' },
  { name = 'Mono',      halftone = '0a0a0a 141414 666666 999999 cccccc ffffff', riso = 'f2f0ea 1a1a1a 8a8a8a', moon = '000000 555555 f0f0f0',
                  ['code-rain'] = '0a0a0a 141414 666666 999999 cccccc ffffff' },
  { name = 'Vaporwave', halftone = '1b1035 2f174c b967ff ff71ce 01cdfe 05ffa1', riso = 'fff0f8 ff71ce 01cdfe', moon = '1b1035 b967ff 01cdfe',
                  ['code-rain'] = '1b1035 2f174c b967ff ff71ce 01cdfe 05ffa1' },
}
local function gradientColors(g, style)
  local list = {}
  for h in (g[style] or ''):gmatch('%x+') do list[#list + 1] = h end
  return list
end

-- Gradients (under the chips): a list of them, each with its colours; a click uses it as the style's custom colours
function ColorGradients()
  local style = colorStyle
  if not style or not CUSTOM[style] then return end
  if editing then EndEdit() end
  PickerClose()
  if ddKey == 'gradients' then CloseDropdown(); return end
  local items, sw, sel, chosen = {}, {}, 0, chosenColor()
  for i, g in ipairs(GRADIENTS) do
    items[i], sw[i] = g.name, gradientColors(g, style)
    if customId(sw[i]) == chosen then sel = i end
  end
  openList('gradients', 'MeterColorGradients', items, sel, function(i)
    local g = GRADIENTS[i]
    if g and style == colorStyle then chooseCustom(style, gradientColors(g, style)) end
  end, { sw = sw, fixed = true })
end

-- Saved colour sets, in @Resources\ColorSets.txt (not Settings.inc, so loading a widget profile keeps them; sync.ps1
-- and Update Loopscape leave files they don't ship alone), one per line: style|custom-rrggbb-...|name
local SETS_MAX = 7   -- per style: with "Save these colours" the list shows all 8 items
local function setsPath() return SKIN:GetVariable('@') .. 'ColorSets.txt' end
local function readSets()
  local sets, seen = {}, {}
  local f = io.open(setsPath(), 'r')
  if not f then return sets end
  for line in f:lines() do
    local st, id, name = line:match('^%s*([%w%-]+)|(custom%-[%x%-]+)|(.-)%s*$')
    if st then
      st, id = st:lower(), id:lower()
      if customColors(st, id) and not seen[st .. '|' .. id] then
        seen[st .. '|' .. id] = true
        sets[#sets + 1] = { style = st, id = id, name = name ~= '' and name or 'Saved' }
      end
    end
  end
  f:close()
  return sets
end
-- (written to a .tmp file first and swapped in only when that worked, so a failed write keeps the sets there were)
local function writeSets(sets)
  local path = setsPath()
  local tmp = path .. '.tmp'
  local f = io.open(tmp, 'w')
  if not f then return end
  local ok = f:write('; Loopscape saved colours (Settings panel > Colors > Saved colours): style|colours|name\n')
  for _, x in ipairs(sets) do ok = ok and f:write(x.style, '|', x.id, '|', x.name, '\n') end
  ok = f:close() and ok
  if not ok then os.remove(tmp); return end
  os.remove(path)
  os.rename(tmp, path)
end
local function setsOf(style)
  local list = {}
  for _, x in ipairs(readSets()) do if x.style == style then list[#list + 1] = x end end
  return list
end

-- Saves the shown style's colours (its custom ones, or the preset's it uses) as `text`. The same colours saved again
-- get the new name; a style with SETS_MAX sets saves no more.
local function saveSet(text)
  local style = colorStyle
  if not style or not CUSTOM[style] then return end
  -- (no , : ; or |: the file splits on |)
  local name = cleanText((cleanText(text):gsub('[,:;|]', ' '))):sub(1, 32):match('^(.-)%s*$')
  if name == '' then return end
  -- the colours in use: a preset's own (not the custom ones remembered from before), else the custom ones
  local list, chosen = nil, colorChoice()[style] or 'original'
  if not isCustom(chosen) then
    for _, o in ipairs(colorOpts[style] or {}) do
      if o.id == chosen and #o.all == #CUSTOM[style].names then list = o.all end
    end
  end
  local id = customId(list or customFor(style))
  local sets, count, found = readSets(), 0, false
  for _, x in ipairs(sets) do
    if x.style == style then
      count = count + 1
      if x.id == id then x.name, found = name, true end
    end
  end
  if not found then
    if count >= SETS_MAX then return end
    sets[#sets + 1] = { style = style, id = id, name = name }
  end
  writeSets(sets)
end

-- Saved colours (under the chips): save the colours in use, or load or (right-click) delete a set of the shown style
function ColorSaved()
  local style = colorStyle
  if not style or not CUSTOM[style] then return end
  if editing then EndEdit() end
  PickerClose()
  if ddKey == 'colorsets' then CloseDropdown(); return end
  local sets = setsOf(style)
  local full = #sets >= SETS_MAX
  local items, sw, sel, chosen = {}, { false }, 0, chosenColor()
  items[1] = full and 'Full: right-click a set to delete it'
             or (#sets > 0 and '+ Save these (right-click a set to delete)' or '+ Save these colours')
  for i, x in ipairs(sets) do
    items[i + 1], sw[i + 1] = x.name, customColors(style, x.id)
    if x.id == chosen then sel = i + 1 end
  end
  openList('colorsets', 'MeterColorSaved', items, sel, function(i)
    if style ~= colorStyle then return end
    if i == 1 then
      if not full then EditField('colorset') end
    elseif sets[i - 1] then
      chooseCustom(style, customColors(style, sets[i - 1].id))
    end
  end, { sw = sw, fixed = true, alt = function(i)
    local x = sets[i - 1]
    if not x then return end
    local all = readSets()
    for j = #all, 1, -1 do
      if all[j].style == x.style and all[j].id == x.id then table.remove(all, j) end
    end
    writeSets(all)
    ColorSaved()
  end })
end

-- ---------- Colors tab: the colour picker for a custom colour's chip ----------
-- A square of saturation (left to right) and brightness (top to bottom) for the hue picked on the strip under it, the
-- new colour and its code beside them, Use and Type a code (the text box, for a code or a name). Only Use changes the
-- wallpaper, so trying colours costs nothing. The meters (Group ColorPicker) are drawn from PickerX/PickerY.
local PICK_W, PICK_H, SQ_W, SQ_H, STRIP_W = 300, 170, 180, 120, 180
-- pickerChip (declared with the dropdown's state): the chip it picks for, or nil when it is closed
local ph, ps, pv = 0, 0, 0     -- hue (0 to 360), saturation and brightness (0 to 1)

local function hsvToHex(h, s, v)
  h = (h % 360) / 60
  local i = math.floor(h)
  local f = h - i
  local p, q, t = v * (1 - s), v * (1 - s * f), v * (1 - s * (1 - f))
  local r, g, b
  if i == 0 then r, g, b = v, t, p elseif i == 1 then r, g, b = q, v, p elseif i == 2 then r, g, b = p, v, t
  elseif i == 3 then r, g, b = p, q, v elseif i == 4 then r, g, b = t, p, v else r, g, b = v, p, q end
  local function byte(x) return math.max(0, math.min(255, math.floor(x * 255 + 0.5))) end
  return string.format('%02x%02x%02x', byte(r), byte(g), byte(b))
end
local function hexToHsv(hex)
  local r, g, b = tonumber(hex:sub(1, 2), 16) / 255, tonumber(hex:sub(3, 4), 16) / 255, tonumber(hex:sub(5, 6), 16) / 255
  local mx, mn = math.max(r, g, b), math.min(r, g, b)
  local d, h = mx - mn, 0
  if d > 0 then
    if mx == r then h = 60 * (((g - b) / d) % 6)
    elseif mx == g then h = 60 * ((b - r) / d + 2)
    else h = 60 * ((r - g) / d + 4) end
  end
  return h, mx > 0 and d / mx or 0, mx
end
local function clamp01(x) return math.max(0, math.min(1, x)) end

local function drawPicker()
  local px, py = tonumber(SKIN:GetVariable('PickerX')) or 0, tonumber(SKIN:GetVariable('PickerY')) or 0
  local hex = hsvToHex(ph, ps, pv)
  SKIN:Bang('!SetVariable', 'PickerHue', rgb('#' .. hsvToHex(ph, 1, 1)))
  SKIN:Bang('!SetVariable', 'PickerNew', rgb('#' .. hex))
  SKIN:Bang('!SetVariable', 'PickerMX', math.floor(px + 12 + ps * SQ_W + 0.5))
  SKIN:Bang('!SetVariable', 'PickerMY', math.floor(py + 12 + (1 - pv) * SQ_H + 0.5))
  SKIN:Bang('!SetVariable', 'PickerHX', math.floor(px + 12 + ph / 360 * STRIP_W + 0.5))
  SKIN:Bang('!SetOption', 'PickerHexText', 'Text', '#' .. hex:upper())
  SKIN:Bang('!UpdateMeterGroup', 'ColorPicker')
  SKIN:Bang('!Redraw')
end

function PickerClose()
  if not pickerChip then return end
  pickerChip = nil
  SKIN:Bang('!HideMeterGroup', 'ColorPicker')
  SKIN:Bang('!Redraw')
end

-- Opens the picker for chip k, above it (below it when there's no room), starting from the chip's colour
function PickerOpen(k)
  k = tonumber(k)
  local colors = colorStyle and customColors(colorStyle, chosenColor())
  if not k or not colors or not colors[k] then return end
  if editing then EndEdit() end
  if ddKey then CloseDropdown() end
  if pickerChip == k then PickerClose(); return end
  local m = SKIN:GetMeter('MeterCChip' .. k)
  local panelW, pad = tonumber(SKIN:GetVariable('PanelWidth')) or 460, tonumber(SKIN:GetVariable('Pad')) or 22
  local py = m:GetY() - PICK_H - 8
  if py < 4 then py = m:GetY() + m:GetH() + 8 end
  SKIN:Bang('!SetVariable', 'PickerX', panelW - pad - PICK_W)
  SKIN:Bang('!SetVariable', 'PickerY', py)
  pickerChip = k
  ph, ps, pv = hexToHsv(colors[k])
  SKIN:Bang('!ShowMeterGroup', 'ColorPicker')
  drawPicker()
end

-- A click in the square (x, y from its top left corner): saturation and brightness
function PickerSV(x, y)
  if not pickerChip then return end
  ps, pv = clamp01((tonumber(x) or 0) / SQ_W), clamp01(1 - (tonumber(y) or 0) / SQ_H)
  drawPicker()
end

-- A click on the strip (x from its left end): the hue. On a grey, white or black, the hue at full colour, so it shows.
function PickerHue(x)
  if not pickerChip then return end
  ph = math.max(0, math.min(STRIP_W - 0.01, tonumber(x) or 0)) / STRIP_W * 360
  if ps == 0 then ps = 1 end
  if pv == 0 then pv = 1 end
  drawPicker()
end

-- The arrow keys: Left / Right move the hue, Up / Down the brightness. True if the key was one of them.
function PickerStep(name)
  if not pickerChip then return false end
  if name == 'left' or name == 'right' then
    ph = (ph + (name == 'right' and 10 or -10)) % 360
    if ps == 0 then ps = 1 end
    if pv == 0 then pv = 1 end
  elseif name == 'up' or name == 'down' then
    pv = clamp01(pv + (name == 'up' and 0.1 or -0.1))
  else
    return false
  end
  drawPicker()
  return true
end

-- Use: puts the new colour on the chip, which changes the wallpaper
function PickerUse()
  local k = pickerChip
  if not k then return end
  local hex = hsvToHex(ph, ps, pv)
  PickerClose()
  setChip(k, hex)
end

-- Type a code: the text box over the chip, for a code like FF8800 or a name like teal
function PickerType()
  local k = pickerChip
  if not k then return end
  PickerClose()
  EditField('chip' .. k)
end

-- Clicking a value: two options toggle; more options open a dropdown list
function Next(var)
  local r = row(var)
  if not r or isDimmed(r[2]) then return end
  if editing then EndEdit() end
  local opts = r[3]
  if #opts > 2 then
    if ddKey == var then CloseDropdown() else openDropdown(r) end
    return
  end
  local cur = current(var)
  local nextValue = opts[1][1]
  for i, opt in ipairs(opts) do
    if opt[1] == cur then nextValue = opts[(i % #opts) + 1][1] end
  end
  setRow(r, nextValue)
end

-- ---------- profiles ----------
-- A profile is a copy of Settings.inc's values plus each widget's view (View= in its own .ini), kept in
-- @Resources\Profile<N>.ini (sync.ps1 and Update Loopscape leave files they don't ship alone):
--   [Profile]  Name=  Saved=          [Settings]  <every Settings.inc key>=          [Views]  <widget>=<view>
-- Widget positions aren't part of it: they follow the snap spots and the wallpaper.
local PROFILES = 3
local function profilePath(i) return SKIN:GetVariable('@') .. 'Profile' .. i .. '.ini' end
local function widgetIni(name) return SKIN:GetVariable('SKINSPATH', '') .. 'Loopscape\\' .. name .. '\\' .. name .. '.ini' end
-- A widget's layout file (View, SnapAttach, SnapPlace, SnapSize as the user set them), which updates leave alone
local function layoutFile(name) return SKIN:GetVariable('@') .. 'Layout\\' .. name .. '.inc' end

-- { section = { key = value } } from a plain ini file, or nil if it can't be read
local function readIni(path)
  local f = io.open(path, 'r')
  if not f then return nil end
  local t, sec = {}, nil
  for line in f:lines() do
    line = line:gsub('^\239\187\191', '')
    local s = line:match('^%s*%[(.-)%]%s*$')
    if s then sec = s; t[sec] = t[sec] or {}
    elseif sec and not line:match('^%s*;') then
      local k, v = line:match('^%s*([^=]-)%s*=(.*)$')
      if k and k ~= '' then t[sec][k] = v end
    end
  end
  f:close()
  return t
end

local function readProfile(i)
  local t = readIni(profilePath(i))
  if not t or not t.Settings then return nil end
  return { name = (t.Profile and t.Profile.Name or ''), saved = (t.Profile and t.Profile.Saved or ''),
           settings = t.Settings, views = t.Views or {} }
end

local function profileName(i, p)
  return (p and p.name ~= '') and p.name or ('Profile ' .. i)
end

showProfiles = function()
  for i = 1, PROFILES do
    local p, n = readProfile(i), 23 + i
    SKIN:Bang('!SetOption', 'MeterLabel' .. n, 'Text', profileName(i, p))
    SKIN:Bang('!SetOption', 'MeterHint' .. n, 'Text', p and ('Saved ' .. p.saved) or 'Empty')
    SKIN:Bang('!SetOption', 'MeterVal' .. n, 'Text', p and 'Load or save' or 'Save here')
  end
end

local function savedStamp()
  local clock = SKIN:GetVariable('ClockFormat', '24') == '12'
  local t = os.date(clock and '%d %b, %I:%M %p' or '%d %b, %H:%M')
  return (t:gsub('^0', ''):gsub(', 0', ', '))
end

local function writeProfile(i, name)
  local inc = readIni(INC) or {}
  local lines = { '; Loopscape widget profile (Settings panel > Profiles). Load it from there.', '[Profile]',
                  'Name=' .. name, 'Saved=' .. savedStamp(), '', '[Settings]' }
  inc.Variables = inc.Variables or {}
  -- a Settings.inc kept from an older version lacks the settings added since; save their defaults (what the panel
  -- shows), so loading this profile later puts them back instead of keeping whatever they were changed to
  for _, r in ipairs(ROWS) do
    if r[4] ~= nil and not r.compound and inc.Variables[r[1]] == nil then
      local v = r[4]
      if type(v) == 'function' then v = v() end
      if type(v) == 'string' then inc.Variables[r[1]] = v end
    end
  end
  local keys = {}
  for k in pairs(inc.Variables) do keys[#keys + 1] = k end
  table.sort(keys)
  for _, k in ipairs(keys) do lines[#lines + 1] = k .. '=' .. inc.Variables[k] end
  lines[#lines + 1] = ''
  lines[#lines + 1] = '[Views]'
  for _, w in ipairs(WIDGET_TILES) do
    -- the view saved in the widget's layout file, else the default in its ini
    local t, d = readIni(layoutFile(w[1])), readIni(widgetIni(w[1]))
    local v = t and t.Variables and t.Variables.View
    if not v or v == '' then v = d and d.Variables and d.Variables.View end
    if v and v ~= '' then lines[#lines + 1] = w[1] .. '=' .. v end
  end
  local f = io.open(profilePath(i), 'w')
  if not f then return end
  f:write(table.concat(lines, '\n') .. '\n')
  f:close()
end

-- Replace the values in Settings.inc in one write (keeping its comments and order); keys it lacks go at the end
local function writeSettings(values)
  local f = io.open(INC, 'rb')
  if not f then return end
  local text = f:read('*a') or ''
  f:close()
  local out, done = {}, {}
  for line in (text .. (text:sub(-1) == '\n' and '' or '\n')):gmatch('(.-)\r?\n') do
    local k = line:match('^([%w_]+)=')
    if k and values[k] ~= nil then line = k .. '=' .. values[k]; done[k] = true end
    out[#out + 1] = line
  end
  while #out > 0 and out[#out] == '' do out[#out] = nil end
  for k, v in pairs(values) do if not done[k] then out[#out + 1] = k .. '=' .. v end end
  f = io.open(INC, 'wb')
  if not f then return end
  f:write(table.concat(out, '\r\n') .. '\r\n')
  f:close()
end

local function loadProfile(i)
  local p = readProfile(i)
  if not p then return end
  local on = running()
  -- which widgets change from shown to hidden (or back), before the panel's own variables are replaced
  local was = {}
  for _, w in ipairs(WIDGET_TILES) do was[w[1]] = SKIN:GetVariable('Show' .. w[1], w[2]) ~= '0' end
  writeSettings(p.settings)
  for name, v in pairs(p.views) do
    SKIN:Bang('!WriteKeyValue', 'Variables', 'View', v, layoutFile(name))
  end
  for _, w in ipairs(WIDGET_TILES) do
    local want = p.settings['Show' .. w[1]]
    local config = 'Loopscape\\' .. w[1]
    if want ~= nil and (want ~= '0') ~= was[w[1]] then
      SKIN:Bang('!SetVariable', 'Show' .. w[1], want)
      apply('Show' .. w[1], want)
    elseif was[w[1]] and on(config) then
      -- a refresh reads Settings.inc and the view again (the weather comes from WeatherFetch's cache)
      SKIN:Bang('!Refresh', config)
    end
  end
  -- Loopscape sees Settings.inc change and picks up the wallpaper settings itself. The panel reloads last.
  SKIN:Bang('!Refresh')
end

-- Profile slot menu: an empty slot saves straight away; a saved one offers Load, Save, Rename and Delete
function ProfileMenu(i)
  i = tonumber(i) or 0
  if i < 1 or i > PROFILES then return end
  if editing then EndEdit() end
  local key = 'profile' .. i
  if ddKey == key then CloseDropdown(); return end
  local p = readProfile(i)
  if not p then writeProfile(i, 'Profile ' .. i); show(); return end
  openList(key, 'MeterVal' .. (23 + i), { 'Load this profile', 'Save current settings here', 'Rename', 'Delete' }, 0,
    function(pick)
      if pick == 1 then loadProfile(i)
      elseif pick == 2 then writeProfile(i, profileName(i, p)); show()
      elseif pick == 3 then EditField(key)
      elseif pick == 4 then os.remove(profilePath(i)); show() end
    end)
end

FIELDS = {
  city = { meter = 'MeterVal22', minW = 180, start = function() return SKIN:GetVariable('WeatherCity', '') end, save = setCity },
  bottom = { meter = 'MeterVal19', minW = 120, number = true,
             start = function() return SKIN:GetVariable('SnapBottomMargin', '76') end, save = setBottom },
}
-- the custom colours' chips (Colors tab): a box a little wider than the chip, over it, kept inside the panel
for k = 1, CHIPS do
  FIELDS['chip' .. k] = { meter = 'MeterCChip' .. k,
    place = function(m)
      local right = (tonumber(SKIN:GetVariable('PanelWidth')) or 460) - (tonumber(SKIN:GetVariable('Pad')) or 22)
      local w = 96
      return math.min(m:GetX(), right - w), m:GetY() + 2, w, 18
    end,
    start = function()
      local colors = colorStyle and customColors(colorStyle, colorChoice()[colorStyle])
      return colors and colors[k] and ('#' .. colors[k]:upper()) or ''
    end,
    save = function(text) setChip(k, text) end }
end
-- a saved colour set's name: a box over Saved colours, which opens with the next free "Mine N"
FIELDS.colorset = { meter = 'MeterColorSaved',
  place = function(m) return m:GetX(), m:GetY() + 4, 200, 18 end,
  start = function()
    local names = {}
    for _, x in ipairs(setsOf(colorStyle)) do names[x.name] = true end
    local n = 1
    while names['Mine ' .. n] do n = n + 1 end
    return 'Mine ' .. n
  end,
  save = saveSet }
for i = 1, PROFILES do
  FIELDS['profile' .. i] = { meter = 'MeterVal' .. (23 + i), minW = 180,
    start = function() return profileName(i, readProfile(i)) end,
    save = function(text)
      local name = cleanText(text):sub(1, 32)
      local p = readProfile(i)
      if p and name ~= '' and name ~= p.name then
        -- rename in place: the settings saved in the file stay as they were
        local f = io.open(profilePath(i), 'r'); if not f then return end
        local body = f:read('*a'); f:close()
        body = body:gsub('\nName=[^\n]*', function() return '\nName=' .. name end, 1)
        f = io.open(profilePath(i), 'w'); if not f then return end
        f:write(body); f:close()
        show()
      end
    end }
end

-- ---------- scrolling: a tab taller than the panel ----------
-- The rows, the widget tiles and the Profiles note are in the container MeterScrollView, which moves up by ScrollY while
-- its clipping window stays under the title (see Settings.ini). Every tab fits today; should one grow taller, the wheel
-- and the keys scroll it. There is no scroll bar: Rainmeter can't drag one, and a press on it moved the whole panel.
-- Each tab starts at its top (ShowTab).
local scrollY, scrollMax = 0, 0

local function formula(name) return tonumber(SKIN:ParseFormula(SKIN:GetVariable(name, '0'))) or 0 end

-- Where a meter in the container is on screen. Whether Rainmeter reports a contained meter's Y relative to the container
-- or to the skin, it reports the probe at the container's origin the same way, so the difference holds either way.
function ScreenY(m)
  local probe = SKIN:GetMeter('MeterScrollProbe')
  if not probe then return m:GetY() end
  return m:GetY() - probe:GetY() - scrollY
end

-- Bottom of a tab's content when it is not scrolled: its lowest hint line, widget card, or the Profiles note
local function contentBottom(tab)
  local bottom = 0
  local function take(name)
    local m = SKIN:GetMeter(name)
    if m and m:GetOption('Group') == 'Tab' .. tab then bottom = math.max(bottom, ScreenY(m) + scrollY + m:GetH()) end
  end
  for n = 1, 40 do take('MeterHint' .. n) end
  for i = 1, #WIDGET_TILES do take('MeterWTile' .. i) end
  take('MeterProfilesNote')
  take('MeterCreditsOwn')
  return bottom
end

-- Keeps scrollY within the current tab and moves the container
local function applyScroll()
  local bottom = formula('ViewBottom')
  scrollMax = math.max(0, math.ceil(contentBottom(SKIN:GetVariable('Tab', 'Wallpaper')) + 12 - bottom))
  scrollY = math.max(0, math.min(math.floor(scrollY + 0.5), scrollMax))
  SKIN:Bang('!SetVariable', 'ScrollY', scrollY)
  SKIN:Bang('!SetVariable', 'ScrollOn', scrollMax > 0 and 1 or 0)
  SKIN:Bang('!UpdateMeter', '*')
  SKIN:Bang('!Redraw')
end

-- An open list or text box stays where it opened, so it closes before the rows move
local function beforeScroll()
  if ddKey then CloseDropdown() end
  if editing then EndEdit() end
end

-- Mouse wheel: -1 up, 1 down, a row at a time
function Scroll(dir)
  if scrollMax <= 0 then return end
  beforeScroll()
  scrollY = scrollY + (tonumber(dir) or 0) * formula('RowHeight')
  applyScroll()
end

function ResetScroll()
  scrollY = 0
  applyScroll()
end

-- ---------- keyboard ----------
-- Rainmeter gives skins no key presses, so Loopscape.exe (SettingsKeys.cs) catches these keys while the panel is the
-- active window and calls Key with the key's name: tab, shift+tab, up, down, pageup, pagedown, home, end, enter, space,
-- escape, ctrl+tab and ctrl+shift+tab. Without Loopscape running, the panel works with the mouse only.

-- Lights item i of the open list, the way hovering over it does
local function lightItem(i)
  ddSel = i
  for k = 1, ddCount do
    local base = k == i and SKIN:GetVariable('ColorPillHover') or '0,0,0,1'
    SKIN:Bang('!SetVariable', 'DDBase' .. k, base)
    SKIN:Bang('!SetOption', 'DDItem' .. k, 'SolidColor', base)
  end
  SKIN:Bang('!UpdateMeterGroup', 'Dropdown')
  SKIN:Bang('!Redraw')
end

-- An open list: the arrows, Home and End move the light, Enter picks the lit item, Esc closes the list
local function listKey(name)
  if name == 'down' then lightItem(ddSel == 0 and 1 or math.min(ddCount, ddSel + 1))
  elseif name == 'up' then lightItem(ddSel == 0 and ddCount or math.max(1, ddSel - 1))
  elseif name == 'home' then lightItem(1)
  elseif name == 'end' then lightItem(ddCount)
  elseif name == 'enter' then if ddSel > 0 then PickDropdown(ddSel) end
  elseif name == 'escape' then CloseDropdown()
  end
end

-- The rows: the arrows scroll by a row, Page Up and Page Down by a screen less a row, Home and End to the ends
local function scrollKey(name)
  if scrollMax <= 0 then return end
  local row = formula('RowHeight')
  local page = math.max(row, formula('ViewBottom') - formula('ViewTop') - row)
  local by = ({ down = row, up = -row, pagedown = page, pageup = -page })[name]
  if name == 'home' then by = -scrollY elseif name == 'end' then by = scrollMax - scrollY end
  if not by then return end
  beforeScroll()
  scrollY = scrollY + by
  applyScroll()
end

-- Ctrl+Tab shows the next tab and Ctrl+Shift+Tab the one before, wrapping around like a browser
local function nextTab(dir)
  local cur = SKIN:GetVariable('Tab', 'Wallpaper')
  for i, t in ipairs(TABS) do
    if t == cur then ShowTab(TABS[(i - 1 + dir) % #TABS + 1]); return end
  end
  ShowTab(TABS[1])
end

-- Tab and Shift+Tab move an outline (MeterFocus, in the scrolling container) through the current tab's value buttons
-- and tiles in reading order, wrapping around; Enter or Space does what a click on the outlined one does
local focusName = nil   -- the outlined meter, or nil

-- The current tab's value buttons and tiles, top to bottom and left to right, in the container's coordinates. Dimmed
-- rows are left out, since a click on them does nothing.
local function focusable()
  local tab = 'Tab' .. SKIN:GetVariable('Tab', 'Wallpaper')
  local probe = SKIN:GetMeter('MeterScrollProbe')
  local probeX = probe and probe:GetX() or 0
  local list = {}
  local function take(name, dims)
    local m = SKIN:GetMeter(name)
    if not m or m:GetOption('Group') ~= tab or m:GetOption('LeftMouseUpAction') == '' then return end
    if dims and isDimmed(name) then return end
    list[#list + 1] = { name = name, x = m:GetX() - probeX, y = ScreenY(m) + scrollY, w = m:GetW(), h = m:GetH() }
  end
  for n = 1, 40 do take('MeterVal' .. n, true) end
  for i = 1, #TILES do take('MeterTile' .. i) end
  for i = 1, #WIDGET_TILES do take('MeterWTile' .. i) end
  for i = 1, #COLOR_STYLES do take('MeterCSTile' .. i) end
  for i = 1, CUSTOM_TILE do take('MeterCTile' .. i) end
  for i = 1, 6 do take('MeterCChip' .. i) end
  take('MeterColorGradients'); take('MeterColorSaved')
  table.sort(list, function(a, b)
    if a.y ~= b.y then return a.y < b.y end
    return a.x < b.x
  end)
  return list
end

local function focusedItem()
  if not focusName then return nil end
  for _, item in ipairs(focusable()) do
    if item.name == focusName then return item end
  end
end

-- Draws the outline 3 px outside the focused meter, or hides it when nothing is focused (or the focused row was dimmed)
drawFocus = function()
  local item = focusedItem()
  if not item then focusName = nil end
  SKIN:Bang('!SetVariable', 'FocusOn', item and 1 or 0)
  if item then
    SKIN:Bang('!SetVariable', 'FocusX', item.x - 3)
    SKIN:Bang('!SetVariable', 'FocusY', item.y - 3)
    SKIN:Bang('!SetVariable', 'FocusW', item.w + 6)
    SKIN:Bang('!SetVariable', 'FocusH', item.h + 6)
  end
  SKIN:Bang('!UpdateMeter', 'MeterFocus')
  SKIN:Bang('!Redraw')
end

clearFocus = function()
  if not focusName then return end
  focusName = nil
  drawFocus()
end

-- Scrolls just enough to bring a focused item, with a little room around it, between ViewTop and ViewBottom
local function scrollToItem(item)
  if scrollMax <= 0 then return end
  local room, top, bottom = 10, formula('ViewTop'), formula('ViewBottom')
  local before = scrollY
  if item.y - room - scrollY < top then scrollY = item.y - room - top
  elseif item.y + item.h + room - scrollY > bottom then scrollY = item.y + item.h + room - bottom end
  if scrollY ~= before then applyScroll() end
end

local function moveFocus(dir)
  if ddKey then CloseDropdown() end
  local list = focusable()
  if #list == 0 then return end
  local at = 0
  for i, item in ipairs(list) do
    if item.name == focusName then at = i end
  end
  if at == 0 then at = dir > 0 and 1 or #list else at = (at - 1 + dir) % #list + 1 end
  focusName = list[at].name
  scrollToItem(list[at])
  drawFocus()
end

-- Runs the focused meter's click action, exactly as a click would
local function activateFocus()
  local item = focusedItem()
  if not item then return end
  local click = SKIN:GetMeter(item.name):GetOption('LeftMouseUpAction')
  if click ~= '' then SKIN:Bang(click) end
  drawFocus()
end

function Key(name)
  if editing then return end   -- (the text box has the keys: Loopscape sends none while it is open)
  if pickerChip then
    -- the colour picker: Left and Right change the hue, Up and Down the brightness, Enter or Space uses the colour,
    -- Tab types a code, Esc closes it, any other key closes it and does its own thing
    if name == 'enter' or name == 'space' then PickerUse(); return end
    if name == 'tab' then PickerType(); return end
    if PickerStep(name) then return end
    PickerClose()
    if name == 'escape' then return end
  end
  if name == 'ctrl+tab' then nextTab(1)
  elseif name == 'ctrl+shift+tab' then nextTab(-1)
  elseif name == 'tab' then moveFocus(1)
  elseif name == 'shift+tab' then moveFocus(-1)
  elseif ddKey then listKey(name == 'space' and 'enter' or name)
  elseif name == 'enter' or name == 'space' then activateFocus()
  elseif name == 'escape' then clearFocus()
  else scrollKey(name)
  end
end
