-- Where a widget's view and place are saved: its layout file (@Resources\Layout\<widget>.inc), which updates leave
-- alone, and not its own .ini, which updates replace

local WIDGETS = { 'Clock', 'WiFi', 'NowShowing', 'SunMoon', 'Rain', 'System', 'Calendar' }

local function writeFile(path, text) local f = assert(io.open(path, 'wb')); f:write(text); f:close() end
local function readFile(path) local f = io.open(path, 'rb'); if not f then return nil end local s = f:read('*a'); f:close(); return s end
local function lastWrite(skin, key)
  for i = #skin.written, 1, -1 do if skin.written[i].key == key then return skin.written[i] end end
end

return {
  { 'every widget and the Settings panel have a layout file, and updates ship one', function(t)
    for _, w in ipairs(WIDGETS) do
      local skin = t.load(w)
      local file = skin:variable('LayoutFile') or ''
      t.check(file:match('Layout[\\/]' .. w .. '%.inc$') ~= nil, w .. ': LayoutFile should be @Resources\\Layout\\' .. w .. '.inc, is ' .. file)
    end
    for _, w in ipairs({ 'Settings', unpack(WIDGETS) }) do
      t.check(readFile(t.skins .. '@Resources/Layout/' .. w .. '.inc') ~= nil, 'there is no @Resources\\Layout\\' .. w .. '.inc')
    end
  end },

  { "a saved view and place override the widget's defaults", function(t)
    local path = t.skins .. '@Resources/Layout/Clock.inc'
    local before = readFile(path)
    writeFile(path, '[Variables]\nView=3\nSnapPlace=spot:tl\n')
    local skin = t.load('Clock')
    writeFile(path, before)
    t.check(skin:variable('View') == '3', 'View should come from the layout file (3), is ' .. tostring(skin:variable('View')))
    t.check(skin:variable('SnapPlace') == 'spot:tl', 'SnapPlace should come from the layout file, is ' .. tostring(skin:variable('SnapPlace')))
  end },

  { 'changing the view saves it in the layout file', function(t)
    local skin = t.load('Clock')
    skin:runCode(skin.scripts.measuresnap, 'SetView(1)')
    local w = lastWrite(skin, 'View')
    t.check(w ~= nil and tostring(w.value) == '1', 'SetView(1) should save View=1')
    t.check(w ~= nil and (w.file or ''):match('Layout[\\/]Clock%.inc$') ~= nil, 'View should go to Layout\\Clock.inc, went to ' .. tostring(w and w.file))
  end },

  { "the Settings panel saves its last tab in the panel's layout file", function(t)
    local skin = t.load('Settings')
    skin:runCode(skin.scripts.measuresettings, "ShowTab('Colors')")
    local w = lastWrite(skin, 'Tab')
    t.check(w ~= nil and w.value == 'Colors', 'ShowTab should save Tab=Colors')
    t.check(w ~= nil and (w.file or ''):match('Layout[\\/]Settings%.inc$') ~= nil, 'Tab should go to Layout\\Settings.inc, went to ' .. tostring(w and w.file))
  end },
}
