-- Builds the on-prop previews of ClimbLadder / ClimbRope from the saved .aseprite files. Runs inside Aseprite (run_lua).
-- Required globals: VS_ROOT, VS_CHAR (the prop sprites are read from <VS_CHAR>/../Elevation).
-- Optional globals: VS_DIRS (e.g. { "N" }) limits the facings of the Base previews; VS_SKINS (table of skin names,
-- default all seven) limits the skins, e.g. { "ArcaneMage", ... } rebuilds only the Set previews.
--
-- Outputs (preview only, the prop pixels are never written into the .aseprite sources):
--   preview/onprop/<Clip>_<dir>.gif       Base: character over the tiled prop, 4x, 2 loops while the character rises
--   preview/onprop/<Clip>_N_down.gif      Base: the N clip played in reverse, descending
--   preview/onprop/contact_sheet_onprop.png   Base: every frame of every Climb clip over its prop
--   preview/sets/<Set>/onprop/ClimbLadder_N.gif, ClimbRope_N.gif   each Set (Base module + Set part), N facing, same loop
-- The prop is the repeating section of the shipped *_LowerPart.png tiled over the window, placed with the
-- alignment in climb_props.lua. The preview phase puts the gripped rung (ladder) or knot (rope) under the
-- gripping hand; in game the phase is arbitrary because the climber moves continuously.

local ROOT = assert(VS_ROOT, "VS_ROOT is not set")
assert(VS_CHAR, "VS_CHAR is not set")
local PROPS = dofile(ROOT .. "/tools/climb_props.lua")
local SK = dofile(ROOT .. "/tools/skins.lua")

local FRAME = PROPS.FRAME
local DIRS = VS_DIRS or { "N", "NE", "NW" } -- Climb is back-facing only
local VARIANTS = { "ladder", "rope" }
local W, H, Y0 = 96, 128, 44      -- GIF window (px) and the frame row of the character canvas at loop start
local LOOPS = 2
local GIF_SCALE = 4
local GIF_DELAY = 1 / 12
local BG = Color { r = 34, g = 34, b = 40, a = 255 }

-- phase = frame row where a rung / knot starts. Ladder: under the top of the gripping hand. Rope: one row below
-- the top of the hand, so the knot sits across the middle of the 4 hand rows.
local function phaseFor(variant, charRow)
  local P = PROPS[variant]
  if variant == "ladder" then return P.handTop + charRow end
  return P.handTop + charRow + 1
end

local want = {}
for _, name in ipairs(VS_SKINS or (function() local t = {} for _, k in ipairs(SK.SKINS) do t[#t + 1] = k.name end return t end)()) do want[name] = true end

-- one window frame: dark background, tiled prop, character at row cy
local function windowFrame(variant, char, cy, phase)
  local img = Image(W, H, ColorMode.RGB)
  img:clear(BG)
  img:drawImage(PROPS.tile(PROPS[variant], W, H, phase), Point(0, 0))
  img:drawImage(char, Point(0, cy))
  return img
end

local function saveGif(frames, path)
  local sprite = Sprite(W, H, ColorMode.RGB)
  for _ = 2, #frames do sprite:newEmptyFrame() end
  for i = 1, #frames do sprite.frames[i].duration = GIF_DELAY end
  local starter = sprite.layers[1]
  local layer = sprite:newLayer()
  layer.name = "onprop"
  for i = 1, #frames do sprite:newCel(layer, i, frames[i], Point(0, 0)) end
  sprite:deleteLayer(starter)
  app.sprite = sprite
  app.command.SpriteSize { ui = false, width = W * GIF_SCALE, height = H * GIF_SCALE, method = "nearest" }
  sprite:saveAs(path)
  sprite:close()
end

app.fs.makeAllDirectories(ROOT .. "/preview/onprop")
local sheets = {} -- [clip_dir] = { frames = Base composites }

for _, variant in ipairs(VARIANTS) do
  local P = PROPS[variant]
  for _, dir in ipairs(DIRS) do
    local name = P.clip .. "_" .. dir
    local sprite = assert(Sprite { fromFile = ROOT .. "/aseprite/" .. name .. ".aseprite" }, "cannot open " .. name)
    for _, skin in ipairs(SK.SKINS) do
      local isBase = SK.isBase(skin)
      -- Base: every facing (and the contact sheet); Sets: the N facing only
      if want[skin.name] and (isBase or dir == "N") then
        local comps = {}
        for f = 1, PROPS.FRAMES do comps[f] = SK.compositeOf(sprite, f, skin.name) end
        if isBase then sheets[name] = comps end

        local phase = phaseFor(variant, Y0)
        local seq = {}
        for t = 0, LOOPS * PROPS.FRAMES - 1 do
          seq[#seq + 1] = windowFrame(variant, comps[(t % PROPS.FRAMES) + 1], Y0 - PROPS.cum(P, t), phase)
        end
        local folder = isBase and (ROOT .. "/preview/onprop") or (ROOT .. "/preview/sets/" .. skin.name .. "/onprop")
        app.fs.makeAllDirectories(folder)
        saveGif(seq, folder .. "/" .. name .. ".gif")

        if isBase and dir == "N" then
          -- descent: the same clip in reverse, moving down (time reversal keeps every grip fixed on the prop)
          local down = {}
          for i = #seq, 1, -1 do down[#down + 1] = seq[i] end
          saveGif(down, folder .. "/" .. name .. "_down.gif")
        end
        print("onprop " .. skin.name .. " " .. name .. " saved")
      end
    end
    sprite:close()
  end
end

-- contact sheet: character fixed in the cell, the prop scrolls down by the rise of each frame
if not VS_DIRS and want.Base then
  local WIN_X, WIN_Y, WIN_W, WIN_H = 24, 14, 48, 56
  local SCALE, GAP, GROUP_GAP, COLUMNS = 3, 2, 8, 8
  local CW, CH = WIN_W * SCALE, WIN_H * SCALE
  local rows = #VARIANTS * #DIRS
  local width = COLUMNS * (CW + GAP) - GAP
  local height = rows * (CH + GAP) - GAP + (#VARIANTS - 1) * GROUP_GAP
  local sheet = Image(width, height, ColorMode.RGB)
  sheet:clear(Color { r = 10, g = 10, b = 12, a = 255 })
  local row = 0
  for vi, variant in ipairs(VARIANTS) do
    local P = PROPS[variant]
    for _, dir in ipairs(DIRS) do
      local comps = sheets[P.clip .. "_" .. dir]
      local y0 = row * (CH + GAP) + (vi - 1) * GROUP_GAP
      for f = 0, PROPS.FRAMES - 1 do
        local x0 = f * (CW + GAP)
        local cy = 0
        local win = Image(FRAME, FRAME, ColorMode.RGB)
        win:clear(BG)
        win:drawImage(PROPS.tile(P, FRAME, FRAME, phaseFor(variant, cy) + PROPS.cum(P, f)), Point(0, 0))
        win:drawImage(comps[f + 1], Point(0, cy))
        for y = 0, WIN_H - 1 do
          for x = 0, WIN_W - 1 do
            local c = win:getPixel(WIN_X + x, WIN_Y + y)
            for sy = 0, SCALE - 1 do
              for sx = 0, SCALE - 1 do sheet:drawPixel(x0 + x * SCALE + sx, y0 + y * SCALE + sy, c) end
            end
          end
        end
      end
      row = row + 1
    end
  end
  sheet:saveAs(ROOT .. "/preview/onprop/contact_sheet_onprop.png")
  print("onprop contact sheet " .. width .. "x" .. height .. " saved")
end
