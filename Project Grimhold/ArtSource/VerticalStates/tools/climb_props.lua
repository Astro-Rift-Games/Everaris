-- Shared facts for the ClimbLadder / ClimbRope clips (ART-51). Runs inside Aseprite (run_lua) via
--   local PROPS = dofile(VS_ROOT .. "/tools/climb_props.lua")
-- Used by the builder (hand targets), verify.lua (grip checks) and onprop_preview.lua (previews).
--
-- Alignment (character frame x = prop sprite x + colOffset), all from the shipped assets:
--   * Character module sprites: 96x96, 16 PPU, pivot (0.5, 0.5)  -> frame x 48.0 is the pivot.
--   * Props (Assets/Art/Elevation, Single sprite, 16 PPU, pivot (0.5, 0.5)):
--       PortableLadder_LowerPart.png 24x48 -> pivot x = 12.0 -> colOffset = 48 - 12 = 36
--         rails: sprite x 4-7 and 16-19 (every row), so frame x 40-43 and 52-55;
--         rungs: sprite rows 10-13 + 6k fully opaque between the rails (4 rows, period 6).
--       HangingRope_LowerPart.png 20x48 -> pivot x = 10.0 -> colOffset = 48 - 10 = 38
--         rope: sprite x 8-12 (5 px, every row), so frame x 46-50; knots (x 7-13) on rows 15-16 + 10k.
--   * In game the climber root is lerped between the connection's anchors, which share the
--     connection transform's x (NetworkDeployableConnection.cs:54-63) and EntityElevationNetworkController.cs:374-376
--     writes only that position: the prop pivot and the character pivot coincide in x.
--   * Sorting: props are on sorting layer Floor (DeployableConnection parts, orders 16 and 28), the character modules
--     on layer Characters (NetworkPlayer.prefab) which is later in TagManager: the character draws in front of the prop.
--   * Vertical alignment is NOT fixed by the code (the climber moves continuously along the prop); previews pick a phase.

local M = {}

M.FRAME = 96
M.FRAMES = 8
M.HAND_SIZE = 4 -- every hand sprite is 4x4

M.ladder = {
  clip = "ClimbLadder",
  file = "PortableLadder_LowerPart.png",
  colOffset = 36,
  tileFirstRow = 10, tilePeriod = 6,       -- repeating section of the shipped sprite (rung = first 4 rows of the period)
  rise = { 1, 2, 1, 2, 1, 2, 1, 2 },       -- px the climber rises between frame f and f+1 (12 px per loop = 2 rungs)
  handRows = { 0, 1, 3, 4, 3, 2, 1, 0 },   -- hand offset (px down from its top row) per frame; frames 1-4 grip (track the rise), 5-8 reach
  handTop = 42,                            -- frame row of the hand's top edge at the highest point of its path (Head rows 37-47, Body 48-53)
  rails = { { 40, 43 }, { 52, 55 } },      -- frame columns of the rails (the stance hands already sit here: x 40-43 / 52-55)
}

M.rope = {
  clip = "ClimbRope",
  file = "HangingRope_LowerPart.png",
  colOffset = 38,
  tileFirstRow = 15, tilePeriod = 10,      -- knot rows are the first 2 of the period
  rise = { 1, 1, 1, 2, 1, 1, 1, 2 },       -- 10 px per loop = one knot
  handRows = { 0, 1, 2, 3, 2, 1, 0, 0 },   -- frames 1-4 grip (track the rise), 5-8 reach
  handTop = 31,                            -- frame row of the hand's top edge at the highest point of its path (Head top row 37; the hands sit just above it)
  -- frame x of each hand's left column. N: 44-47 and 49-52 (a rope column of air between the hands, each hand on two rope
  -- columns). NE (and its exact mirror NW): 44-47 and 48-51, a mirror-symmetric pair so both facings keep every hand on the rope.
  handX = { N = { LeftHand = 44, RightHand = 49 }, NE = { LeftHand = 44, RightHand = 48 } },
  rope = { 46, 50 },
}

-- px the climber has risen before frame t (t is 0-based, any loop)
function M.cum(info, t)
  local total = 0
  for k = 0, t - 1 do total = total + info.rise[(k % M.FRAMES) + 1] end
  return total
end

-- Image of the prop's repeating section tiled over w x h, rung/knot rows starting at row `phase` (mod period).
function M.tile(info, w, h, phase)
  local path = app.fs.filePath(VS_CHAR) .. "/Elevation/" .. info.file
  local src = assert(Image { fromFile = path }, "missing prop sprite: " .. path)
  local out = Image(w, h, ColorMode.RGB)
  out:clear()
  for y = 0, h - 1 do
    local sy = info.tileFirstRow + ((y - phase) % info.tilePeriod)
    for x = 0, src.width - 1 do
      local c = src:getPixel(x, sy)
      if app.pixelColor.rgbaA(c) ~= 0 then
        local fx = x + info.colOffset
        if fx >= 0 and fx < w then out:drawPixel(fx, y, c) end
      end
    end
  end
  return out
end

return M
