-- ART-51 vertical-state builder (Climb / Fall / Land) for the modular player: Base plus the six equipment Sets.
-- Runs inside Aseprite (File > Scripts, or the Aseprite MCP run_lua tool).
-- Required globals:
--   VS_ROOT   this folder (ArtSource/VerticalStates)
--   VS_CHAR   Assets/Art/Character (read only; source of every pixel, Base and Sets)
-- Optional globals:
--   VS_ONLY   table of animation names to build, e.g. { "ClimbLadder", "ClimbRope" }
--   VS_DIRS   table of facings to build, e.g. { "S" }
--   VS_NO_GIF set to true to skip the 4x GIF previews
--   VS_SKINS  table of skin names to build, e.g. { "Base" } (default: Base + the six Sets). The .aseprite always
--             keeps the seven groups; a skin that is not listed is still written (its group is needed), only its GIFs
--             are skipped.
--
-- The builder never draws a new pixel. Every frame is the shipped module image
-- (Base: Directions/Player-<Module>-<dir>.png; Set part: frame 1 of the Idle sheet, see skins.lua) moved by whole
-- pixels, split by leg, or with duplicated interior rows removed (squash). Hence the palette and the hard alpha of the
-- source art are preserved by construction.
-- One recipe per frame, planned on the BASE modules (rows to remove, hand grips, clearances) and applied unchanged to
-- every Set part: each Set part moves with the base module it dresses, so it stays registered in every frame.
-- Fall and Land have six facings: S, N, SE, NE are authored; SW and NW reuse the frame plan of SE and NE mirrored
-- (x' = 95 - x, the two hand roles swapped, as the Walk pipeline does).
--   Base: the rendered SE/NE pixels flipped (the shipped Base SW/NW are exact mirrors, so this is the same thing).
--   Sets: the mirrored plan applied to the shipped Set SW/NW stance sprites. The shipped Set SW/NW are re-lit and
--   re-shaded, not mirrors of SE/NE (helmet eye slit, hat brim), so flipping the rendered SE/NE would not land on the
--   shipped Idle stance on the last Land frame.
-- Climb has back facings only (N, NE, NW); NW follows the same rule from NE.

local ROOT = assert(VS_ROOT, "VS_ROOT is not set")
local CHAR = assert(VS_CHAR, "VS_CHAR is not set")
local PROPS = dofile(ROOT .. "/tools/climb_props.lua") -- prop alignment and grip rows for the Climb clips
local SK = dofile(ROOT .. "/tools/skins.lua")            -- Base + the six Sets and their source sprites

local FRAME = 96
local FRAME_SECONDS = 1 / 12
local MODULES = SK.MODULES -- bottom to top, as in NetworkPlayer.prefab
local DIRS = { "S", "N", "SE", "NE", "SW", "NW" }
local MIRROR_OF = { SW = "SE", NW = "NE" }
local MIRROR_MODULE = { Legs = "Legs", Body = "Body", Head = "Head", LeftHand = "RightHand", RightHand = "LeftHand" }
local CENTER = (FRAME - 1) / 2 -- mirror axis: x' = 95 - x
local SPLIT_X = 47 -- legs: x <= 47 is the screen-left leg, x >= 48 the screen-right leg
local GIF_SCALE = 4

local alphaOf = app.pixelColor.rgbaA

---------------------------------------------------------------------------
-- image helpers
---------------------------------------------------------------------------

local function blank()
  local img = Image(FRAME, FRAME, ColorMode.RGB)
  img:clear()
  return img
end

-- Base stance sprite: every measurement of the recipe (rows to remove, hand grips, clearances) is taken from the
-- base modules. Set parts are only read at render time (see renderFrame).
local function stance(module, dir)
  local img = SK.stance(SK.BASE, module, dir)
  assert(img.width == FRAME and img.height == FRAME, "stance is not 96x96: " .. module .. "/" .. dir)
  return img
end

local function shifted(img, dx, dy)
  local out = blank()
  out:drawImage(img, Point(dx, dy))
  return out
end

local function columns(img, x0, x1)
  local out = blank()
  for y = 0, FRAME - 1 do
    for x = x0, x1 do
      local c = img:getPixel(x, y)
      if alphaOf(c) ~= 0 then out:drawPixel(x, y, c) end
    end
  end
  return out
end

local function rowKey(img, y)
  local parts = {}
  for x = 0, FRAME - 1 do parts[#parts + 1] = img:getPixel(x, y) end
  return table.concat(parts, ",")
end

local function rowEmpty(img, y)
  for x = 0, FRAME - 1 do
    if alphaOf(img:getPixel(x, y)) ~= 0 then return false end
  end
  return true
end

local function bounds(img)
  local x0, y0, x1, y1 = FRAME, FRAME, -1, -1
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      if alphaOf(img:getPixel(x, y)) ~= 0 then
        if x < x0 then x0 = x end
        if y < y0 then y0 = y end
        if x > x1 then x1 = x end
        if y > y1 then y1 = y end
      end
    end
  end
  return { x0 = x0, y0 = y0, x1 = x1, y1 = y1 }
end

-- Rows y (ascending) of a layer that repeat the row above them: removing one keeps the shading.
local function duplicateRows(img, from, to)
  local rows = {}
  for y = from, to do
    if not rowEmpty(img, y) and rowKey(img, y) == rowKey(img, y - 1) then rows[#rows + 1] = y end
  end
  return rows
end

-- Removes the given absolute rows; content above a removed row moves down, the bottom stays put.
local function removeRows(img, removed)
  if #removed == 0 then return img end
  local isRemoved = {}
  for _, r in ipairs(removed) do isRemoved[r] = true end
  local out = blank()
  for y = 0, FRAME - 1 do
    if not isRemoved[y] then
      local below = 0
      for _, r in ipairs(removed) do if r > y then below = below + 1 end end
      local dest = y + below
      for x = 0, FRAME - 1 do
        local c = img:getPixel(x, y)
        if alphaOf(c) ~= 0 then out:drawPixel(x, dest, c) end
      end
    end
  end
  return out
end

-- Duplicates row r (the copy goes below it); content below moves down 1 px, the top stays put.
local function insertRowAfter(img, r)
  local out = blank()
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      local c = img:getPixel(x, y)
      if alphaOf(c) ~= 0 then
        if y <= r then out:drawPixel(x, y, c) end
        if y >= r then out:drawPixel(x, y + 1, c) end
      end
    end
  end
  return out
end

local function flipH(img)
  local out = blank()
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      local c = img:getPixel(x, y)
      if alphaOf(c) ~= 0 then out:drawPixel(FRAME - 1 - x, y, c) end
    end
  end
  return out
end

local function overlaps(a, b, box)
  for y = math.max(0, box.y0), math.min(FRAME - 1, box.y1) do
    for x = math.max(0, box.x0), math.min(FRAME - 1, box.x1) do
      if alphaOf(a:getPixel(x, y)) ~= 0 and alphaOf(b:getPixel(x, y)) ~= 0 then return true end
    end
  end
  return false
end

---------------------------------------------------------------------------
-- per-facing facts taken from the shipped stance sprites
---------------------------------------------------------------------------

-- +1 when the module sits on the right half of the canvas, -1 on the left
local function sideOf(module, dir)
  local b = bounds(stance(module, dir))
  return ((b.x0 + b.x1) / 2 < CENTER) and -1 or 1
end

local function takeRows(rows, n, what, dir)
  assert(#rows >= n, what .. " has fewer than " .. n .. " removable rows for " .. dir)
  local out = {}
  for i = 1, n do out[i] = rows[i] end
  return out
end

local function bodyRows(dir, n)
  if n == 0 then return {} end
  local b = bounds(stance("Body", dir))
  return takeRows(duplicateRows(stance("Body", dir), b.y0 + 1, b.y1), n, "Body", dir)
end

-- Legs squash one row: a duplicated row if there is one, otherwise the top row (hidden under the Body).
local function legRows(dir, m)
  if m == 0 then return {} end
  assert(m == 1, "leg squash supports one row")
  local legs = stance("Legs", dir)
  local b = bounds(legs)
  local rows = duplicateRows(legs, b.y0 + 1, b.y1)
  if #rows > 0 then return { rows[#rows] } end
  return { b.y0 }
end

-- Ladder legs change length only: the rising foot gets shorter, the lowering foot longer. Each plan lists, per
-- facing and screen side, the interior leg rows that can be dropped (in order) without changing the x-extent of the
-- leg, and the row that is duplicated to lengthen it. Row numbers are rows of the shipped stance (Idle) legs.
local LEG_STRETCH = {
  N = {
    [-1] = { shrink = { 57, 55 }, grow = 57 },
    [1] = { shrink = { 57, 55 }, grow = 57 },
  },
  NE = {
    [-1] = { shrink = { 56 }, grow = 56 },
    [1] = { shrink = { 58, 56 }, grow = 58 },
  },
}

-- NW is the mirror of NE: the screen side -1 of NW is the side +1 of NE and vice versa (same stance rows)
LEG_STRETCH.NW = { [-1] = LEG_STRETCH.NE[1], [1] = LEG_STRETCH.NE[-1] }

-- d < 0: leg shorter by |d| rows (foot moves up |d| px, top fixed); d > 0: longer by d rows (foot moves down)
local function stretchLeg(part, plan, d)
  if d < 0 then
    local n = math.min(-d, #plan.shrink)
    local removed = {}
    for i = 1, n do removed[i] = plan.shrink[i] end
    return shifted(removeRows(part, removed), 0, -n)
  elseif d > 0 then
    assert(d == 1, "leg lengthening supports one row")
    return insertRowAfter(part, plan.grow)
  end
  return part
end

---------------------------------------------------------------------------
-- frame assembly, two steps
--   planFrame(dir, spec)         measures the BASE modules once and returns the plan of the frame: rows to remove,
--                                shifts, hand placement. Nothing in it depends on a Set.
--   renderFrame(plan, skin)      applies the plan to the modules of a skin (Base or a Set), unchanged.
-- spec = {
--   bob      whole-character dy (Fall flutter), default 0
--   body     { dx, dy, remove }   remove = interior rows dropped (squash)
--   head     { dx, dy }
--   legRemove rows dropped from both legs (squash), 0 or 1
--   legs     { [-1] = { dx, dy }, [1] = { dx, dy } }  per screen side
--   legStretch { [-1] = d, [1] = d }  ladder legs: length change in rows per screen side (see LEG_STRETCH)
--   hands    { RightHand = { dy, out }, LeftHand = { dy, out } }  out = pixels away from the body
-- }
---------------------------------------------------------------------------

local function planFrame(dir, spec)
  local bob = spec.bob or 0
  local plan = { dir = dir, bob = bob, legStretch = spec.legStretch }

  -- Legs: rows removed on both legs (squash) and the shift of each leg
  plan.legRows = legRows(dir, spec.legRemove or 0)
  plan.legShift = {}
  for _, side in ipairs({ -1, 1 }) do
    local o = (spec.legs and spec.legs[side]) or {}
    plan.legShift[side] = { dx = o.dx or 0, dy = (o.dy or 0) + bob }
  end

  -- Body (squash keeps the bottom rows; the whole body then follows the legs down)
  local bspec = spec.body or {}
  plan.bodyRemoved = bodyRows(dir, bspec.remove or 0)
  plan.bodyShift = { dx = bspec.dx or 0, dy = (spec.legRemove or 0) + (bspec.dy or 0) + bob }

  -- Head sits on the Body: it drops by every row removed below it
  local hspec = spec.head or {}
  local headDrop = (spec.legRemove or 0) + (bspec.remove or 0)
  plan.headShift = { dx = hspec.dx or 0, dy = headDrop + (hspec.dy or 0) + bob }
  local baseHead = shifted(stance("Head", dir), plan.headShift.dx, plan.headShift.dy)

  -- Hands, two modes (the shift is measured on the base hand and applied to the glove as well):
  --  * free (Fall, Land): the base hand never overlaps the base Head, so the Left/Right swap of the mirrored facings cannot
  --    change the Base composite
  --  * grip (Climb): hs.y = absolute top row of the hand, hs.x = optional absolute left column (stance column when absent).
  --    Hands may sit behind the Head (the Climb sheets stack both hands under Head) and must never touch each other.
  plan.handShift = {}
  local baseHands = {}
  for _, module in ipairs({ "LeftHand", "RightHand" }) do
    local hs = (spec.hands and spec.hands[module]) or { dy = 0, out = 0 }
    local side = sideOf(module, dir)
    local img = stance(module, dir)
    local hb = bounds(img)
    if hs.y then
      assert(hb.x1 - hb.x0 + 1 == PROPS.HAND_SIZE and hb.y1 - hb.y0 + 1 == PROPS.HAND_SIZE, module .. " is not 4x4 for " .. dir)
      plan.handShift[module] = { dx = hs.x and (hs.x - hb.x0) or 0, dy = hs.y - hb.y0 }
    else
      local dy = (hs.dy or 0) + bob
      local dx = side * (hs.out or 0)
      local placed
      for extra = 0, 10 do
        local candidate = shifted(img, dx + side * extra, dy)
        local box = { x0 = hb.x0 + dx - 12, y0 = hb.y0 + dy - 2, x1 = hb.x1 + dx + 12, y1 = hb.y1 + dy + 2 }
        if not overlaps(candidate, baseHead, box) then
          placed = { dx = dx + side * extra, dy = dy }
          break
        end
      end
      assert(placed, "could not clear " .. module .. " from the Head (" .. dir .. ")")
      plan.handShift[module] = placed
    end
    baseHands[module] = shifted(img, plan.handShift[module].dx, plan.handShift[module].dy)
  end
  if spec.hands and spec.hands.RightHand and spec.hands.RightHand.y then
    assert(not overlaps(baseHands.LeftHand, baseHands.RightHand, { x0 = 0, y0 = 0, x1 = FRAME - 1, y1 = FRAME - 1 }),
      "grip hands overlap each other (" .. dir .. "): the mirrored facings would not be exact")
  end
  return plan
end

-- stanceOf(skin, module, dir) -> 96x96 source image of the part; defaults to the shipped colour stance (SK.stance). The normal
-- map exporter (export_normals.lua) passes the normal-map stance so the same plan moves the normals.
local function renderFrame(plan, skin, stanceOf)
  stanceOf = stanceOf or SK.stance
  local dir = plan.dir
  local layers = {}

  -- Legs: each leg is cut at SPLIT_X, loses the same rows and is stretched / shifted like the base leg
  local legs = blank()
  local legsStance = stanceOf(skin, "Legs", dir)
  for _, side in ipairs(plan.legOrder or { -1, 1 }) do -- later legs are drawn on top where the two legs overlap
    local part = (side < 0) and columns(legsStance, 0, SPLIT_X) or columns(legsStance, SPLIT_X + 1, FRAME - 1)
    part = removeRows(part, plan.legRows)
    if plan.legStretch then
      local stretchPlan = assert(LEG_STRETCH[dir], "no leg stretch plan for " .. dir)[side]
      part = stretchLeg(part, stretchPlan, plan.legStretch[side] or 0)
    end
    local o = plan.legShift[side]
    legs:drawImage(shifted(part, o.dx, o.dy), Point(0, 0))
  end
  layers.Legs = legs

  layers.Body = shifted(removeRows(stanceOf(skin, "Body", dir), plan.bodyRemoved), plan.bodyShift.dx, plan.bodyShift.dy)
  layers.Head = shifted(stanceOf(skin, "Head", dir), plan.headShift.dx, plan.headShift.dy)
  for _, module in ipairs({ "LeftHand", "RightHand" }) do
    local o = plan.handShift[module]
    layers[module] = shifted(stanceOf(skin, module, dir), o.dx, o.dy)
  end
  return layers
end

-- The plan of an authored facing seen in a mirror (SE -> SW, NE -> NW): same rows, sides swapped, every dx negated, hand
-- roles swapped. Applied to the shipped modules of the mirrored facing it gives the frame the flip would give on Base, and
-- keeps each Set part at its shipped offset from its Base module.
local function mirrorPlan(plan, dstDir)
  -- legOrder: the leg that was drawn first keeps its place under the other one, so the mirrored order is reversed
  local out = { dir = dstDir, bob = plan.bob, legRows = plan.legRows, bodyRemoved = plan.bodyRemoved, legOrder = { 1, -1 } }
  out.legShift = {}
  for _, side in ipairs({ -1, 1 }) do
    local o = plan.legShift[-side]
    out.legShift[side] = { dx = -o.dx, dy = o.dy }
  end
  if plan.legStretch then out.legStretch = { [-1] = plan.legStretch[1], [1] = plan.legStretch[-1] } end
  out.bodyShift = { dx = -plan.bodyShift.dx, dy = plan.bodyShift.dy }
  out.headShift = { dx = -plan.headShift.dx, dy = plan.headShift.dy }
  out.handShift = {}
  for _, module in ipairs({ "LeftHand", "RightHand" }) do
    local o = plan.handShift[MIRROR_MODULE[module]]
    out.handShift[module] = { dx = -o.dx, dy = o.dy }
  end
  return out
end

---------------------------------------------------------------------------
-- animation recipes (data): each returns the frame specs for one facing
---------------------------------------------------------------------------

-- Hand-over-hand climb (back facings only). Rows are absolute frame rows (PROPS.*.handRows is the per-frame offset of
-- one hand; the other hand runs the same path half a loop later). Frames 1-4 of a hand's path grip (its row follows the
-- climber's rise, so the hand stays fixed on the prop), frames 5-8 reach back up. The hands stay beside the Head.
local function climbSpecs(variant)
  return function(dir)
    local P = PROPS[variant]
    local rows = P.handRows
    local bobDy = { 0, -1, -1, 0, 0, -1, -1, 0 } -- body rises 1 px while a hand pulls
    local rightSide = sideOf("RightHand", dir)
    -- ladder legs: length change in rows (-2..+1) of the leg opposite the reaching RightHand; the other leg runs it half a loop later
    local legOpposite = { 0, 1, 1, 0, -1, -2, -2, -1 }
    -- rope legs (unchanged from the reviewed build): knee lift 0 planted, 1 rising, 2 knee up
    local oppositeToRight = { 2, 1, 0, 0, 0, 0, 1, 2 }
    local sameAsRight = { 0, 0, 1, 2, 2, 1, 0, 0 }
    local specs = {}
    for f = 0, 7 do
      local rightRow, leftRow = rows[(f % 8) + 1], rows[((f + 4) % 8) + 1]
      local spec = {
        body = { dy = bobDy[f + 1] },
        head = { dy = bobDy[f + 1] },
      }
      if variant == "ladder" then
        -- stance columns: the hands already sit on the rail columns (frame x 40-43 and 52-55)
        spec.hands = { RightHand = { y = P.handTop + rightRow }, LeftHand = { y = P.handTop + leftRow } }
        spec.legStretch = { [-rightSide] = legOpposite[f + 1], [rightSide] = legOpposite[((f + 4) % 8) + 1] }
      else
        spec.hands = {
          RightHand = { y = P.handTop + rightRow, x = P.handX[dir].RightHand },
          LeftHand = { y = P.handTop + leftRow, x = P.handX[dir].LeftHand },
        }
        local lift = {}
        lift[-rightSide] = oppositeToRight[f + 1]
        lift[rightSide] = sameAsRight[f + 1]
        spec.legs = {}
        -- rope: legs closed around the rope (each leg 1 px toward the centre)
        for _, side in ipairs({ -1, 1 }) do spec.legs[side] = { dx = -side, dy = -lift[side] } end
      end
      specs[#specs + 1] = spec
    end
    return specs
  end
end

local function fallSpecs(dir)
  local bob = { 0, -1, 0, 1 }
  local rightDy = { -14, -13, -12, -13 }
  local leftDy = { -12, -13, -14, -13 }
  local legLeft = { -1, -2, -1, 0 }   -- screen-left leg, dy
  local legRight = { -1, 0, -1, -2 }  -- screen-right leg, dy
  local specs = {}
  for f = 0, 3 do
    specs[#specs + 1] = {
      bob = bob[f + 1],
      legs = { [-1] = { dx = -1, dy = legLeft[f + 1] }, [1] = { dx = 1, dy = legRight[f + 1] } },
      hands = {
        RightHand = { dy = rightDy[f + 1], out = 3 },
        LeftHand = { dy = leftDy[f + 1], out = 3 },
      },
    }
  end
  return specs
end

local function landSpecs(dir)
  local legRemove = { 1, 1, 1, 0, 0, 0 }
  local bodyRemove = { 1, 2, 1, 1, 0, 0 }
  local legOut = { 1, 1, 1, 0, 0, 0 }
  local handDy = { 0, 1, 1, 1, 0, 0 }
  local handOut = { 3, 3, 2, 1, 1, 0 }
  local specs = {}
  for f = 0, 5 do
    specs[#specs + 1] = {
      legRemove = legRemove[f + 1],
      body = { remove = bodyRemove[f + 1] },
      legs = { [-1] = { dx = -legOut[f + 1], dy = 0 }, [1] = { dx = legOut[f + 1], dy = 0 } },
      hands = {
        RightHand = { dy = handDy[f + 1], out = handOut[f + 1] },
        LeftHand = { dy = handDy[f + 1], out = handOut[f + 1] },
      },
    }
  end
  return specs
end

-- Layer order per file: SK.layerOrder (Climb stacks both hands under the Head; Fall/Land sheet order).
local CLIMB_DIRS = { "N", "NE", "NW" } -- Climb is back-facing only

local ANIMS = {
  { name = "ClimbLadder", count = 8, specs = climbSpecs("ladder"), dirs = CLIMB_DIRS },
  { name = "ClimbRope", count = 8, specs = climbSpecs("rope"), dirs = CLIMB_DIRS },
  { name = "Fall", count = 4, specs = fallSpecs },
  { name = "Land", count = 6, specs = landSpecs },
}

---------------------------------------------------------------------------
-- build / save
---------------------------------------------------------------------------

-- frames[skinName][f][module] = Image for an authored facing; one plan per frame, rendered for every skin
local function authoredFrames(anim, dir)
  local frames, plans = {}, {}
  for _, skin in ipairs(SK.SKINS) do frames[skin.name] = {} end
  for f, spec in ipairs(anim.specs(dir)) do
    local plan = planFrame(dir, spec)
    plans[f] = plan
    for _, skin in ipairs(SK.SKINS) do frames[skin.name][f] = renderFrame(plan, skin) end
  end
  return frames, plans
end

-- SW / NW: Base is the flip of the rendered authored facing; a Set renders the mirrored plan on its own shipped SW/NW part
local function mirroredFrames(source, plans, dstDir)
  local out = { Base = {} }
  for f, layers in ipairs(source.Base) do
    out.Base[f] = {}
    for _, module in ipairs(MODULES) do out.Base[f][module] = flipH(layers[MIRROR_MODULE[module]]) end
  end
  for _, skin in ipairs(SK.SKINS) do
    if not SK.isBase(skin) then
      out[skin.name] = {}
      for f, plan in ipairs(plans) do out[skin.name][f] = renderFrame(mirrorPlan(plan, dstDir), skin) end
    end
  end
  return out
end

-- Module-interleaved composite of one skin, as the character renders: per module (in the clip's layer order) the Base
-- module first, then the Set part on top. The Base skin is the Base modules alone.
local function skinComposite(anim, dir, frames, skin, f)
  local img = blank()
  for _, module in ipairs(SK.layerOrder(anim.name, dir)) do
    img:drawImage(frames.Base[f][module], Point(0, 0))
    if not SK.isBase(skin) then img:drawImage(frames[skin.name][f][module], Point(0, 0)) end
  end
  return img
end

local gifSkins = {}
for _, name in ipairs(VS_SKINS or (function() local t = {} for _, k in ipairs(SK.SKINS) do t[#t + 1] = k.name end return t end)()) do gifSkins[name] = true end

local function saveGif(anim, dir, frames, skin)
  local folder = SK.isBase(skin) and (ROOT .. "/preview") or (ROOT .. "/preview/sets/" .. skin.name)
  app.fs.makeAllDirectories(folder)
  local gif = Sprite(FRAME, FRAME, ColorMode.RGB)
  for _ = 2, anim.count do gif:newEmptyFrame() end
  for i = 1, anim.count do gif.frames[i].duration = FRAME_SECONDS end
  local starter = gif.layers[1]
  local layer = gif:newLayer()
  layer.name = skin.name
  for i = 1, anim.count do gif:newCel(layer, i, skinComposite(anim, dir, frames, skin, i), Point(0, 0)) end
  gif:deleteLayer(starter)
  app.sprite = gif
  app.command.SpriteSize { ui = false, width = FRAME * GIF_SCALE, height = FRAME * GIF_SCALE, method = "nearest" }
  gif:saveAs(folder .. "/" .. anim.name .. "_" .. dir .. ".gif")
  gif:close()
end

-- One .aseprite per state and facing: one group per skin (Base first, so it is the bottom group), five module layers per
-- group in the clip's layer order, named after the shipped part (as the Walk pipeline names them). Only Base is visible.
local function saveSprite(anim, dir, frames)
  local sprite = Sprite(FRAME, FRAME, ColorMode.RGB)
  for _ = 2, anim.count do sprite:newEmptyFrame() end
  for i = 1, anim.count do sprite.frames[i].duration = FRAME_SECONDS end
  local starter = sprite.layers[1]
  for _, skin in ipairs(SK.SKINS) do
    local group = sprite:newGroup()
    group.name = skin.name
    group.isVisible = SK.isBase(skin)
    for _, module in ipairs(SK.layerOrder(anim.name, dir)) do
      local layer = sprite:newLayer()
      layer.name = skin.parts[module]
      layer.parent = group
      for i = 1, anim.count do sprite:newCel(layer, i, frames[skin.name][i][module], Point(0, 0)) end
    end
  end
  sprite:deleteLayer(starter)
  local tag = sprite:newTag(1, anim.count)
  tag.name = anim.name .. "_" .. dir
  tag.aniDir = AniDir.FORWARD
  app.fs.makeAllDirectories(ROOT .. "/aseprite")
  sprite:saveAs(ROOT .. "/aseprite/" .. anim.name .. "_" .. dir .. ".aseprite")
  sprite:close()

  if not VS_NO_GIF then
    for _, skin in ipairs(SK.SKINS) do
      if gifSkins[skin.name] then saveGif(anim, dir, frames, skin) end
    end
  end
end

-- Library mode (VS_LIBRARY = true): hand the frame plans to another script (export_normals.lua) instead of building
-- the .aseprite sources and GIFs.
if VS_LIBRARY then
  return {
    ANIMS = ANIMS, DIRS = DIRS, MIRROR_OF = MIRROR_OF,
    planFrame = planFrame, renderFrame = renderFrame, mirrorPlan = mirrorPlan,
  }
end

local only = {}
for _, name in ipairs(VS_ONLY or { "ClimbLadder", "ClimbRope", "Fall", "Land" }) do only[name] = true end
local dirsToBuild = {}
for _, dir in ipairs(VS_DIRS or DIRS) do dirsToBuild[dir] = true end

local built = 0
for _, anim in ipairs(ANIMS) do
  if only[anim.name] then
    local cache = {}
    for _, dir in ipairs(anim.dirs or DIRS) do
      local source = MIRROR_OF[dir]
      if dirsToBuild[dir] then
        local frames
        if source then
          if not cache[source] then cache[source] = { authoredFrames(anim, source) } end
          frames = mirroredFrames(cache[source][1], cache[source][2], dir)
        else
          if not cache[dir] then cache[dir] = { authoredFrames(anim, dir) } end
          frames = cache[dir][1]
        end
        saveSprite(anim, dir, frames)
        built = built + 1
        print(anim.name .. "_" .. dir .. " saved")
      end
    end
  end
end
print("sprites built: " .. built)
