-- The Settings panel's keyboard handling (settings.lua Key, called by Loopscape.exe's SettingsKeys.cs): scrolling, the
-- open list's keys, and the outline Tab moves from button to button

local TABS = { 'Wallpaper', 'Colors', 'Rotation', 'Widgets', 'Config', 'Look', 'Profiles', 'Credits' }

local function panel(t)
  local skin = t.load('Settings')
  skin:runCode(skin.scripts.measuresettings, "ShowTab('Wallpaper')")
  return skin
end
local function run(skin, code) skin:runCode(skin.scripts.measuresettings, code) end
local function var(skin, name) return skin:variable(name) end
local function num(skin, name) return tonumber(var(skin, name)) or 0 end
local function listOpen(skin) return not skin.meters.ddback:hidden() end

-- The first row whose value opens a list (a setting with more than two options), as its click would
local function openAList(skin)
  for _, sec in ipairs(skin.order) do
    local click = skin:option(sec.name, 'LeftMouseUpAction') or ''
    local var = click:match("Next%('([%w_]+)'%)")
    if var then
      skin:action(click, sec.name)
      if listOpen(skin) then return var end
    end
  end
end

-- The meter the focus outline is drawn around (3 px outside it), found by its position
local function focused(skin)
  if num(skin, 'FocusOn') ~= 1 then return nil end
  local x, y = num(skin, 'FocusX') + 3, num(skin, 'FocusY') + 3
  local group = 'Tab' .. var(skin, 'Tab')
  for _, sec in ipairs(skin.order) do
    local m = skin.meters[sec.name:lower()]
    if m and m:GetOption('Group') == group and (skin:option(sec.name, 'LeftMouseUpAction') or '') ~= ''
        and m:GetX() == x and m:GetY() == y then
      return sec.name
    end
  end
end

-- A tab taller than the panel, shown. Every tab fits the real panel, so to test scrolling, `shrink` cuts the view
-- down to 300 px first (settings.lua reads ViewBottom each time it works out how far a tab can scroll).
local function tallTab(skin, shrink)
  if shrink then skin:setVariable('ViewBottom', '300') end
  for _, tab in ipairs(TABS) do
    run(skin, "ShowTab('" .. tab .. "')")
    if num(skin, 'ScrollOn') == 1 then return tab end
  end
end

