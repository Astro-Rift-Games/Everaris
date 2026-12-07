-- Structural checks for the ART-51 vertical-state sources. Runs inside Aseprite (run_lua).
-- Reopens every saved .aseprite (not the generator's in-memory images) and prints one line per check.
-- Every source holds seven groups (Base + the six Sets) with five module layers each; the Base checks read the Base
-- group (as before) and the Set checks (structure, alpha/palette, Land stance, registration) read every group.
-- SW/NW: the Base group is the exact mirror of SE/NE (checked). A Set group is NOT a mirror: it is built from the shipped Set
-- SW/NW sprites, so it is checked against those (Land frame 6 = shipped Idle frame 1, registration on the Base module).
-- Required globals: VS_ROOT, VS_CHAR (see vertical_states.lua).
-- Optional globals (a single run_lua call may time out, so the checks can be split; the totals are per run):
--   VS_CHECK_SKINS  table of skin names for the per-skin checks (alpha/palette, mirrors, registration); default all seven
--   VS_SKIP_BASE    true: skip the Base-only checks (hand/head, seams, Climb grips, legs, Land stance)
-- Optional global: VS_PREV = folder with the previous .aseprite sources; when set, the ClimbRope Legs layers are
-- compared against ClimbRope_<dir>.aseprite there (the rope legs must not change).

local ROOT = assert(VS_ROOT, "VS_ROOT is not set")
local CHAR = assert(VS_CHAR, "VS_CHAR is not set")
local FRAME = 96
local MODULES = { "Legs", "Body", "LeftHand", "Head", "RightHand" }
local SK = dofile(ROOT .. "/tools/skins.lua")
local RUN_BASE = not VS_SKIP_BASE
local CHECK = {}
for _, name in ipairs(VS_CHECK_SKINS or (function() local t = {} for _, k in ipairs(SK.SKINS) do t[#t + 1] = k.name end return t end)()) do CHECK[name] = true end
local DIRS = { "S", "N", "SE", "NE", "SW", "NW" }
local CLIMB_DIRS = { "N", "NE", "NW" } -- Climb is back-facing only
-- { name, frames, (unused), facings }; the expected layer order of each file is SK.layerOrder(name, dir)
local ANIMS = {
  { "ClimbLadder", 8, false, CLIMB_DIRS }, { "ClimbRope", 8, false, CLIMB_DIRS },
  { "Fall", 4, false, DIRS }, { "Land", 6, false, DIRS },
}
local PROPS = dofile(ROOT .. "/tools/climb_props.lua")
local function isClimb(name) return name:sub(1, 5) == "Climb" end
local MIRROR_OF = { SW = "SE", NW = "NE" }
local MIRROR_MODULE = { Legs = "Legs", Body = "Body", Head = "Head", LeftHand = "RightHand", RightHand = "LeftHand" }
local alphaOf, rgbaR, rgbaG, rgbaB = app.pixelColor.rgbaA, app.pixelColor.rgbaR, app.pixelColor.rgbaG, app.pixelColor.rgbaB

local function colorKey(c) return rgbaR(c) .. "," .. rgbaG(c) .. "," .. rgbaB(c) end

-- allowed palette = every opaque colour of the shipped base module sprites
local allowed, allowedCount = {}, 0
for _, module in ipairs(MODULES) do
  for _, sub in ipairs({ "Directions", "Idle", "Walk", "Sprint", "Knockback" }) do
    local dir = CHAR .. "/" .. module .. "/" .. sub
    for _, name in ipairs(app.fs.listFiles(dir)) do
      if name:sub(-4) == ".png" and not name:find("NormalMap") then
        local img = Image { fromFile = dir .. "/" .. name }
        for y = 0, img.height - 1 do
          for x = 0, img.width - 1 do
            local c = img:getPixel(x, y)
            if alphaOf(c) ~= 0 then
              local k = colorKey(c)
              if not allowed[k] then allowed[k] = true allowedCount = allowedCount + 1 end
            end
          end
        end
      end
    end
  end
end
print("allowed palette colours (from base module PNGs): " .. allowedCount)

-- Set palettes: base colours + every opaque colour of the shipped sprites of that Set
local setAllowed = {}
for _, skin in ipairs(SK.SKINS) do
  if not SK.isBase(skin) then
    local pal, count = {}, 0
    for k in pairs(allowed) do pal[k] = true end
    local own = 0
    local root = CHAR .. "/Sets/Sets/" .. skin.name
    for _, sub in ipairs(app.fs.listFiles(root)) do
      if app.fs.isDirectory(root .. "/" .. sub) then
        for _, name in ipairs(app.fs.listFiles(root .. "/" .. sub)) do
          if name:sub(-4) == ".png" and not name:find("NormalMap") then
            local img = Image { fromFile = root .. "/" .. sub .. "/" .. name }
            for y = 0, img.height - 1 do
              for x = 0, img.width - 1 do
                local c = img:getPixel(x, y)
                if alphaOf(c) ~= 0 then
                  local k = colorKey(c)
                  if not pal[k] then pal[k] = true own = own + 1 end
                end
              end
            end
          end
        end
      end
    end
    setAllowed[skin.name] = pal
    print(string.format("allowed palette for %s: base %d + %d colours only in the %s sprites", skin.name, allowedCount, own, skin.name))
  end
end

local function inventory(folder, ext)
  local n = 0
  for _, name in ipairs(app.fs.listFiles(ROOT .. "/" .. folder)) do
    if name:sub(-#ext) == ext then n = n + 1 end
  end
  return n
end
print("inventory aseprite/*.aseprite: " .. inventory("aseprite", ".aseprite"))
print("inventory preview/*.gif: " .. inventory("preview", ".gif"))
print("inventory preview/onprop/*.gif: " .. inventory("preview/onprop", ".gif"))

local function groupOf(sprite, skinName)
  for _, g in ipairs(sprite.layers) do
    if g.isGroup and g.name == skinName then return g end
  end
  if skinName == "Base" then return sprite end -- a source from before the Sets pass (VS_PREV): flat layers
  error("no group " .. skinName)
end

-- image of one module of one skin (Base by default), read from the group of the saved file
local function layerImage(sprite, module, frame, skinName)
  skinName = skinName or "Base"
  local skin
  for _, k in ipairs(SK.SKINS) do if k.name == skinName then skin = k end end
  local img = Image(FRAME, FRAME, ColorMode.RGB)
  img:clear()
  for _, layer in ipairs(groupOf(sprite, skinName).layers) do
    if layer.name == skin.parts[module] then
      local cel = layer:cel(frame)
      if cel then img:drawImage(cel.image, cel.position) end
    end
  end
  return img
end

-- module order (bottom to top) of the Base group of a saved file
local function fileOrder(sprite)
  local order = {}
  for _, layer in ipairs(groupOf(sprite, "Base").layers) do order[#order + 1] = layer.name end
  return order
end

-- composite as the character renders: per module in file order, the Base module then (for a Set) the Set part
local function composite(sprite, frame, skinName)
  skinName = skinName or "Base"
  local img = Image(FRAME, FRAME, ColorMode.RGB)
  img:clear()
  for _, module in ipairs(fileOrder(sprite)) do
    img:drawImage(layerImage(sprite, module, frame, "Base"), Point(0, 0))
    if skinName ~= "Base" then img:drawImage(layerImage(sprite, module, frame, skinName), Point(0, 0)) end
  end
  return img
end

local function flipH(img)
  local out = Image(FRAME, FRAME, ColorMode.RGB)
  out:clear()
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      local c = img:getPixel(x, y)
      if alphaOf(c) ~= 0 then out:drawPixel(FRAME - 1 - x, y, c) end
    end
  end
  return out
end

local function diffCount(a, b)
  local n = 0
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      local ca, cb = a:getPixel(x, y), b:getPixel(x, y)
      local oa, ob = alphaOf(ca) ~= 0, alphaOf(cb) ~= 0
      if oa ~= ob or (oa and colorKey(ca) ~= colorKey(cb)) then n = n + 1 end
    end
  end
  return n
end

local function overlapCount(a, b)
  local n = 0
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      if alphaOf(a:getPixel(x, y)) ~= 0 and alphaOf(b:getPixel(x, y)) ~= 0 then n = n + 1 end
    end
  end
  return n
end

-- number of 8-connected components of Legs + Body + Head
local function components(legs, body, head)
  local filled = {}
  local function key(x, y) return y * FRAME + x end
  for _, img in ipairs({ legs, body, head }) do
    for y = 0, FRAME - 1 do
      for x = 0, FRAME - 1 do
        if alphaOf(img:getPixel(x, y)) ~= 0 then filled[key(x, y)] = true end
      end
    end
  end
  local count = 0
  for k in pairs(filled) do
    if filled[k] == true then
      count = count + 1
      local stack = { k }
      filled[k] = false
      while #stack > 0 do
        local cur = table.remove(stack)
        local cx, cy = cur % FRAME, cur // FRAME
        for dy = -1, 1 do
          for dx = -1, 1 do
            local nk = key(cx + dx, cy + dy)
            if cx + dx >= 0 and cx + dx < FRAME and filled[nk] == true then
              filled[nk] = false
              stack[#stack + 1] = nk
            end
          end
        end
      end
    end
  end
  return count
end

local totals = { files = 0, bad = 0, partialAlpha = 0, foreignColor = 0, mirrorDiff = 0, handHead = 0, split = 0, landMismatch = 0,
  handHand = 0, gripBad = 0, offProp = 0 }
local loopLines = {}
local skinStats = {}
for _, skin in ipairs(SK.SKINS) do skinStats[skin.name] = { opaque = 0, partial = 0, foreign = 0, mirror = 0, mirrorLayer = 0, minX = FRAME, maxX = -1, minY = FRAME, maxY = -1 } end

local sprites = {}
for _, anim in ipairs(ANIMS) do
  for _, dir in ipairs(anim[4]) do
    local name, count = anim[1], anim[2]
    local path = ROOT .. "/aseprite/" .. name .. "_" .. dir .. ".aseprite"
    local sprite = Sprite { fromFile = path }
    assert(sprite, "cannot open " .. path)
    sprites[name .. "_" .. dir] = sprite
    totals.files = totals.files + 1

    -- structure: seven groups (Base first = bottom), five layers each in the file's layer order, only Base visible
    local order = SK.layerOrder(name, dir)
    local structureOk = #sprite.layers == #SK.SKINS
    local layerNames = {}
    for i, skin in ipairs(SK.SKINS) do
      local g = sprite.layers[i]
      if not g or not g.isGroup or g.name ~= skin.name or g.isVisible ~= SK.isBase(skin) or #g.layers ~= #order then
        structureOk = false
      else
        local expected = {}
        for j, module in ipairs(order) do
          expected[j] = skin.parts[module]
          if g.layers[j].name ~= expected[j] or g.layers[j].isGroup then structureOk = false end
          if #g.layers[j].cels ~= count then structureOk = false end
        end
        layerNames[#layerNames + 1] = g.name .. "{" .. table.concat(expected, ",") .. "}"
      end
    end
    local tags = {}
    for _, tag in ipairs(sprite.tags) do tags[#tags + 1] = tag.name .. "[" .. tag.fromFrame.frameNumber .. "-" .. tag.toFrame.frameNumber .. "]" end
    local durations = {}
    local durationsOk = true
    for _, frame in ipairs(sprite.frames) do
      durations[#durations + 1] = math.floor(frame.duration * 1000 + 0.5)
      if durations[#durations] ~= 83 then durationsOk = false end
    end
    local ok = sprite.width == FRAME and sprite.height == FRAME and #sprite.frames == count and durationsOk
      and structureOk
      and #sprite.tags == 1 and sprite.tags[1].name == name .. "_" .. dir
      and sprite.tags[1].fromFrame.frameNumber == 1 and sprite.tags[1].toFrame.frameNumber == count
      and sprite.colorMode == ColorMode.RGB
    if not ok then totals.bad = totals.bad + 1 end
    print(string.format("%s %s: %dx%d, %d frames, %s ms, %d groups (visible: Base only = %s), Base layers(bottom->top)=%s, tags=%s, mode=%s",
      ok and "OK  " or "FAIL", name .. "_" .. dir, sprite.width, sprite.height, #sprite.frames,
      table.concat(durations, "/"), #sprite.layers, tostring(structureOk), table.concat(order, ","), table.concat(tags, ","),
      sprite.colorMode == ColorMode.RGB and "RGB" or "other"))
    if not structureOk then print("  structure detail: " .. table.concat(layerNames, " ")) end

    -- alpha / palette of every skin (Base against the base palette, a Set against base + its own sprites)
    for _, skin in ipairs(SK.SKINS) do
      local pal = SK.isBase(skin) and allowed or setAllowed[skin.name]
      local st = skinStats[skin.name]
      for f = 1, CHECK[skin.name] and count or 0 do
        for _, module in ipairs(MODULES) do
          local img = layerImage(sprite, module, f, skin.name)
          for y = 0, FRAME - 1 do
            for x = 0, FRAME - 1 do
              local c = img:getPixel(x, y)
              local a = alphaOf(c)
              if a ~= 0 then
                if x < st.minX then st.minX = x end
                if x > st.maxX then st.maxX = x end
                if y < st.minY then st.minY = y end
                if y > st.maxY then st.maxY = y end
                st.opaque = st.opaque + 1
                if a ~= 255 then st.partial = st.partial + 1 end
                if not pal[colorKey(c)] then st.foreign = st.foreign + 1 end
              end
            end
          end
        end
      end
    end

    if RUN_BASE then
    -- alpha / palette / hand-head / seams, per frame
    for f = 1, count do
      local layers = {}
      for _, module in ipairs(MODULES) do layers[module] = layerImage(sprite, module, f) end
      for _, module in ipairs(MODULES) do
        local img = layers[module]
        for y = 0, FRAME - 1 do
          for x = 0, FRAME - 1 do
            local c = img:getPixel(x, y)
            local a = alphaOf(c)
            if a ~= 0 and a ~= 255 then totals.partialAlpha = totals.partialAlpha + 1 end
            if a ~= 0 and not allowed[colorKey(c)] then totals.foreignColor = totals.foreignColor + 1 end
          end
        end
      end
      if isClimb(name) then
        -- Climb: hands sit beside / behind the Head by design, but must never touch each other (exact mirrors)
        local hand = overlapCount(layers.LeftHand, layers.RightHand)
        if hand > 0 then print("  hand/hand overlap " .. name .. "_" .. dir .. " f" .. f .. ": " .. hand) end
        totals.handHand = totals.handHand + hand
      else
        local hh = overlapCount(layers.LeftHand, layers.Head) + overlapCount(layers.RightHand, layers.Head)
        if hh > 0 then print("  hand/head overlap " .. name .. "_" .. dir .. " f" .. f .. ": " .. hh) end
        totals.handHead = totals.handHead + hh
      end
      local comps = components(layers.Legs, layers.Body, layers.Head)
      if comps ~= 1 then
        totals.split = totals.split + 1
        print("  Legs+Body+Head components " .. name .. "_" .. dir .. " f" .. f .. ": " .. comps)
      end
    end

    -- loop continuity (info): pixels that differ between the last frame and the first
    if name ~= "Land" then
      loopLines[#loopLines + 1] = string.format("%s_%s last->first diff px = %d (adjacent-frame diffs: %s)", name, dir,
        diffCount(composite(sprite, count), composite(sprite, 1)), (function()
          local d = {}
          for f = 1, count - 1 do d[#d + 1] = diffCount(composite(sprite, f), composite(sprite, f + 1)) end
          return table.concat(d, ",")
        end)())
    end

    -- Land: the last frame is the shipped stance of every module
    if name == "Land" then
      local last = 0
      for _, module in ipairs(MODULES) do
        local stance = Image { fromFile = CHAR .. "/" .. module .. "/Directions/Player-" .. module .. "-" .. dir .. ".png" }
        last = last + diffCount(layerImage(sprite, module, count), stance)
      end
      totals.landMismatch = totals.landMismatch + last
      print(string.format("Land_%s last frame vs Directions stance, per-layer diff px = %d", dir, last))
    end
    end
  end
end

-- mirrors, Base only: composite per frame and each layer (hands swapped). A Set SW/NW is built from the shipped Set SW/NW sprites
-- (not exact mirrors of SE/NE), so it is covered by the Land stance and registration checks below.
for _, anim in ipairs(ANIMS) do
  local name, count = anim[1], anim[2]
  for target, source in pairs(MIRROR_OF) do
    local a, b = sprites[name .. "_" .. target], sprites[name .. "_" .. source]
    if a and b then
      for _, skin in ipairs(SK.SKINS) do
        local comp, layerDiff = 0, 0
        for f = 1, (SK.isBase(skin) and CHECK[skin.name]) and count or 0 do
          comp = comp + diffCount(composite(a, f, skin.name), flipH(composite(b, f, skin.name)))
          for _, module in ipairs(MODULES) do
            layerDiff = layerDiff + diffCount(layerImage(a, module, f, skin.name), flipH(layerImage(b, MIRROR_MODULE[module], f, skin.name)))
          end
        end
        skinStats[skin.name].mirror = skinStats[skin.name].mirror + comp
        skinStats[skin.name].mirrorLayer = skinStats[skin.name].mirrorLayer + layerDiff
        if SK.isBase(skin) then totals.mirrorDiff = totals.mirrorDiff + comp + layerDiff end
        if SK.isBase(skin) and CHECK[skin.name] then
          print(string.format("mirror %s_%s vs flip(%s_%s) [%s]: composite diff px = %d, per-layer (hands swapped) diff px = %d",
            name, target, name, source, skin.name, comp, layerDiff))
        end
      end
    end
  end
end

if RUN_BASE then
---------------------------------------------------------------------------
-- Climb: grip and prop checks. The prop is the shipped sprite placed with climb_props.lua (colOffset).
---------------------------------------------------------------------------
local function bbox(img)
  local x0, y0, x1, y1, n = FRAME, FRAME, -1, -1, 0
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      if alphaOf(img:getPixel(x, y)) ~= 0 then
        n = n + 1
        if x < x0 then x0 = x end
        if y < y0 then y0 = y end
        if x > x1 then x1 = x end
        if y > y1 then y1 = y end
      end
    end
  end
  return { x0 = x0, y0 = y0, x1 = x1, y1 = y1, n = n }
end

-- opaque pixels of `img` lying on opaque pixels of `under`; `visible` also requires no `over` pixel on top
local function onTop(img, under, over)
  local touch, visible = 0, 0
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      if alphaOf(img:getPixel(x, y)) ~= 0 and alphaOf(under:getPixel(x, y)) ~= 0 then
        touch = touch + 1
        if not over or alphaOf(over:getPixel(x, y)) == 0 then visible = visible + 1 end
      end
    end
  end
  return touch, visible
end

local variants = { { "ladder", "ClimbLadder" }, { "rope", "ClimbRope" } }
for _, v in ipairs(variants) do
  local P = PROPS[v[1]]
  for _, dir in ipairs(CLIMB_DIRS) do
    local sprite = sprites[v[2] .. "_" .. dir]
    local worldRows = { LeftHand = {}, RightHand = {} }
    local minTouch, minVisible, maxOffAxis = 1e9, 1e9, 0
    local lines = {}
    for f = 1, PROPS.FRAMES do
      local phase = (v[1] == "ladder") and (P.handTop + PROPS.cum(P, f - 1)) or (P.handTop + 1 + PROPS.cum(P, f - 1))
      local prop = PROPS.tile(P, FRAME, FRAME, phase)
      local head = layerImage(sprite, "Head", f)
      local parts = {}
      for _, module in ipairs({ "LeftHand", "RightHand" }) do
        local hand = layerImage(sprite, module, f)
        local b = bbox(hand)
        worldRows[module][f] = b.y0 - PROPS.cum(P, f - 1)
        local touch, visible = onTop(hand, prop, head)
        if touch < minTouch then minTouch = touch end
        if visible < minVisible then minVisible = visible end
        if touch == 0 then totals.offProp = totals.offProp + 1 end
        -- horizontal offset of the hand box centre from the nearest rail centre / the rope centre
        local cx = (b.x0 + b.x1) / 2
        local target
        if v[1] == "ladder" then
          local best
          for _, r in ipairs(P.rails) do
            local rc = (r[1] + r[2]) / 2
            if not best or math.abs(cx - rc) < math.abs(cx - best) then best = rc end
          end
          target = best
        else
          target = (P.rope[1] + P.rope[2]) / 2
        end
        if math.abs(cx - target) > maxOffAxis then maxOffAxis = math.abs(cx - target) end
        parts[#parts + 1] = string.format("%s x%d-%d y%d-%d touch=%d visible=%d", module == "LeftHand" and "L" or "R", b.x0, b.x1, b.y0, b.y1, touch, visible)
      end
      if dir == "N" then lines[#lines + 1] = string.format("  %s_N f%d: %s", v[2], f, table.concat(parts, " | ")) end
    end
    -- grip: each hand keeps one world row for 4 consecutive frames (its grip), moving only while reaching
    local gripOk = true
    for _, module in ipairs({ "LeftHand", "RightHand" }) do
      local rows = worldRows[module]
      local best, run = 0, 1
      for f = 2, PROPS.FRAMES do
        if rows[f] == rows[f - 1] then run = run + 1 else if run > best then best = run end run = 1 end
      end
      if run > best then best = run end
      if best < 4 then gripOk = false end
    end
    if not gripOk then totals.gripBad = totals.gripBad + 1 end
    print(string.format("%s_%s hand-to-prop: min overlap px per hand per frame = %d (not covered by Head: %d), max |hand centre - %s centre| = %.1f px, grip rows fixed 4 frames: %s",
      v[2], dir, minTouch, minVisible, v[1] == "ladder" and "rail" or "rope", maxOffAxis, gripOk and "yes" or "NO"))
    if dir == "N" then for _, l in ipairs(lines) do print(l) end end
  end
end

-- feet: the lowest Legs row of each clip (the planted feet) against the shipped stance
for _, v in ipairs(variants) do
  for _, dir in ipairs(CLIMB_DIRS) do
    local sprite = sprites[v[2] .. "_" .. dir]
    local stance = Image { fromFile = CHAR .. "/Legs/Directions/Player-Legs-" .. dir .. ".png" }
    local sb = bbox(stance)
    local rows = {}
    for f = 1, PROPS.FRAMES do rows[#rows + 1] = bbox(layerImage(sprite, "Legs", f)).y1 end
    print(string.format("%s_%s feet bottom rows per frame = %s (stance %d)", v[2], dir, table.concat(rows, ","), sb.y1))
  end
end

---------------------------------------------------------------------------
-- Climb: hands against the body, ladder leg lengths, rope legs against the previous build
---------------------------------------------------------------------------
-- empty px between a hand and the nearest Body/Head pixel (0 = touching or overlapping), Chebyshev metric
local function handGap(hand, body, head)
  local pts, hp = {}, {}
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      if alphaOf(hand:getPixel(x, y)) ~= 0 then hp[#hp + 1] = { x, y } end
      if alphaOf(body:getPixel(x, y)) ~= 0 or alphaOf(head:getPixel(x, y)) ~= 0 then pts[#pts + 1] = { x, y } end
    end
  end
  local best = 1e9
  for _, h in ipairs(hp) do
    for _, p in ipairs(pts) do
      local d = math.max(math.abs(h[1] - p[1]), math.abs(h[2] - p[2]))
      if d < best then best = d end
    end
  end
  return math.max(0, best - 1)
end

for _, v in ipairs(variants) do
  for _, dir in ipairs(CLIMB_DIRS) do
    local sprite = sprites[v[2] .. "_" .. dir]
    local lo, hi, perFrame = 1e9, -1, {}
    for f = 1, PROPS.FRAMES do
      local body, head = layerImage(sprite, "Body", f), layerImage(sprite, "Head", f)
      local g = {}
      for _, module in ipairs({ "LeftHand", "RightHand" }) do
        local gap = handGap(layerImage(sprite, module, f), body, head)
        if gap < lo then lo = gap end
        if gap > hi then hi = gap end
        g[#g + 1] = (module == "LeftHand" and "L" or "R") .. gap
      end
      perFrame[#perFrame + 1] = table.concat(g, "/")
    end
    print(string.format("%s_%s hand-to-Body/Head gap px: min %d, max %d (per frame L/R: %s)", v[2], dir, lo, hi, table.concat(perFrame, " ")))
  end
end

-- ladder legs: per leg (screen-left x<=47, screen-right x>=48) x-extent and length (rows) per frame
for _, dir in ipairs(CLIMB_DIRS) do
  local sprite = sprites["ClimbLadder_" .. dir]
  local ext, lens, bottoms = { left = {}, right = {} }, { left = {}, right = {} }, {}
  local extentConst = { left = true, right = true }
  local first = {}
  for f = 1, PROPS.FRAMES do
    local legs = layerImage(sprite, "Legs", f)
    for _, side in ipairs({ "left", "right" }) do
      local x0, y0, x1, y1 = FRAME, FRAME, -1, -1
      for y = 0, FRAME - 1 do
        for x = (side == "left") and 0 or 48, (side == "left") and 47 or FRAME - 1 do
          if alphaOf(legs:getPixel(x, y)) ~= 0 then
            if x < x0 then x0 = x end
            if y < y0 then y0 = y end
            if x > x1 then x1 = x end
            if y > y1 then y1 = y end
          end
        end
      end
      local key = x0 .. "-" .. x1
      ext[side][f] = key
      lens[side][f] = y1 - y0 + 1
      if not first[side] then first[side] = key end
      if key ~= first[side] then extentConst[side] = false end
      if side == "left" then bottoms[f] = y1 else bottoms[f] = bottoms[f] .. "/" .. y1 end
    end
  end
  print(string.format("ClimbLadder_%s legs x-extent per frame: left %s | right %s -> constant: left %s, right %s", dir,
    table.concat(ext.left, " "), table.concat(ext.right, " "), tostring(extentConst.left), tostring(extentConst.right)))
  print(string.format("ClimbLadder_%s leg length (rows) per frame: left %s | right %s; foot bottom rows left/right: %s", dir,
    table.concat(lens.left, ","), table.concat(lens.right, ","), table.concat(bottoms, " ")))
  if not (extentConst.left and extentConst.right) then totals.bad = totals.bad + 1 end
end

-- rope legs must equal the previous build
if VS_PREV then
  local diff = 0
  for _, dir in ipairs(CLIMB_DIRS) do
    local prev = Sprite { fromFile = VS_PREV .. "/ClimbRope_" .. dir .. ".aseprite" }
    local n = 0
    for f = 1, PROPS.FRAMES do n = n + diffCount(layerImage(sprites["ClimbRope_" .. dir], "Legs", f), layerImage(prev, "Legs", f)) end
    prev:close()
    print(string.format("ClimbRope_%s Legs layer vs previous build: diff px = %d", dir, n))
    diff = diff + n
  end
  totals.ropeLegDiff = diff
end

end -- RUN_BASE
-- Land frame 6 against the shipped stance of every Set part (Idle frame 1): it must be
-- 0 px in all six facings (SW/NW are built from the shipped Set SW/NW sprites, not flipped from SE/NE).
-- 0 px in all six facings (SW/NW are built from the shipped Set SW/NW sprites, not flipped from SE/NE).
for _, skin in ipairs(SK.SKINS) do
  if CHECK[skin.name] and not SK.isBase(skin) then
    local total, perDir = 0, {}
    for _, dir in ipairs(DIRS) do
      local sprite = sprites["Land_" .. dir]
      local n = 0
      for _, module in ipairs(MODULES) do
        n = n + diffCount(layerImage(sprite, module, 6, skin.name), SK.stance(skin, module, dir))
      end
      total = total + n
      perDir[#perDir + 1] = dir .. "=" .. n
    end
    totals.landSetMismatch = (totals.landSetMismatch or 0) + total
    print(string.format("Land frame 6 vs shipped Set stance [%s]: per-layer diff px over the six facings = %d (%s)", skin.name, total, table.concat(perDir, " ")))
  end
end


---------------------------------------------------------------------------
-- Sets: registration of every Set part on the Base module it dresses, in every facing (SW/NW against the shipped SW/NW
-- stance of the Set and of the Base). Per skin, file, frame and module, against the same module measured on the shipped stances:
--   translation   when the Base layer is its stance moved by whole pixels (dx, dy; Legs: each leg on its own), the Set
--                 layer must be its stance moved by exactly the same shifts
--   top/bottom    otherwise (rows removed or added): (set bbox top/bottom) - (base bbox top/bottom) must equal the stance
--                 difference (Legs: per leg side)
--   detached      Set pixels farther than 1 px from every Base pixel of the same module must not exceed the stance count
--   canvas        every pixel of every layer of the skin lies inside the scan window (x 24-71, y 16-71), far from the
--                 canvas border, so nothing is clipped (extent printed per skin)
-- Informational (not failures): left/right extent difference changed vs the stance; Base pixels of the module that the
-- Set part no longer covers, against the stance count ("show-through").
---------------------------------------------------------------------------
-- The registration scans only look at this window (every skin pixel of every layer is checked to lie inside it by
-- the alpha/palette pass, which also records the extremes): it keeps the check inside the run_lua time limit.
local WX0, WY0, WX1, WY1 = 24, 16, 71, 71

local function bboxOf(img, x0lim, x1lim)
  local bx0, by0, bx1, by1, n = FRAME, FRAME, -1, -1, 0
  for y = WY0, WY1 do
    for x = math.max(WX0, x0lim or 0), math.min(WX1, x1lim or FRAME - 1) do
      if alphaOf(img:getPixel(x, y)) ~= 0 then
        n = n + 1
        if x < bx0 then bx0 = x end
        if y < by0 then by0 = y end
        if x > bx1 then bx1 = x end
        if y > by1 then by1 = y end
      end
    end
  end
  return { x0 = bx0, y0 = by0, x1 = bx1, y1 = by1, n = n }
end

local function shiftedImg(img, dx, dy)
  local out = Image(FRAME, FRAME, ColorMode.RGB)
  out:clear()
  out:drawImage(img, Point(dx, dy))
  return out
end

local function sameImage(a, b)
  for y = WY0, WY1 do
    for x = WX0, WX1 do
      local ca, cb = a:getPixel(x, y), b:getPixel(x, y)
      local oa, ob = alphaOf(ca) ~= 0, alphaOf(cb) ~= 0
      if oa ~= ob or (oa and colorKey(ca) ~= colorKey(cb)) then return false end
    end
  end
  return true
end

-- Set pixels with no Base pixel of the same module within Chebyshev distance 1, and Base pixels the Set no longer covers
local function detachedAndUncovered(setImg, baseImg)
  local baseSet = {}
  for y = WY0, WY1 do
    for x = WX0, WX1 do
      if alphaOf(baseImg:getPixel(x, y)) ~= 0 then baseSet[y * FRAME + x] = true end
    end
  end
  local detached, uncovered = 0, 0
  for y = WY0, WY1 do
    for x = WX0, WX1 do
      if alphaOf(setImg:getPixel(x, y)) ~= 0 then
        local near = false
        for dy = -1, 1 do
          for dx = -1, 1 do
            if baseSet[(y + dy) * FRAME + (x + dx)] and x + dx >= 0 and x + dx < FRAME then near = true end
          end
        end
        if not near then detached = detached + 1 end
      elseif baseSet[y * FRAME + x] then
        uncovered = uncovered + 1
      end
    end
  end
  return detached, uncovered
end

-- stance columns [x0, x1] only (one leg)
local function columnsOf(img, x0, x1)
  local out = Image(FRAME, FRAME, ColorMode.RGB)
  out:clear()
  for y = WY0, WY1 do
    for x = math.max(WX0, x0), math.min(WX1, x1) do
      local c = img:getPixel(x, y)
      if alphaOf(c) ~= 0 then out:drawPixel(x, y, c) end
    end
  end
  return out
end

-- every opaque pixel of `part` moved by (dx, dy) lands on an opaque pixel of `layer` (colours are compared by the caller's union test)
local function movedSubset(part, dx, dy, layer)
  for y = WY0, WY1 do
    for x = WX0, WX1 do
      local c = part:getPixel(x, y)
      if alphaOf(c) ~= 0 then
        local tx, ty = x + dx, y + dy
        if tx < 0 or tx >= FRAME or ty < 0 or ty >= FRAME then return false end
        if alphaOf(layer:getPixel(tx, ty)) == 0 then return false end
      end
    end
  end
  return true
end

-- Legs of the Base layer as two independently moved legs (screen-left cols 0-47, screen-right cols 48-95 of the stance):
-- returns { {dxL, dyL, dxR, dyR}, ... } for every pair whose union equals the Base layer exactly (usually one pair)
local function legTranslations(baseStance, baseLayer)
  local parts = { columnsOf(baseStance, 0, 47), columnsOf(baseStance, 48, FRAME - 1) }
  local cands = { {}, {} }
  for side = 1, 2 do
    for dx = -3, 3 do
      for dy = -4, 3 do
        if movedSubset(parts[side], dx, dy, baseLayer) then cands[side][#cands[side] + 1] = { dx, dy } end
      end
    end
  end
  -- either leg may be the one drawn on top where the two overlap (SW/NW draw the mirrored order of SE/NE)
  local found = {}
  for _, l in ipairs(cands[1]) do
    for _, r in ipairs(cands[2]) do
      for _, leftFirst in ipairs({ true, false }) do
        local img = Image(FRAME, FRAME, ColorMode.RGB)
        img:clear()
        local L, R = shiftedImg(parts[1], l[1], l[2]), shiftedImg(parts[2], r[1], r[2])
        img:drawImage(leftFirst and L or R, Point(0, 0))
        img:drawImage(leftFirst and R or L, Point(0, 0))
        if sameImage(img, baseLayer) then found[#found + 1] = { l[1], l[2], r[1], r[2], leftFirst } end
      end
    end
  end
  return found
end

local regTotals = { frames = 0, translation = 0, translationFail = 0, edgeFail = 0, detachedFail = 0, borderFail = 0 }
local regInfo = {} -- [skin] = { extentChanged = {...}, showThrough = {...} }
local regFailLines = {}
local stanceMeasure = {}

local function measureStance(skin, module, dir)
  local key = skin.name .. "/" .. module .. "/" .. dir
  if not stanceMeasure[key] then
    local img = SK.stance(skin, module, dir)
    local base = SK.stance(SK.BASE, module, dir)
    local m = { set = bboxOf(img), base = bboxOf(base) }
    m.detached, m.uncovered = detachedAndUncovered(img, base)
    if module == "Legs" then
      m.setL, m.baseL = bboxOf(img, 0, 47), bboxOf(base, 0, 47)
      m.setR, m.baseR = bboxOf(img, 48, FRAME - 1), bboxOf(base, 48, FRAME - 1)
    end
    stanceMeasure[key] = m
  end
  return stanceMeasure[key]
end

for _, skin in ipairs(SK.SKINS) do
  if not SK.isBase(skin) then regInfo[skin.name] = { extentChanged = {}, showThrough = {} } end
end

for _, anim in ipairs(ANIMS) do
  local name, count = anim[1], anim[2]
  for _, dir in ipairs(anim[4]) do
    do
      local sprite = sprites[name .. "_" .. dir]
      for _, skin in ipairs(SK.SKINS) do
        if not SK.isBase(skin) and CHECK[skin.name] then
          for f = 1, count do
            for _, module in ipairs(MODULES) do
              regTotals.frames = regTotals.frames + 1
              local label = string.format("%s %s_%s f%d %s", skin.name, name, dir, f, module)
              local setImg, baseImg = layerImage(sprite, module, f, skin.name), layerImage(sprite, module, f, "Base")
              local sm = measureStance(skin, module, dir)
              local sb, bb = bboxOf(setImg), bboxOf(baseImg)

              -- translation: the Base layer is its stance moved by whole pixels (Legs: each leg on its own)
              local baseStance, setStance = SK.stance(SK.BASE, module, dir), SK.stance(skin, module, dir)
              local translated = false
              if module == "Legs" then
                local pairsFound = legTranslations(baseStance, baseImg)
                if #pairsFound > 0 then
                  translated = true
                  local okAny = false
                  for _, t in ipairs(pairsFound) do
                    local img = Image(FRAME, FRAME, ColorMode.RGB)
                    img:clear()
                    local L, R = shiftedImg(columnsOf(setStance, 0, 47), t[1], t[2]), shiftedImg(columnsOf(setStance, 48, FRAME - 1), t[3], t[4])
                    img:drawImage(t[5] and L or R, Point(0, 0))
                    img:drawImage(t[5] and R or L, Point(0, 0))
                    if sameImage(img, setImg) then okAny = true end
                  end
                  regTotals.translation = regTotals.translation + 1
                  if not okAny then
                    regTotals.translationFail = regTotals.translationFail + 1
                    regFailLines[#regFailLines + 1] = "translation mismatch: " .. label .. " (legs moved independently)"
                  end
                end
              else
                local dx, dy = bb.x0 - sm.base.x0, bb.y0 - sm.base.y0
                if sameImage(baseImg, shiftedImg(baseStance, dx, dy)) then
                  translated = true
                  regTotals.translation = regTotals.translation + 1
                  if not sameImage(setImg, shiftedImg(setStance, dx, dy)) then
                    regTotals.translationFail = regTotals.translationFail + 1
                    regFailLines[#regFailLines + 1] = "translation mismatch: " .. label .. " (base moved " .. dx .. "," .. dy .. ")"
                  end
                end
              end

              -- top / bottom of the Set part relative to the Base module (row-operation frames; a translation is exact above)
              local function edgesOk(setB, baseB, stSet, stBase, tag)
                if baseB.n == 0 or setB.n == 0 then return true end
                local ok = (setB.y0 - baseB.y0 == stSet.y0 - stBase.y0) and (setB.y1 - baseB.y1 == stSet.y1 - stBase.y1)
                if not ok then
                  regTotals.edgeFail = regTotals.edgeFail + 1
                  regFailLines[#regFailLines + 1] = string.format("top/bottom offset %s%s: set-base top %d bottom %d, stance %d / %d", label, tag,
                    setB.y0 - baseB.y0, setB.y1 - baseB.y1, stSet.y0 - stBase.y0, stSet.y1 - stBase.y1)
                end
                return ok
              end
              if not translated then
                if module == "Legs" then
                  -- only frames where the legs keep their columns (squash/stretch), so the cut at column 47 is clean
                  edgesOk(bboxOf(setImg, 0, 47), bboxOf(baseImg, 0, 47), sm.setL, sm.baseL, " (left leg)")
                  edgesOk(bboxOf(setImg, 48, FRAME - 1), bboxOf(baseImg, 48, FRAME - 1), sm.setR, sm.baseR, " (right leg)")
                else
                  edgesOk(sb, bb, sm.set, sm.base, "")
                end
              end

              -- left / right extent relative to the Base module (informational)
              if sb.n > 0 and bb.n > 0 and ((sb.x0 - bb.x0 ~= sm.set.x0 - sm.base.x0) or (sb.x1 - bb.x1 ~= sm.set.x1 - sm.base.x1)) then
                local info = regInfo[skin.name].extentChanged
                info[#info + 1] = string.format("%s_%s f%d %s", name, dir, f, module)
              end

              -- detached pixels and show-through
              local detached, uncovered = detachedAndUncovered(setImg, baseImg)
              if detached > sm.detached then
                regTotals.detachedFail = regTotals.detachedFail + 1
                regFailLines[#regFailLines + 1] = string.format("detached Set px %s: %d (stance %d)", label, detached, sm.detached)
              end
              if uncovered ~= sm.uncovered then
                local info = regInfo[skin.name].showThrough
                info[#info + 1] = string.format("%s_%s f%d %s %+d", name, dir, f, module, uncovered - sm.uncovered)
              end

            end
          end
        end
      end
    end
  end
end
for _, skin in ipairs(SK.SKINS) do
  local st = skinStats[skin.name]
  if CHECK[skin.name] and (st.minX < WX0 or st.maxX > WX1 or st.minY < WY0 or st.maxY > WY1) then
    regTotals.borderFail = regTotals.borderFail + 1
    regFailLines[#regFailLines + 1] = string.format("%s has opaque pixels outside the scan window x %d-%d y %d-%d (extent x %d-%d y %d-%d): clipped or detached?",
      skin.name, WX0, WX1, WY0, WY1, st.minX, st.maxX, st.minY, st.maxY)
  end
end
print(string.format("registration (Sets checked in this run x facings x frames x 5 modules = %d cases): Base layer is a pure translation of its stance in %d, Set layer mismatching that exact translation: %d; top/bottom offset failures: %d; detached-pixel failures: %d; canvas-border failures: %d",
  regTotals.frames, regTotals.translation, regTotals.translationFail, regTotals.edgeFail, regTotals.detachedFail, regTotals.borderFail))
for _, l in ipairs(regFailLines) do print("  " .. l) end
for _, skin in ipairs(SK.SKINS) do
  local info = regInfo[skin.name]
  if info and CHECK[skin.name] then
    print(string.format("  %s: left/right extent offset changed vs stance in %d cases (info); Base px showing through differently than in the stance in %d cases (info)",
      skin.name, #info.extentChanged, #info.showThrough))
    if #info.showThrough > 0 then print("    show-through (module +px more Base px visible than in the stance): " .. table.concat(info.showThrough, "; ")) end
    if #info.extentChanged > 0 then print("    extent: " .. table.concat(info.extentChanged, "; ")) end
  end
end

for _, skin in ipairs(SK.SKINS) do
  local st = skinStats[skin.name]
  if CHECK[skin.name] then print(string.format("skin %-12s opaque px %6d, partial alpha px %d, colours outside its palette px %d, mirror composite diff px %d, per-layer mirror diff px %d, opaque extent x %d-%d y %d-%d",
    skin.name, st.opaque, st.partial, st.foreign, st.mirror, st.mirrorLayer, st.minX, st.maxX, st.minY, st.maxY)) end
end

for _, line in ipairs(loopLines) do print(line) end
for _, s in pairs(sprites) do s:close() end
print(string.format("ropeLegDiffPx(vs VS_PREV)=%s", tostring(totals.ropeLegDiff)))
local setBad = regTotals.translationFail + regTotals.edgeFail + regTotals.detachedFail + regTotals.borderFail
for _, skin in ipairs(SK.SKINS) do
  local st = skinStats[skin.name]
  setBad = setBad + st.partial + st.foreign + st.mirror + st.mirrorLayer
end
print("SET TOTALS failures (structure counted in metadataFailures) = " .. (setBad + (totals.landSetMismatch or 0)))
print(string.format("TOTALS files=%d metadataFailures=%d partialAlphaPx=%d foreignColorPx=%d mirrorDiffPx=%d handHeadOverlapPx(Fall/Land)=%d climbHandHandOverlapPx=%d climbHandsOffProp=%d climbGripFailures=%d splitFrames=%d landMismatchPx=%d",
  totals.files, totals.bad, totals.partialAlpha, totals.foreignColor, totals.mirrorDiff, totals.handHead, totals.handHand, totals.offProp, totals.gripBad, totals.split, totals.landMismatch))
