-- Normal-map sheet exporter (ART-51). Runs inside Aseprite (run_lua). For every clip, facing, skin and module it writes the
-- `_NormalMap` companion of the sheet that export_sheets.lua writes:
--   Base : <OUT>/<Module>/<Clip>/Player-<Module>-<Clip>-<dir>-Sheet_NormalMap.png
--   Sets : <OUT>/Sets/Sets/<Set>/<Clip>/Set-<Set>-<Part>-<Clip>-<dir>-Sheet_NormalMap.png
-- Required globals: VS_ROOT (ArtSource/VerticalStates), VS_CHAR (Assets/Art/Character, read only).
-- Optional globals: VS_EXPORT_OUT (default: a scratch folder is required, there is no default), VS_ONLY, VS_DIRS, VS_SKINS,
-- VS_EXPORT_MODULES (same meaning as in export_sheets.lua).
--
-- Nothing is drawn. The source of every normal pixel is frame 1 of the shipped Idle `_NormalMap` sheet of the part
--   Base : <Module>/Idle/Player-<Module>-Idle-<dir>-Sheet_NormalMap.png
--   Sets : Sets/Sets/<Set>/Idle/Set-<Set>-<Part>-Idle-<dir>-Sheet_NormalMap.png
-- which the shipped sheets paint over an opaque flat background (BG = 128,128,255,255). Frame plans are the ones of the colour
-- sheets (vertical_states.lua in library mode: planFrame / renderFrame / mirrorPlan, unchanged), applied to the normal stance:
--   * the normal stance is masked with the colour stance (silhouette = opaque colour pixels), moved by the plan exactly like the
--     colour pixels (whole-pixel shifts, rows removed or duplicated, grip placement), then composited over BG, so every vacated
--     pixel is BG and the non-BG pixels are exactly the colour sheet's opaque pixels;
--   * normals are never flipped (a flip needs the red channel inverted): SW / NW, for every skin including Base, render
--     mirrorPlan(plan of SE / NE) on the shipped SW / NW Idle normal source.
-- The export asserts, per source part, that the normal and the colour stance share the silhouette (no BG pixel inside it, only
-- BG outside it).

local ROOT = assert(VS_ROOT, "VS_ROOT is not set")
local OUT = assert(VS_EXPORT_OUT, "VS_EXPORT_OUT is not set (export to a scratch folder, then write_normal_metas.py)")
local SK = dofile(ROOT .. "/tools/skins.lua")
VS_LIBRARY = true
local VSB = dofile(ROOT .. "/tools/vertical_states.lua")
VS_LIBRARY = nil

local FRAME = SK.FRAME
local rgba, alphaOf = app.pixelColor.rgba, app.pixelColor.rgbaA
local BG = rgba(128, 128, 255, 255)

local function listed(filter, value)
  if not filter then return true end
  for _, v in ipairs(filter) do if v == value then return true end end
  return false
end

local function normalPath(skin, module, dir)
  local part = skin.parts[module]
  if SK.isBase(skin) then
    return VS_CHAR .. "/" .. module .. "/Idle/Player-" .. module .. "-Idle-" .. dir .. "-Sheet_NormalMap.png"
  end
  return VS_CHAR .. "/Sets/Sets/" .. skin.name .. "/Idle/Set-" .. skin.name .. "-" .. part .. "-Idle-" .. dir .. "-Sheet_NormalMap.png"
end

local cache = {}
-- Normal stance of a part: frame 1 of its Idle normal sheet, kept only where the colour stance is opaque (transparent elsewhere).
local function normalStance(skin, module, dir)
  local path = normalPath(skin, module, dir)
  if cache[path] then return cache[path] end
  local sheet = Image { fromFile = path }
  assert(sheet, "missing normal source: " .. path)
  assert(sheet.colorMode == ColorMode.RGB and sheet.width == FRAME * 6 and sheet.height == FRAME, "unexpected normal sheet: " .. path)
  local colour = SK.stance(skin, module, dir)
  local out = Image(FRAME, FRAME, ColorMode.RGB)
  out:clear()
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      local n = sheet:getPixel(x, y)
      if alphaOf(colour:getPixel(x, y)) ~= 0 then
        assert(alphaOf(n) == 255 and n ~= BG, string.format("normal source has no normal at a colour pixel (%d,%d): %s", x, y, path))
        out:drawPixel(x, y, n)
      else
        assert(n == BG, string.format("normal source is not BG outside the colour silhouette (%d,%d): %s", x, y, path))
      end
    end
  end
  cache[path] = out
  return out
end

local function sheetPath(skin, module, clip, dir)
  local part = skin.parts[module]
  if SK.isBase(skin) then
    return OUT .. "/" .. module .. "/" .. clip .. "/Player-" .. module .. "-" .. clip .. "-" .. dir .. "-Sheet_NormalMap.png"
  end
  return OUT .. "/Sets/Sets/" .. skin.name .. "/" .. clip .. "/Set-" .. skin.name .. "-" .. part .. "-" .. clip .. "-" .. dir .. "-Sheet_NormalMap.png"
end

local written = 0
for _, anim in ipairs(VSB.ANIMS) do
  if listed(VS_ONLY, anim.name) then
    local plansOf = {}
    local function plans(dir)
      if not plansOf[dir] then
        plansOf[dir] = {}
        for f, spec in ipairs(anim.specs(dir)) do plansOf[dir][f] = VSB.planFrame(dir, spec) end
      end
      return plansOf[dir]
    end
    for _, dir in ipairs(anim.dirs or VSB.DIRS) do
      if listed(VS_DIRS, dir) then
        local source = VSB.MIRROR_OF[dir]
        for _, skin in ipairs(SK.SKINS) do
          if listed(VS_SKINS, skin.name) then
            local strips = {}
            for _, module in ipairs(SK.MODULES) do
              strips[module] = Image(FRAME * anim.count, FRAME, ColorMode.RGB)
              strips[module]:clear()
            end
            for f, plan in ipairs(plans(source or dir)) do
              local layers = VSB.renderFrame(source and VSB.mirrorPlan(plan, dir) or plan, skin, normalStance)
              for _, module in ipairs(SK.MODULES) do
                local canvas = Image(FRAME, FRAME, ColorMode.RGB)
                for y = 0, FRAME - 1 do for x = 0, FRAME - 1 do canvas:drawPixel(x, y, BG) end end
                canvas:drawImage(layers[module], Point(0, 0))
                strips[module]:drawImage(canvas, Point((f - 1) * FRAME, 0))
              end
            end
            for _, module in ipairs(SK.MODULES) do
              if listed(VS_EXPORT_MODULES, module) then
                local out = sheetPath(skin, module, anim.name, dir)
                app.fs.makeAllDirectories(app.fs.filePath(out))
                assert(strips[module]:saveAs(out), "cannot write " .. out)
                written = written + 1
              end
            end
          end
        end
      end
    end
  end
end

print(string.format("export_normals: %d PNG written to %s", written, OUT))
