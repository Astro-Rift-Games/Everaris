-- Skins (Base + the six equipment Sets) and where their source sprites live. Runs inside Aseprite (run_lua) via
--   local SK = dofile(VS_ROOT .. "/tools/skins.lua")
-- Shared by the builder, verify.lua and the preview scripts. Required global: VS_CHAR (Assets/Art/Character, read only).
--
-- Source frame used for every Set part: frame 1 (index 0) of the shipped Idle sheet
--   Sets/Sets/<Set>/Idle/Set-<Set>-<Part>-Idle-<dir>-Sheet.png (576x96, 6 frames of 96x96).
-- The Sets ship no Directions folder. For the base modules Directions/Player-<Module>-<dir>.png is pixel-identical to
-- Idle frame 1 (checked for every module and facing), so Idle frame 1 is the matching stance for a Set part.

local CHAR = assert(VS_CHAR, "VS_CHAR is not set")

local M = {}

M.FRAME = 96
M.MODULES = { "Legs", "Body", "LeftHand", "Head", "RightHand" } -- bottom to top, as in NetworkPlayer.prefab

-- Same table as WalkRework/tools/walk_rework.lua (SKINS). parts[module] = shipped part name.
M.SKINS = {
  { name = "Base", parts = { Legs = "Legs", Body = "Body", Head = "Head", LeftHand = "LeftHand", RightHand = "RightHand" } },
  { name = "ArcaneMage", parts = { Legs = "Trousers", Body = "Garb", Head = "Hat", LeftHand = "LeftGlove", RightHand = "RightGlove" } },
  { name = "ArmyRanger", parts = { Legs = "Trousers", Body = "Armor", Head = "Hat", LeftHand = "LeftGlove", RightHand = "RightGlove" } },
  { name = "FireMage", parts = { Legs = "Trousers", Body = "Garb", Head = "Hood", LeftHand = "LeftGlove", RightHand = "RightGlove" } },
  { name = "ForestRanger", parts = { Legs = "Trousers", Body = "LeatherArmor", Head = "Hood", LeftHand = "LeftGlove", RightHand = "RightGlove" } },
  { name = "HeavyArmor", parts = { Legs = "LegPlate", Body = "Breastplate", Head = "Helmet", LeftHand = "LeftGauntlet", RightHand = "RightGauntlet" } },
  { name = "LightArmor", parts = { Legs = "ChainMailTrousers", Body = "ChainMailArmor", Head = "OpenSallet", LeftHand = "LeftGlove", RightHand = "RightGlove" } },
}

M.BASE = M.SKINS[1]

-- Layer order (bottom to top) of a clip file, the same in every group and facing. Climb stacks both hands under the Head;
-- Fall and Land use the sheet order. The SW/NW mirrors stay exact for every skin with this order: where a Set part overlaps a
-- glove (hood, helmet) the overlapping pixels have the same colour in both layers.
local SHEET_ORDER = { "Legs", "Body", "LeftHand", "Head", "RightHand" }
local CLIMB_ORDER = { "Legs", "Body", "LeftHand", "RightHand", "Head" }

function M.layerOrder(clip, dir)
  if clip:sub(1, 5) == "Climb" then return CLIMB_ORDER end
  return SHEET_ORDER
end

function M.isBase(skin) return skin.name == "Base" end

-- Path of the shipped sprite (base stance PNG, or Set Idle sheet) for a skin, module and facing.
function M.stancePath(skin, module, dir)
  local part = skin.parts[module]
  if M.isBase(skin) then
    return CHAR .. "/" .. module .. "/Directions/Player-" .. module .. "-" .. dir .. ".png"
  end
  return CHAR .. "/Sets/Sets/" .. skin.name .. "/Idle/Set-" .. skin.name .. "-" .. part .. "-Idle-" .. dir .. "-Sheet.png"
end

local cache = {}
-- 96x96 stance image: base Directions PNG, or frame 1 of the Set Idle sheet
function M.stance(skin, module, dir)
  local path = M.stancePath(skin, module, dir)
  if not cache[path] then
    local img = Image { fromFile = path }
    assert(img, "missing stance sprite: " .. path)
    assert(img.colorMode == ColorMode.RGB, "stance is not RGBA: " .. path)
    if M.isBase(skin) then
      assert(img.width == M.FRAME and img.height == M.FRAME, "stance is not 96x96: " .. path)
    else
      assert(img.width == M.FRAME * 6 and img.height == M.FRAME, "Idle sheet is not 576x96: " .. path)
      img = Image(img, Rectangle(0, 0, M.FRAME, M.FRAME))
    end
    cache[path] = img
  end
  return cache[path]
end

-- Composite of one frame of a saved .aseprite for a skin, the way the character renders: per module (bottom to top, in the
-- file's layer order) the Base module, then the Set part on top. Skin "Base" is the Base modules alone. The group stacking
-- in the file (all of Base, then all of the Set) differs from this only where a Set part overlaps another module.
function M.compositeOf(sprite, frame, skinName)
  local base, set
  for _, g in ipairs(sprite.layers) do
    if g.isGroup and g.name == "Base" then base = g end
    if g.isGroup and g.name == skinName then set = g end
  end
  assert(base and set, "missing group " .. skinName)
  local img = Image(M.FRAME, M.FRAME, ColorMode.RGB)
  img:clear()
  for i = 1, #base.layers do
    local cel = base.layers[i]:cel(frame)
    if cel then img:drawImage(cel.image, cel.position) end
    if skinName ~= "Base" then
      cel = set.layers[i]:cel(frame)
      if cel then img:drawImage(cel.image, cel.position) end
    end
  end
  return img
end

return M
