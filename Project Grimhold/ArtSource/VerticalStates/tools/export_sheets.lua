-- Sheet exporter (ART-51). Runs inside Aseprite (run_lua). For every clip, facing, skin and module it writes one horizontal
-- strip PNG (frames x 96 wide, 96 high, RGBA) holding only that module's layer, named and laid out like the shipped Walk sheets:
--   Base : <OUT>/<Module>/<Clip>/Player-<Module>-<Clip>-<dir>-Sheet.png
--   Sets : <OUT>/Sets/Sets/<Set>/<Clip>/Set-<Set>-<Part>-<Clip>-<dir>-Sheet.png
-- Required globals: VS_ROOT (ArtSource/VerticalStates), VS_CHAR (Assets/Art/Character, read only here, needed by skins.lua).
-- Optional globals:
--   VS_EXPORT_OUT  output root with the layout above (default VS_CHAR; use a scratch folder, then write_sheet_metas.py copies
--                  each PNG into Assets together with its .meta, so the Editor never imports a PNG without its .meta)
--   VS_ONLY        clips, e.g. { "Fall" }          VS_DIRS    facings, e.g. { "S" }
--   VS_SKINS       skin names, e.g. { "Base" }     VS_EXPORT_MODULES  module names (default all five)
-- A single run_lua call times out after 30 s: filter by clip/facing (a clip-facing writes 35 PNGs).
-- Frames are drawn through a 96x96 canvas, so cel pixels outside the frame are clipped like in the composite. The script
-- refuses layers with opacity < 255, a blend mode other than Normal, or cels with opacity < 255 (it would change the pixels).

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
  error("no group " .. name .. " in " .. sprite.filename)
end

local function layerOf(group, name)
  for _, layer in ipairs(group.layers) do
    if layer.name == name then return layer end
  end
  error("no layer " .. name .. " in group " .. group.name)
end

local written, skipped = 0, 0
for _, clip in ipairs(CLIPS) do
  local name, count = clip[1], clip[2]
  if listed(VS_ONLY, name) then
    for _, dir in ipairs(clip[3]) do
      if listed(VS_DIRS, dir) then
        local path = VS_ROOT .. "/aseprite/" .. name .. "_" .. dir .. ".aseprite"
        local sprite = Sprite { fromFile = path }
        assert(sprite, "cannot open " .. path)
        assert(sprite.width == FRAME and sprite.height == FRAME, "unexpected canvas size: " .. path)
        assert(#sprite.frames == count, "unexpected frame count: " .. path)
        for _, skin in ipairs(SK.SKINS) do
          if listed(VS_SKINS, skin.name) then
            local group = groupOf(sprite, skin.name)
            for _, module in ipairs(SK.MODULES) do
              if listed(VS_EXPORT_MODULES, module) then
                local layer = layerOf(group, skin.parts[module])
                assert(not layer.isGroup and layer.opacity == 255 and layer.blendMode == BlendMode.NORMAL,
                  "layer would change pixels (opacity/blend): " .. path .. " " .. skin.name .. "/" .. layer.name)
                local strip = Image(FRAME * count, FRAME, ColorMode.RGB)
                strip:clear()
                for frame = 1, count do
                  local cel = layer:cel(frame)
                  if cel then
                    assert(cel.opacity == 255, "cel opacity < 255: " .. path .. " " .. skin.name .. "/" .. layer.name .. " frame " .. frame)
                    local canvas = Image(FRAME, FRAME, ColorMode.RGB)
                    canvas:clear()
                    canvas:drawImage(cel.image, cel.position)
                    strip:drawImage(canvas, Point((frame - 1) * FRAME, 0))
                  end
                end
                local out = sheetPath(skin, module, name, dir)
                app.fs.makeAllDirectories(app.fs.filePath(out))
                assert(strip:saveAs(out), "cannot write " .. out)
                written = written + 1
              else
                skipped = skipped + 1
              end
            end
          end
        end
        sprite:close()
      end
    end
  end
end

print(string.format("export_sheets: %d PNG written to %s (%d module sheets skipped by VS_EXPORT_MODULES)", written, OUT, skipped))
