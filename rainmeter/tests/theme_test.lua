-- Adaptive text colour: the widgets read the colours Loopscape writes to bgtheme.txt

local function writeFile(path, text) local f = assert(io.open(path, 'wb')); f:write(text); f:close() end

-- Whether a bang since bang number `from` set a colour that starts with `rgb`
local function setColour(skin, from, rgb)
  for i = from + 1, #skin.bangs do
    local b = skin.bangs[i]
    if (b[1] or ''):lower() == '!setoption' and tostring(b[4] or ''):find(rgb, 1, true) == 1 then return true end
  end
  return false
end

return {
  { 'a widget applies new colours from bgtheme.txt, and the same file again changes nothing', function(t)
    local skin = t.load('Clock')
    local theme = t.skins .. '../../Local/Loopscape/bgtheme.txt'
    local function write(rgb)
      writeFile(theme, 'mode=contrast\r\nW|Loopscape\\Clock|text=' .. rgb .. '|pill=0,0,0,90|shadow=0,0,0,120\r\n')
    end
    write('11,22,33')
    local from = #skin.bangs
    skin:runCode(skin.scripts.measuresnap, 'ThemeNow()')
    t.check(setColour(skin, from, '11,22,33'), 'the colours in bgtheme.txt should be applied')

    from = #skin.bangs
    skin:runCode(skin.scripts.measuresnap, 'ThemeNow()')
    t.check(not setColour(skin, from, '11,22,33'), 'reading the same bgtheme.txt again should not apply the colours again')

    write('44,55,66')
    from = #skin.bangs
    skin:runCode(skin.scripts.measuresnap, 'ThemeNow()')
    t.check(setColour(skin, from, '44,55,66'), 'changed colours in bgtheme.txt should be applied')
  end },
}
