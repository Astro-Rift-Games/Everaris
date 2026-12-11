-- Builds the equipment enhancement UI sprites (slot frame corners) from pixel grids.
-- Element, grade, armor level and socketed gems are shown with shader effects on the slot,
-- not with icons, letters or socket rows (user decisions, 2026-12-11).
-- Usage (Aseprite): dofile(this file) with OUT_DIR set to the export folder, or call
-- BuildEnhancementUi(outDir). Each sprite is exported as its own PNG.

local function hex(h)
  return Color{ r = tonumber(h:sub(2, 3), 16), g = tonumber(h:sub(4, 5), 16), b = tonumber(h:sub(6, 7), 16), a = 255 }
end

local function definitions()
  local defs = {}
  local function add(name, grid, map) defs[#defs + 1] = { name = name, grid = grid, map = map } end

  -- Slot frame corners by enhancement tier (top-left; mirror for the other corners).
  -- White/grey so the UI Image color tints them.
  local white = { W = hex("#FFFFFF"), g = hex("#BFBFBF") }
  add("frame_corner_t1", { "WWW", "W..", "W.." }, white)
  add("frame_corner_t2", { "WWWWWW", "Wggg..", "Wg....", "Wg....", "W.....", "W....." }, white)
  add("frame_corner_t3", { "WWWWWWWW", "Wgggg...", "Wg......", "Wg..W...", "Wg.WgW..", "W...W...", "W.......", "W......." }, white)
  return defs
end

function BuildEnhancementUi(outDir)
  app.fs.makeAllDirectories(outDir)
  local saved = {}
  for _, d in ipairs(definitions()) do
    local width = 0
    for _, row in ipairs(d.grid) do if #row > width then width = #row end end
    local sprite = Sprite(width, #d.grid, ColorMode.RGB)
    local image = sprite.cels[1].image
    for y, row in ipairs(d.grid) do
      for x = 1, #row do
        local color = d.map[row:sub(x, x)]
        if color then image:drawPixel(x - 1, y - 1, color) end
      end
    end
    sprite:saveCopyAs(app.fs.joinPath(outDir, d.name .. ".png"))
    sprite:close()
    saved[#saved + 1] = d.name .. " " .. width .. "x" .. #d.grid
  end
  return saved
end

if OUT_DIR then
  print(table.concat(BuildEnhancementUi(OUT_DIR), "\n"))
end
