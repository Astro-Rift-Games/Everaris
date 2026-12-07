-- Round-trip check of the exported sheets (ART-51). Runs inside Aseprite (run_lua). Reads the PNGs back from disk and compares
-- them with the sources:
--   F1  every sheet exists and is (frames x 96) x 96 RGBA (the hard-alpha check is done outside, on the PNG bytes);
--   F2a each strip frame equals the source layer's frame drawn on a 96x96 canvas (0 px diff);
--   F2b per clip, facing, skin and frame, compositing the exported strips in the clip's layer order (per module the Base
--       strip, then for a Set the Set part strip; skins.lua compositeOf) equals the composite of the source file (0 px diff);
--       the source composite is built from the .aseprite layers, the exported one only from the PNGs.
-- Required globals: VS_ROOT, VS_CHAR. Optional: VS_EXPORT_OUT (folder to check, default VS_CHAR), VS_ONLY, VS_DIRS, VS_SKINS.

local SK = dofile(assert(VS_ROOT, "VS_ROOT is not set") .. "/tools/skins.lua")
local OUT = VS_EXPORT_OUT or VS_CHAR
local FRAME = SK.FRAME

local CLIPS = {
  { "ClimbLadder", 8, { "N", "NE", "NW" } },
  { "ClimbRope", 8, { "N", "NE", "NW" } },
  { "Fall", 4, { "S", "N", "SE", "NE", "SW", "NW" } },
  { "Land", 6, { "S", "N", "SE", "NE", "SW", "NW" } },
}

local function listed(filter, value)
  if not filter then return true end
  for _, v in ipairs(filter) do if v == value then return true end end
  return false
end

local function sheetPath(skin, module, clip, dir)
  local part = skin.parts[module]
  if SK.isBase(skin) then
    return OUT .. "/" .. module .. "/" .. clip .. "/Player-" .. module .. "-" .. clip .. "-" .. dir .. "-Sheet.png"
  end
  return OUT .. "/Sets/Sets/" .. skin.name .. "/" .. clip .. "/Set-" .. skin.name .. "-" .. part .. "-" .. clip .. "-" .. dir .. "-Sheet.png"
end

local function groupOf(sprite, name)
  for _, g in ipairs(sprite.layers) do
    if g.isGroup and g.name == name then return g end
  end
  error("no group " .. name)
end

local function layerOf(group, name)
  for _, layer in ipairs(group.layers) do
    if layer.name == name then return layer end
  end
  error("no layer " .. name)
end

local function diffCount(a, b)
  if a.bytes == b.bytes then return 0 end
  local n = 0
  for y = 0, FRAME - 1 do
    for x = 0, FRAME - 1 do
      if a:getPixel(x, y) ~= b:getPixel(x, y) then n = n + 1 end
    end
  end
  return n
end

local function frameOf(strip, frame)
  return Image(strip, Rectangle((frame - 1) * FRAME, 0, FRAME, FRAME))
end

local T = { sheets = 0, missing = 0, badSize = 0, layerDiff = 0, compositeDiff = 0, frames = 0, composites = 0 }
local widths = {}

for _, clip in ipairs(CLIPS) do
  local name, count = clip[1], clip[2]
  if listed(VS_ONLY, name) then
    for _, dir in ipairs(clip[3]) do
      if listed(VS_DIRS, dir) then
        local sprite = Sprite { fromFile = VS_ROOT .. "/aseprite/" .. name .. "_" .. dir .. ".aseprite" }
        local strips = {}
        for _, skin in ipairs(SK.SKINS) do
          strips[skin.name] = {}
          for _, module in ipairs(SK.MODULES) do
            local path = sheetPath(skin, module, name, dir)
            if not app.fs.isFile(path) then
              T.missing = T.missing + 1
              print("missing " .. path)
            else
              local img = Image { fromFile = path }
              T.sheets = T.sheets + 1
              widths[img.width] = (widths[img.width] or 0) + 1
              if img.width ~= FRAME * count or img.height ~= FRAME or img.colorMode ~= ColorMode.RGB then
                T.badSize = T.badSize + 1
                print("bad size " .. path .. " " .. img.width .. "x" .. img.height)
              else
                strips[skin.name][module] = img
                local layer = layerOf(groupOf(sprite, skin.name), skin.parts[module])
                for frame = 1, count do
                  local canvas = Image(FRAME, FRAME, ColorMode.RGB)
                  canvas:clear()
                  local cel = layer:cel(frame)
                  if cel then canvas:drawImage(cel.image, cel.position) end
                  local d = diffCount(frameOf(img, frame), canvas)
                  T.frames = T.frames + 1
                  if d > 0 then
                    T.layerDiff = T.layerDiff + d
                    print("layer diff " .. path .. " frame " .. frame .. ": " .. d .. " px")
                  end
                end
              end
            end
          end
        end
        -- composite of the exported strips in the clip's layer order, against the composite of the source file
        local order = SK.layerOrder(name, dir)
        for _, skin in ipairs(SK.SKINS) do
          for frame = 1, count do
            local img = Image(FRAME, FRAME, ColorMode.RGB)
            img:clear()
            for _, module in ipairs(order) do
              local base, own = strips.Base[module], strips[skin.name][module]
              if base and own then
                img:drawImage(frameOf(base, frame), Point(0, 0))
                if not SK.isBase(skin) then img:drawImage(frameOf(own, frame), Point(0, 0)) end
              end
            end
            local d = diffCount(img, SK.compositeOf(sprite, frame, skin.name))
            T.composites = T.composites + 1
            if d > 0 then
              T.compositeDiff = T.compositeDiff + d
              print(string.format("composite diff %s_%s %s frame %d: %d px", name, dir, skin.name, frame, d))
            end
          end
        end
        sprite:close()
      end
    end
  end
end

local w = {}
for width, n in pairs(widths) do w[#w + 1] = width .. "px x" .. n end
table.sort(w)
print(string.format("verify_sheets: %d sheets (%s), missing %d, bad size %d; layer frames %d (diff px %d); composites %d (diff px %d)",
  T.sheets, table.concat(w, ", "), T.missing, T.badSize, T.frames, T.layerDiff, T.composites, T.compositeDiff))