return {
  { 'Ctrl+Tab and Ctrl+Shift+Tab move through the tabs, wrapping around', function(t)
    local skin = panel(t)
    for i = 2, #TABS do
      run(skin, "Key('ctrl+tab')")
      t.check(var(skin, 'Tab') == TABS[i], 'Ctrl+Tab should show ' .. TABS[i] .. ', shows ' .. tostring(var(skin, 'Tab')))
    end
    run(skin, "Key('ctrl+tab')")
    t.check(var(skin, 'Tab') == TABS[1], 'Ctrl+Tab on the last tab should wrap to the first')
    run(skin, "Key('ctrl+shift+tab')")
    t.check(var(skin, 'Tab') == TABS[#TABS], 'Ctrl+Shift+Tab on the first tab should wrap to the last')
  end },

  { 'every tab fits in the panel (there is no scroll bar to show what is below)', function(t)
    local tab = tallTab(panel(t))
    t.check(tab == nil, tostring(tab) .. ' is taller than the panel: only the mouse wheel would reach its last rows')
  end },

  { 'every widget card has a picture, and On / Off follows its setting', function(t)
    local skin = panel(t)
    run(skin, "ShowTab('Widgets')")
    local here = (debug.getinfo(1, 'S').source:match('^@(.*)[/\\]') or '.')
    for i = 1, 7 do
      local img = skin:option('MeterWPic' .. i, 'ImageName') or ''
      local name = img:match('WidgetPreviews\\(.+)$')
      local f = name and io.open(here .. '/../Loopscape/@Resources/WidgetPreviews/' .. name, 'rb')
      t.check(f ~= nil, 'card ' .. i .. ': no picture at ' .. img)
      if f then f:close() end
      local state = skin:option('MeterWState' .. i, 'Text')
      local before = state
      run(skin, 'ToggleWidget(' .. i .. ')')
      state = skin:option('MeterWState' .. i, 'Text')
      t.check(state ~= before and (state == 'On' or state == 'Off'), 'card ' .. i .. ': clicking should flip On / Off, shows ' .. tostring(state))
      run(skin, 'ToggleWidget(' .. i .. ')')
    end
  end },

  { 'a widget card shows the view its widget is in', function(t)
    local skin = panel(t)
    local here = (debug.getinfo(1, 'S').source:match('^@(.*)[/\\]') or '.')
    run(skin, "WidgetAt('Clock', 35, 70, 3)")
    run(skin, "ShowTab('Widgets')")
    local img = skin:option('MeterWPic1', 'ImageName') or ''
    t.check(img:match('WidgetPreviews\\Clock%-3%.png$') ~= nil, 'the Clock in its Time only view should show Clock-3.png, shows ' .. img)
    local f = io.open(here .. '/../Loopscape/@Resources/WidgetPreviews/Clock-3.png', 'rb')
    t.check(f ~= nil, 'there is no Clock-3.png'); if f then f:close() end
    run(skin, "WidgetAt('Clock', 35, 70, 0)")
    run(skin, "ShowTab('Widgets')")
    img = skin:option('MeterWPic1', 'ImageName') or ''
    t.check(img:match('WidgetPreviews\\Clock%.png$') ~= nil, 'back in the Full view it should show Clock.png, shows ' .. img)
  end },

  { 'the arrows, Page Up/Down, Home and End scroll within the tab', function(t)
    local skin = panel(t)
    local tall = tallTab(skin, true)
    t.check(tall ~= nil, 'no tab scrolls even in a 300 px view, so this test tests nothing')
    if not tall then return end
    t.check(num(skin, 'ScrollY') == 0, 'a tab should open at its top')
    run(skin, "Key('down')")
    local row = num(skin, 'ScrollY')
    t.check(row > 0, 'Down should scroll down')
    run(skin, "Key('up')")
    t.check(num(skin, 'ScrollY') == 0, 'Up should scroll back up')
    run(skin, "Key('up')")
    t.check(num(skin, 'ScrollY') == 0, 'Up at the top should stay at the top')
    run(skin, "Key('pagedown')")
    t.check(num(skin, 'ScrollY') > row, 'Page Down should scroll further than a row')
    run(skin, "Key('end')")
    local bottom = num(skin, 'ScrollY')
    run(skin, "Key('down')")
    t.check(num(skin, 'ScrollY') == bottom, 'Down at the bottom should stay at the bottom')
    run(skin, "Key('pageup')"); run(skin, "Key('home')")
    t.check(num(skin, 'ScrollY') == 0, 'Home should scroll to the top')
    run(skin, "Key('ctrl+tab')"); run(skin, "Key('ctrl+shift+tab')")
    t.check(num(skin, 'ScrollY') == 0, 'switching tabs should start the tab at its top')
  end },

  { 'in an open list the arrows move the light, Enter picks and Esc closes', function(t)
    local skin = panel(t)
    local found
    for _, tab in ipairs(TABS) do
      run(skin, "ShowTab('" .. tab .. "')")
      found = openAList(skin)
      if found then break end
    end
    t.check(found ~= nil, 'no row opens a list')
    if not found then return end
    local lit = function()
      for i = 1, 8 do
        if var(skin, 'DDBase' .. i) == var(skin, 'ColorPillHover') then return i end
      end
    end
    run(skin, "Key('home')")
    t.check(lit() == 1, 'Home should light the first item')
    run(skin, "Key('down')")
    t.check(lit() == 2, 'Down should light the second item')
    run(skin, "Key('up')"); run(skin, "Key('up')")
    t.check(lit() == 1, 'Up should stop at the first item')
    t.check(num(skin, 'ScrollY') == 0, 'the keys in an open list should not scroll the rows')
    run(skin, "Key('escape')")
    t.check(not listOpen(skin), 'Esc should close the list')

    openAList(skin)
    run(skin, "Key('end')"); run(skin, "Key('enter')")
    t.check(not listOpen(skin), 'Enter should pick the lit item and close the list')
  end },

  { 'Tab and Shift+Tab move the outline through every button and tile in reading order, wrapping around', function(t)
    local skin = panel(t)
    for _, tab in ipairs(TABS) do
      run(skin, "ShowTab('" .. tab .. "')")
      t.check(num(skin, 'FocusOn') == 0, tab .. ': a tab should open with nothing outlined')
      local seen, order, lastY = {}, {}, -1
      for _ = 1, 60 do
        run(skin, "Key('tab')")
        local name = focused(skin)
        t.check(name ~= nil, tab .. ': after Tab the outline should be around a button or tile')
        if not name or seen[name] then break end
        seen[name] = true; order[#order + 1] = name
        local y = skin.meters[name:lower()]:GetY()
        t.check(y >= lastY, tab .. ': Tab should go top to bottom, but ' .. name .. ' is above the one before it')
        lastY = y
      end
      t.check(#order > 0, tab .. ': Tab outlines nothing')
      t.check(focused(skin) == order[1], tab .. ': Tab after the last one should wrap to the first')
      run(skin, "Key('shift+tab')")
      t.check(focused(skin) == order[#order], tab .. ': Shift+Tab from the first should wrap to the last')
      run(skin, "Key('shift+tab')")
      if #order > 1 then t.check(focused(skin) == order[#order - 1], tab .. ': Shift+Tab should go back one') end
      run(skin, "Key('escape')")
      t.check(num(skin, 'FocusOn') == 0, tab .. ': Esc should take the outline away')
    end
  end },

  { 'Enter and Space do what a click on the outlined button does', function(t)
    local skin = panel(t)
    local tested = 0
    for _, tab in ipairs(TABS) do
      run(skin, "ShowTab('" .. tab .. "')")
      for _ = 1, 60 do
        run(skin, "Key('tab')")
        local name = focused(skin)
        local v = name and (skin:option(name, 'LeftMouseUpAction') or ''):match("Next%('([%w_]+)'%)")
        if v then
          local before = var(skin, v)
          run(skin, "Key('space')")
          if listOpen(skin) then
            run(skin, "Key('escape')")
            t.check(not listOpen(skin), tab .. ': Esc should close the list Space opened')
          else
            t.check(var(skin, v) ~= before, tab .. ': Space on ' .. name .. ' should change ' .. v)
            run(skin, "Key('enter')")
            t.check(var(skin, v) == before, tab .. ': Enter on ' .. name .. ' should change ' .. v .. ' back')
          end
          t.check(focused(skin) == name, tab .. ': the outline should stay on ' .. name)
          tested = tested + 1
          break
        end
      end
    end
    t.check(tested >= 3, 'only ' .. tested .. ' tab(s) have a setting to try Enter and Space on')
  end },

  { 'the outline scrolls into view, and switching tabs or opening a list leaves it where it should be', function(t)
    local skin = panel(t)
    local tall = tallTab(skin, true)
    t.check(tall ~= nil, 'no tab scrolls even in a 300 px view, so this test tests nothing')
    if not tall then return end
    run(skin, "Key('shift+tab')")
    local y, h = num(skin, 'FocusY') - num(skin, 'ScrollY'), num(skin, 'FocusH')
    t.check(num(skin, 'ScrollY') > 0, 'Shift+Tab to the last button should scroll down to it')
    t.check(y + h <= skin:formula('(#ViewBottom#)', 'test'), 'the last button should be above the bottom of the view')
    run(skin, "Key('tab')")
    t.check(num(skin, 'ScrollY') == 0 or num(skin, 'FocusY') - num(skin, 'ScrollY') >= skin:formula('(#ViewTop#)', 'test'),
      'Tab back to the first button should scroll up to it')
    run(skin, "Key('ctrl+tab')")
    t.check(num(skin, 'FocusOn') == 0, 'switching tabs should take the outline away')

    for _, tab in ipairs(TABS) do
      run(skin, "ShowTab('" .. tab .. "')")
      if openAList(skin) then break end
    end
    if listOpen(skin) then
      run(skin, "Key('tab')")
      t.check(not listOpen(skin), 'Tab should close an open list')
      t.check(focused(skin) ~= nil, 'Tab with a list open should still outline a button')
    end
  end },

  { 'the keys do nothing while a text box is open', function(t)
    local skin = panel(t)
    run(skin, "ShowTab('Config')")
    run(skin, "EditCity()")
    local tab = var(skin, 'Tab')
    run(skin, "Key('ctrl+tab')")
    t.check(var(skin, 'Tab') == tab, 'Ctrl+Tab should not switch tabs while typing')
  end },

  { 'Colors tab: before Loopscape has listed the colours, Custom starts from the original ones', function(t)
    local skin = panel(t)
    local function chosen(style) return (var(skin, 'WallColors') or ''):match(style .. ':([%w%-]+)') end
    run(skin, "ShowTab('Colors')")
    run(skin, 'PickColorStyle(2)')   -- riso: grey steps would be black paper, on which no ink prints
    run(skin, 'PickColor(8)')   -- Custom (after the seven presets)
    t.check(chosen('riso') == 'custom-f5f0e3-f5437d-0c8491', 'riso Custom should start from the original colours, got ' .. tostring(chosen('riso')))
  end },

  { 'Colors tab: Custom keeps colours of your own, typed into its chips, and broken ones fall back', function(t)
    local skin = panel(t)
    local function shown(name) return not skin.meters[name:lower()]:hidden() end
    local function chosen(style) return (var(skin, 'WallColors') or ''):match(style .. ':([%w%-]+)') end
    -- the list Loopscape writes (ColorVariants.cs WriteList), cut down to a few options
    local dir = skin.sandbox .. '/Home/Loopscape/colors'
    os.execute("mkdir -p '" .. dir .. "'")
    local f = assert(io.open(dir .. '/colors.txt', 'w'))
    f:write('; Colour options\n',
      'halftone|original|Original|#051A4D,#0F52A6,#EDF2E0|#030408,#03050F,#051A4D,#0F52A6,#73B3E0,#EDF2E0\n',
      'halftone|ember|Ember|#4A0D06,#B8360F,#FBE7C6|#050302,#0A0503,#4A0D06,#B8360F,#F29A3A,#FBE7C6\n',
      'riso|original|Original|#F5F0E3,#F5428C,#0C82A3|#F5F0E3,#F5428C,#0C82A3\n',
      'moon|original|Original|#030408,#4D5C8F,#F2F0DB|#030408,#4D5C8F,#F2F0DB\n')
    f:close()
    run(skin, "ShowTab('Colors')")
    run(skin, 'PickColorStyle(1)')   -- halftone: a background and five dot colours
    t.check(not shown('MeterCChip1'), 'the chips should be hidden until Custom is picked')
    run(skin, 'PickColor(8)')   -- Custom (after the seven presets)
    local id = chosen('halftone') or ''
    t.check(id:match('^custom%-%x%x%x%x%x%x' .. string.rep('%-%x%x%x%x%x%x', 5) .. '$') ~= nil,
      'Custom should store six hex codes for halftone, stored ' .. id)
    for k = 1, 6 do t.check(shown('MeterCChip' .. k), 'chip ' .. k .. ' should show while Custom is chosen') end
    t.check(var(skin, 'WallCustomColors'):find(id, 1, true) ~= nil, 'the custom colours should be kept in WallCustomColors')

    -- type a colour into the second chip, as the text box would
    for _, typed in ipairs({ { 'teal', '12a4a4' }, { '#F80', 'ff8800' }, { '10, 20, 30', '0a141e' } }) do
      run(skin, "EditField('chip2')")
      skin:setVariable('TextInput', typed[1])
      run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
      local second = (chosen('halftone') or ''):match('^custom%-%x+%-(%x+)')
      t.check(second == typed[2], 'typing ' .. typed[1] .. ' should set the second colour to ' .. typed[2] .. ', not ' .. tostring(second))
    end
    local before = chosen('halftone')
    run(skin, "EditField('chip2')")
    skin:setVariable('TextInput', 'not a colour')
    run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
    t.check(chosen('halftone') == before, 'something that is not a colour should change nothing')

    -- a preset, then Custom again: the custom colours come back
    run(skin, 'PickColor(2)')
    t.check(not shown('MeterCChip1'), 'the chips should hide for a preset')
    run(skin, 'PickColor(8)')   -- Custom (after the seven presets)
    t.check(chosen('halftone') == before, 'picking Custom again should bring back the last custom colours')

    -- riso has three colours; a broken value shows the original colours' tile lit and no chips
    run(skin, 'PickColorStyle(2)')
    run(skin, 'PickColor(8)')   -- Custom (after the seven presets)
    t.check((chosen('riso') or ''):match('^custom%-%x+%-%x+%-%x+$') ~= nil, 'riso custom should have three colours')
    t.check(not shown('MeterCChip4'), 'riso should show only three chips')
    skin:setVariable('WallColors', 'halftone:custom-040208-08040f-2a0f52-7a32b0-e08ad0-fbe8f0!,riso:custom-123456,moon:original')
    run(skin, 'PickColorStyle(1)')
    t.check(not shown('MeterCChip1'), 'broken custom colours should not show chips')
    t.check(var(skin, 'CTileBase1') == var(skin, 'ColorSel'), 'broken custom colours should light Original')
  end },

  { 'Colors tab: the colour picker, ready-made gradients and saved colour sets', function(t)
    local skin = panel(t)
    local function shown(name) return not skin.meters[name:lower()]:hidden() end
    local function chosen(style) return (var(skin, 'WallColors') or ''):match(style .. ':([%w%-]+)') end
    local dir = skin.sandbox .. '/Home/Loopscape/colors'
    os.execute("mkdir -p '" .. dir .. "'")
    local f = assert(io.open(dir .. '/colors.txt', 'w'))
    f:write('; Colour options\n',
      'halftone|original|Original|#051A4D,#0F52A6,#EDF2E0|#030408,#03050F,#051A4D,#0F52A6,#73B3E0,#EDF2E0\n',
      'riso|original|Original|#F5F0E3,#F5428C,#0C82A3|#F5F0E3,#F5428C,#0C82A3\n',
      'moon|original|Original|#030408,#4D5C8F,#F2F0DB|#030408,#4D5C8F,#F2F0DB\n')
    f:close()
    run(skin, "ShowTab('Colors')")
    run(skin, 'PickColorStyle(1)')
    t.check(shown('MeterColorGradients') and shown('MeterColorSaved'), 'Gradients and Saved colours should show for halftone')
    run(skin, 'PickColor(8)')   -- Custom (after the seven presets)

    -- the picker: opens on a chip at its colour, a click in the square and on the strip, Use puts it on the chip
    run(skin, 'PickerOpen(2)')
    t.check(shown('PickerSquare') and shown('PickerUse'), 'a click on a chip should open the colour picker')
    run(skin, 'PickerHue(60)')      -- a third of the way: green
    run(skin, 'PickerSV(180,0)')    -- top right: full colour
    t.check(skin:option('PickerHexText', 'Text') == '#00FF00', 'the picker should show #00FF00, shows ' .. tostring(skin:option('PickerHexText', 'Text')))
    local before = chosen('halftone')
    t.check(before:match('^custom%-%x+%-(%x+)') ~= '00ff00', 'the colour should not change before Use')
    run(skin, 'PickerUse()')
    t.check(not shown('PickerSquare'), 'Use should close the picker')
    t.check((chosen('halftone') or ''):match('^custom%-%x+%-(%x+)') == '00ff00', 'Use should set the second colour to 00ff00, set ' .. tostring(chosen('halftone')))
    run(skin, 'PickerOpen(1)'); run(skin, "Key('escape')")
    t.check(not shown('PickerSquare'), 'Esc should close the picker')
    run(skin, 'PickerOpen(1)'); run(skin, 'PickerType()')
    t.check(not shown('PickerSquare'), 'Type a code should close the picker for the text box')
    run(skin, 'EndEdit()')
    -- by keyboard: arrows change the colour, Enter uses it, Tab goes to the text box
    local keyed = chosen('halftone')
    run(skin, 'PickerOpen(3)')
    local start = var(skin, 'PickerNew')
    run(skin, "Key('right')")
    t.check(var(skin, 'PickerNew') ~= start, 'the right arrow should change the colour in the picker')
    run(skin, "Key('enter')")
    t.check(not shown('PickerSquare'), 'Enter should close the picker')
    t.check(chosen('halftone') ~= keyed, 'Enter should put the new colour on the chip')
    run(skin, 'PickerOpen(1)'); run(skin, "Key('tab')")
    t.check(not shown('PickerSquare'), 'Tab should go from the picker to the text box')
    run(skin, 'EndEdit()')
    -- the tiles under the picker or a list don't react: no lit tile, no preview, no pick
    local tilesBefore, under = chosen('halftone'), var(skin, 'CTileBase1')
    run(skin, 'PickerOpen(1)')
    run(skin, 'ColorHover(1)')
    t.check(var(skin, 'CTileBase1') == under, 'a tile under the picker should not light up')
    run(skin, 'PickColor(1)'); run(skin, 'PickColorStyle(2)')
    t.check(chosen('halftone') == tilesBefore and shown('PickerSquare'), 'a click on a tile under the picker should do nothing')
    run(skin, 'PickerClose()')
    run(skin, 'ColorGradients()'); run(skin, 'ColorHover(1)')
    t.check(var(skin, 'CTileBase1') == under, 'a tile under the Gradients list should not light up')
    run(skin, 'CloseDropdown()'); run(skin, 'ColorHover(1)')
    t.check(var(skin, 'CTileBase1') == var(skin, 'ColorTileHover'), 'with nothing open, the tile should light up again')
    run(skin, 'ColorHover(0)')

    -- a gradient fills every chip, for each style its own number of colours
    run(skin, 'ColorGradients()')
    t.check(listOpen(skin), 'Gradients should open a list')
    t.check(shown('DDSw1'), 'each gradient should show its colours')
    run(skin, 'PickDropdown(7)')   -- Mono
    t.check(chosen('halftone') == 'custom-0a0a0a-141414-666666-999999-cccccc-ffffff', 'Mono should fill the six chips, got ' .. tostring(chosen('halftone')))
    run(skin, 'PickColorStyle(2)')
    run(skin, 'ColorGradients()'); run(skin, 'PickDropdown(1)')   -- Sunset
    t.check(chosen('riso') == 'custom-fff1e0-e0503a-5a1a6b', 'Sunset should fill riso\'s three chips, got ' .. tostring(chosen('riso')))
    -- riso's inks can only darken the paper: every gradient's inks print, and an ink lighter than the paper gets a note
    local function note() return skin:option('MeterColorCustomNote', 'Text') or '' end
    for i = 1, 8 do
      run(skin, 'ColorGradients()'); run(skin, 'PickDropdown(' .. i .. ')')
      t.check(not note():find('paper,', 1, true), 'gradient ' .. i .. ' should print both inks on riso (' .. tostring(chosen('riso')) .. '): ' .. note())
    end
    t.check(chosen('riso') == 'custom-fff0f8-ff71ce-01cdfe', 'the last gradient should be Vaporwave, got ' .. tostring(chosen('riso')))
    run(skin, "EditField('chip1')"); skin:setVariable('TextInput', '1a0533')
    run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
    t.check(note():find("Ink 1 is no darker than the paper, so it won't show", 1, true) ~= nil, 'dark paper should get the note that ink 1 does not show, note: ' .. note())
    run(skin, "EditField('chip1')"); skin:setVariable('TextInput', '808080')
    run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
    run(skin, "EditField('chip2')"); skin:setVariable('TextInput', 'ff0000')
    run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
    t.check(note():find('Ink 1 is lighter than the paper in part, so it prints darker', 1, true) ~= nil, 'red on grey should get the note that ink 1 prints darker, note: ' .. note())
    run(skin, "EditField('chip1')"); skin:setVariable('TextInput', 'ffffff')
    run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
    t.check(not note():find('paper,', 1, true), 'white paper should clear the note, note: ' .. note())
    run(skin, 'ColorGradients()'); run(skin, 'PickDropdown(1)')   -- Sunset again, for the saved colours below

    -- saved colours: save, change, load back, delete; in their own file, so a widget profile does not overwrite them
    run(skin, 'ColorSaved()'); run(skin, 'PickDropdown(1)')
    skin:setVariable('TextInput', 'Warm, | dusk')
    run(skin, 'FieldEntered()'); run(skin, 'EndEdit()')
    local sets = io.open(var(skin, '@') .. 'ColorSets.txt', 'r')
    local text = sets and sets:read('*a') or ''
    if sets then sets:close() end
    t.check(text:find('riso|custom-fff1e0-e0503a-5a1a6b|Warm dusk', 1, true) ~= nil, 'the set should be saved with its name, file: ' .. text)
    run(skin, 'ColorGradients()'); run(skin, 'PickDropdown(7)')   -- Mono
    run(skin, 'ColorSaved()')
    t.check(skin:option('DDItem2', 'Text') == 'Warm dusk', 'the saved set should be listed, item 2 is ' .. tostring(skin:option('DDItem2', 'Text')))
    run(skin, 'PickDropdown(2)')
    t.check(chosen('riso') == 'custom-fff1e0-e0503a-5a1a6b', 'loading the set should bring its colours back')
    run(skin, 'ColorSaved()'); run(skin, 'PickDropdownAlt(2)')
    t.check(listOpen(skin) and shown('DDItem1') and not shown('DDItem2'), 'a right-click should delete the set and show the list again')
    run(skin, 'CloseDropdown()')
  end },
}
