-- Downed builder. Runs inside Aseprite through the Aseprite MCP `run_lua_script` tool (see build.py).
-- Globals: DS_ROOT (ArtSource/DownedStates), VS_CHAR (Assets/Art/Character, read only), DS_CLIP, DS_DIRS (list of facings).
-- Renders tools/downed_recipes.json into aseprite/<Clip>_<dir>.aseprite (seven groups x five module layers), then reopens the
-- saved file and exports one sheet per layer into png/, with the folder and file names of Assets/Art/Character.
local SK = dofile(DS_ROOT .. "/../VerticalStates/tools/skins.lua") -- shipped skins and stance sprites, reused as is
local FRAME, LAST = 96, 95
local alphaOf = app.pixelColor.rgbaA

local file = assert(io.open(DS_ROOT .. "/tools/downed_recipes.json", "r"))
local clip = json.decode(file:read("a"))[DS_CLIP]
file:close()

local function removedAfter(list, v) -- nil when v itself is removed, else how many removed lines lie after it
  local n = 0
  for i = 1, #(list or {}) do
    if list[i] == v then return nil end
    if list[i] > v then n = n + 1 end
  end
  return n
end

local function drawPart(out, img, p)
  local x0, x1 = 0, LAST
  if p.cols then x0, x1 = p.cols[1], p.cols[2] end
  local rot = p.rot or 0
  for y = 0, LAST do
    local sy = removedAfter(p.cutRows, y)
    if sy then
      for x = x0, x1 do
        local c = img:getPixel(x, y)
        local sx = alphaOf(c) ~= 0 and removedAfter(p.cutCols, x)
        if sx then
          local a, b = x + sx, y + sy
          if rot == 90 then a, b = LAST - b, a
          elseif rot == 180 then a, b = LAST - a, LAST - b
          elseif rot == 270 then a, b = b, LAST - a end
          out:drawPixel(a + p.dx, b + p.dy, c)
        end
      end
    end
  end
end

local function sheetPath(skin, module, dir)
  local part = skin.parts[module]
  local folder, name
  if SK.isBase(skin) then
    folder, name = module .. "/" .. DS_CLIP, "Player-" .. module
  else
    folder, name = "Sets/Sets/" .. skin.name .. "/" .. DS_CLIP, "Set-" .. skin.name .. "-" .. part
  end
  folder = DS_ROOT .. "/png/" .. folder
  app.fs.makeAllDirectories(folder)
  return folder .. "/" .. name .. "-" .. DS_CLIP .. "-" .. dir .. "-Sheet.png"
end

app.fs.makeAllDirectories(DS_ROOT .. "/aseprite")
for _, dir in ipairs(DS_DIRS) do
  local frames = clip.frames[dir]
  local count = #frames
  local path = DS_ROOT .. "/aseprite/" .. DS_CLIP .. "_" .. dir .. ".aseprite"
  local sprite = Sprite(FRAME, FRAME, ColorMode.RGB)
  for _ = 2, count do sprite:newEmptyFrame() end
  for i = 1, count do sprite.frames[i].duration = clip.durationMs / 1000 end
  local starter = sprite.layers[1]
  for _, skin in ipairs(SK.SKINS) do
    local group = sprite:newGroup()
    group.name = skin.name
    group.isVisible = SK.isBase(skin)
    for _, module in ipairs(SK.MODULES) do
      local layer = sprite:newLayer()
      layer.name = skin.parts[module]
      layer.parent = group
      for i = 1, count do
        local img = Image(FRAME, FRAME, ColorMode.RGB)
        img:clear()
        local parts = frames[i][module]
        for k = 1, #parts do drawPart(img, SK.stance(skin, module, parts[k].src), parts[k]) end
        sprite:newCel(layer, i, img, Point(0, 0))
      end
    end
  end
  sprite:deleteLayer(starter)
  local tag = sprite:newTag(1, count)
  tag.name = DS_CLIP .. "_" .. dir
  tag.aniDir = AniDir.FORWARD
  if not clip.loop then tag.repeats = 1 end
  sprite:saveAs(path)
  sprite:close()

  sprite = assert(Sprite { fromFile = path }, "cannot reopen " .. path)
  local sheets = 0
  for g, skin in ipairs(SK.SKINS) do
    for l, module in ipairs(SK.MODULES) do
      local layer = sprite.layers[g].layers[l]
      assert(sprite.layers[g].name == skin.name and layer.name == skin.parts[module], "unexpected layer order in " .. path)
      local strip = Image(FRAME * count, FRAME, ColorMode.RGB)
      strip:clear()
      for i = 1, count do
        local cel = layer:cel(i)
        if cel then strip:drawImage(cel.image, Point((i - 1) * FRAME + cel.position.x, cel.position.y)) end
      end
      strip:saveAs(sheetPath(skin, module, dir))
      sheets = sheets + 1
    end
  end
  sprite:close()
  print("OK " .. DS_CLIP .. "_" .. dir .. " frames " .. count .. " sheets " .. sheets)
end
