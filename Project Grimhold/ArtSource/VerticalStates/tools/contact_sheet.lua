-- Builds the contact sheets and the overview from the saved .aseprite files. Runs inside Aseprite (run_lua).
-- Required globals: VS_ROOT, VS_CHAR (read by skins.lua).
-- Optional globals: VS_SKINS (table of skin names for the contact sheets; default all seven; the overview is then skipped
-- unless VS_OVERVIEW is true), VS_OVERVIEW_ONLY (true: build only the overview). Split the run if run_lua times out.
--
-- Outputs:
--   preview/contact_sheet.png                 Base
--   preview/sets/contact_sheet_<Set>.png      each Set (Base module + Set part, per module)
--   preview/sets/overview.png                 one frame of each clip for the seven skins side by side
--                                             rows ClimbLadder_N f4, ClimbRope_N f4, Fall_S f1, Land_S f2;
--                                             columns Base, ArcaneMage, ArmyRanger, FireMage, ForestRanger, HeavyArmor, LightArmor
-- Sheet rows: ClimbLadder N,NE,NW, ClimbRope N,NE,NW (Climb is back-facing only), Fall S,N,SE,NE,SW,NW, then Land (same order).
-- Columns: frames 1..8.
-- Each cell is the 40x52 window at (28,16) of the 96x96 frame, scaled 3x (nearest). The flat
-- background is a review aid only; it is not part of any sprite (the props are in onprop/contact_sheet_onprop.png).

local ROOT = assert(VS_ROOT, "VS_ROOT is not set")
local SK = dofile(ROOT .. "/tools/skins.lua")
local FRAME = 96
local DIRS = { "S", "N", "SE", "NE", "SW", "NW" }
local CLIMB_DIRS = { "N", "NE", "NW" }
local ANIMS = { { "ClimbLadder", 8, CLIMB_DIRS }, { "ClimbRope", 8, CLIMB_DIRS }, { "Fall", 4, DIRS }, { "Land", 6, DIRS } }
local WIN_X, WIN_Y, WIN_W, WIN_H = 28, 16, 40, 52
local SCALE, GAP, GROUP_GAP, COLUMNS = 3, 2, 8, 8
local CELL_W, CELL_H = WIN_W * SCALE, WIN_H * SCALE

local BG = Color { r = 60, g = 60, b = 70, a = 255 }
local BG_UNUSED = Color { r = 24, g = 24, b = 30, a = 255 }
local BG_PAGE = Color { r = 10, g = 10, b = 12, a = 255 }

local want = {}
for _, name in ipairs(VS_SKINS or (function() local t = {} for _, k in ipairs(SK.SKINS) do t[#t + 1] = k.name end return t end)()) do want[name] = true end

local function blit(sheet, img, x0, y0, scale)
  for y = 0, WIN_H - 1 do
    for x = 0, WIN_W - 1 do
      local c = img:getPixel(WIN_X + x, WIN_Y + y)
      if app.pixelColor.rgbaA(c) ~= 0 then
        for sy = 0, scale - 1 do
          for sx = 0, scale - 1 do sheet:drawPixel(x0 + x * scale + sx, y0 + y * scale + sy, c) end
        end
      end
    end
  end
end

local function fill(sheet, x0, y0, w, h, color)
  for y = 0, h - 1 do
    for x = 0, w - 1 do sheet:drawPixel(x0 + x, y0 + y, color) end
  end
end

local rows = 0
for _, anim in ipairs(ANIMS) do rows = rows + #anim[3] end
local width = COLUMNS * (CELL_W + GAP) - GAP
local height = rows * (CELL_H + GAP) - GAP + (#ANIMS - 1) * GROUP_GAP

-- sprites are opened once; frames are composited per skin
local sprites = {}
for _, anim in ipairs(ANIMS) do
  for _, dir in ipairs(anim[3]) do
    local name = anim[1] .. "_" .. dir
    sprites[name] = assert(Sprite { fromFile = ROOT .. "/aseprite/" .. name .. ".aseprite" }, "cannot open " .. name)
  end
end

for _, skin in ipairs(SK.SKINS) do
  if want[skin.name] and not VS_OVERVIEW_ONLY then
    local sheet = Image(width, height, ColorMode.RGB)
    sheet:clear(BG_PAGE)
    local row = 0
    for animIndex, anim in ipairs(ANIMS) do
      for _, dir in ipairs(anim[3]) do
        local sprite = sprites[anim[1] .. "_" .. dir]
        local y0 = row * (CELL_H + GAP) + (animIndex - 1) * GROUP_GAP
        for col = 0, COLUMNS - 1 do
          local x0 = col * (CELL_W + GAP)
          local used = col < anim[2]
          fill(sheet, x0, y0, CELL_W, CELL_H, used and BG or BG_UNUSED)
          if used then blit(sheet, SK.compositeOf(sprite, col + 1, skin.name), x0, y0, SCALE) end
        end
        row = row + 1
      end
    end
    local out
    if SK.isBase(skin) then
      out = ROOT .. "/preview/contact_sheet.png"
    else
      app.fs.makeAllDirectories(ROOT .. "/preview/sets")
      out = ROOT .. "/preview/sets/contact_sheet_" .. skin.name .. ".png"
    end
    sheet:saveAs(out)
    print("contact sheet " .. skin.name .. " " .. width .. "x" .. height .. " saved")
  end
end

-- overview: one representative frame per clip, every skin side by side
if VS_OVERVIEW_ONLY or VS_OVERVIEW or not VS_SKINS then
  local PICKS = { { "ClimbLadder_N", 4 }, { "ClimbRope_N", 4 }, { "Fall_S", 1 }, { "Land_S", 2 } }
  local OS, OGAP = 4, 4
  local ow, oh = OS * WIN_W, OS * WIN_H
  local sheet = Image(#SK.SKINS * (ow + OGAP) - OGAP, #PICKS * (oh + OGAP) - OGAP, ColorMode.RGB)
  sheet:clear(BG_PAGE)
  for r, pick in ipairs(PICKS) do
    for c, skin in ipairs(SK.SKINS) do
      local x0, y0 = (c - 1) * (ow + OGAP), (r - 1) * (oh + OGAP)
      fill(sheet, x0, y0, ow, oh, BG)
      blit(sheet, SK.compositeOf(sprites[pick[1]], pick[2], skin.name), x0, y0, OS)
    end
  end
  app.fs.makeAllDirectories(ROOT .. "/preview/sets")
  sheet:saveAs(ROOT .. "/preview/sets/overview.png")
  print("overview " .. sheet.width .. "x" .. sheet.height .. " saved")
end

for _, sprite in pairs(sprites) do sprite:close() end
