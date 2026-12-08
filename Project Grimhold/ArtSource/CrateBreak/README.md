# Crate break states

Static art for a destructible wooden crate: intact, damaged and destroyed. The art is authored in
Aseprite and follows the conventions of `ArtSource/PotBreak/` (64x64 canvas, art at identical
coordinates in every state, hard alpha, restricted palette).

Status: the sprites are imported (Unity import below), have generated normal maps, and are **wired into
`Assets/Prefabs/BreakableObject.prefab`**, the crate breakable (see "Prefab wiring"). The crate has no break
animation: its destruction is a single frame (stump plus debris).

| Folder | Content |
| --- | --- |
| `aseprite/Crate.aseprite` | 64x64 RGBA, 3 frames, 3 layers (`Cracks` above `Base` above `Debris`), tags `Intact`, `Damaged`, `Destroyed`. Editable source. |
| `previews/` | `Crate-Contact.png` (the three states next to `Barrel-V1`, `Chest-Close`, `Pot-Close` and `Coffin-Close` on a Catacombs floor tile, 1x, 4x, plus an 8x close-up of the crate states). Regenerable, not versioned. |

Exports in `Assets/Art/Props/` (each 64x64, transparent background):

| File | Source |
| --- | --- |
| `Crate-Intact.png` | Frame 1 (`Intact`), flattened. |
| `Crate-Damaged.png` | Frame 2 (`Damaged`), flattened. Same silhouette and bounding box as the intact crate, so it can be swapped in place. |
| `Crate-Broken.png` | Frame 3 (`Destroyed`), flattened (`Base` over `Debris`). |
| `Crate-Broken-Base.png` | Frame 3, `Base` layer only (the low stump). |
| `Crate-Broken-Debris.png` | Frame 3, `Debris` layer only (pieces lying on the floor). |
| `Crate-Broken-Debris-Pieces.png` | Same pixels as `Crate-Broken-Debris.png`, sliced into 12 sprites (one per loose piece) so characters can push them. See "Debris pieces". |

## Frames and layers

| Frame | Tag | Layers with content | Shows |
| --- | --- | --- | --- |
| 1 | `Intact` | `Base` | Lid (top face): a raised perimeter frame around a recessed panel of three long horizontal planks (continuous dark seams, one butt joint, one knot), corner brackets and nails. Front face: two corner posts, a recessed panel of horizontal slats (darker) and one diagonal brace (2:1 stair-step, lit upper edge, dark occlusion line below it). |
| 2 | `Damaged` | `Base`, `Cracks` | Same crate (identical `Base`). `Cracks` holds only the changed pixels: a jagged lid crack along one plank that breaks across a seam (light lip on its lit side), a missing splinter at a plank end, and a hole in the front where the brace is snapped (splintered light-tone ends). |
| 3 | `Destroyed` | `Base`, `Debris` | `Base`: low corner of the crate (left post and corner frame with its bracket, plus stepped slat stubs with jagged broken top and right ends and board divisions consistent with the lid/front planks). `Debris`: seven loose boards (three-pixel body: light top/left edge, mid body, dark bottom/right edge; one end cut square, the other splintered; horizontal, vertical and two clean 2:1 diagonals), two small splinters, two nails and one bent bracket lying around it. |

`Base` and `Debris` never share an opaque pixel in frame 3, so they can be rendered separately (stump and debris both
on the floor so characters walk over them; the jar's remains sort the same way).

## Size and projection

- The intact crate is a 24x24 sprite (1.5 tiles at 16 PPU) at bounding box x 20..43, y 20..43, so its centre is
  texel `(32, 32)`. The art is not moved or re-centred in any state.
- 3/4 top-down view like `Chest-Close.png`: the lid (top face) takes rows y 20..32, the front face y 33..43.
  Light comes from the top left.
- Destroyed state: `Base` bbox x 20..40, y 29..43 (the crate footprint, low); `Debris` bbox x 12..49, y 18..49.
  Everything lies on the floor (screen position equals ground position) and stays within 20 px of the centre.
  Every debris piece keeps at least one transparent pixel between its outline and any other piece or the stump.

## Palette

Hard alpha only (0 or 255), no anti-aliasing, no dithering, no baked translucent shadow. Seven colours, all taken
from the wooden props in `Assets/Art/Props/` (`Barrel-V1`, `Barrel-V2`, `Chest-Close`):

| Role | RGB |
| --- | --- |
| Outline / hole interior / darkest | `(55, 8, 8)` |
| Wood deep (occlusion lines, seams, base row) | `(83, 30, 14)` |
| Wood shade | `(89, 39, 25)` |
| Wood mid | `(116, 60, 23)` |
| Wood light (lit edges, grain, fractured ends) | `(158, 92, 37)` |
| Metal light (brackets and nails on the lit side) | `(179, 185, 209)` |
| Metal dark (brackets and nails on the shaded side) | `(139, 147, 175)` |

## Rules

- Plane separation: the lid is built from the light and mid tones, the front face from mid and dark tones.
- Raised members (frame boards, posts, brace, debris boards) have a lit top/left edge and a dark bottom/right edge,
  with a 1-px occlusion line under or beside them; recessed panels (lid planks, front slats) are darker than the
  frame around them and separated by continuous 1-px dark seams; the base row of the front face is the darkest.
- Grain is drawn as short broken streaks of two or more pixels; no single-pixel noise (only nail heads and brackets
  are isolated pixels).
- The damaged state keeps the exact alpha silhouette of the intact one. Damage is drawn only on `Cracks`.
- Metal is used sparingly (corner brackets and nails); the crate has no iron frame or lock, so it does not read as
  `Chest-Close.png`.
- Not included on purpose: loot, particles, glow, break animation.

## Unity import

All five PNGs mirror `Pot-Broken.png.meta`: Sprite, Single, 16 pixels per unit, Point filter, uncompressed, no
mipmaps, tight mesh, alpha is transparency, `sprites: []`. The only difference is the pivot: alignment Custom with
pivot `(0.5, 0.5)` (texel `(32, 32)`, the centre of the crate). Do not use a different pivot: the states and the
stump/debris split overlay each other only if they share it.

## Normal maps

Each of the five sprites has a `<name>_NormalMap.png` next to it, linked as the sprite's `_NormalMap` secondary
texture. They were produced by `SpriteNormalImporter.Generate` (menu `Tools/Grimhold/Sprite Normal Map Generator`)
with the window defaults: silhouette relief 2, luminance detail 1, smoothing 1 pass, tile border `Flat`. The tool
imports them as NormalMap, Point, uncompressed, no mipmaps, 16 PPU. To regenerate one after re-exporting its sprite,
remove the sprite's `_NormalMap` secondary texture, delete the old `_NormalMap.png` and run the generator again
(it refuses a sprite that is already linked).

## Prefab wiring

`BreakableObject.prefab` (the crate) owns the single `BreakableDestructionPresenter` and the `Remains` and
`RemainsShards` renderers, as `ArtSource/PotBreak/README.md` describes for the jar. `JarBreakable.prefab` is its
variant and only overrides sprites, frames, scale and colliders; it inherits the remains' sorting (`Floor`, orders
31 and 30), so jar and crate remains sort identically.

| Presenter field | Value |
| --- | --- |
| `_intactSprite` | `Crate-Intact` |
| `_crackedSprite` | `Crate-Damaged` (shown while alive and damaged) |
| `_baseFrames` | `[Crate-Broken-Base]` on `Remains` (`Floor`, order 31, just above the debris, so characters draw over it) |
| `_shardFrames` | `[Crate-Broken-Debris]` on `RemainsShards` (`Floor`, order 30) |
| `_explosionDurations` | `[0.15]`, one frame held as the remains |

- The crate root is scale 1: the art is 24 px at 16 PPU, so it measures 1.5 x 1.5 world units, the tiles' pixel
  density. The jar overrides the root scale to 2.
- Hit collider 1.5 x 1.5 centred; `WorldBlocker` 1.25 x 0.75 centred 0.375 below the centre (the lower half of the
  art). Pickup drop offsets are stored in local space and doubled relative to the old crate so the world drop
  positions did not change.
- `Remains` and `RemainsShards` are in `_destroyedRenderers` and in the fog visibility renderer list.
- `EditMode` tests in `CrateBreakableTests` and `RaidPropPrefabTests` pin the import settings, layer split, normal
  maps and prefab wiring; `BreakableObjectPlayModeTests` plays the crate's damaged and destroyed states.

## Debris pieces

`Crate-Broken-Debris-Pieces.png` is a byte-for-byte copy of `Crate-Broken-Debris.png` imported as `Multiple`: 12 sprites,
one per 8-connected component of the debris (the boards, splinters, nails and the bracket), named
`Crate-Broken-Debris-Pieces_0` ... `_11`. Order: by the top row of the piece, then by its left column. Each sprite rect
is the tight bounding box of its component (image rows, inclusive, `left, top, right, bottom`):

| Piece | Rect | Piece | Rect |
| --- | --- | --- | --- |
| 0 | 24, 18, 27, 21 | 6 | 38, 33, 40, 35 |
| 1 | 36, 18, 47, 22 | 7 | 14, 34, 18, 42 |
| 2 | 13, 23, 16, 27 | 8 | 12, 45, 15, 48 |
| 3 | 20, 23, 35, 27 | 9 | 21, 45, 32, 49 |
| 4 | 37, 26, 48, 30 | 10 | 37, 45, 49, 49 |
| 5 | 43, 32, 47, 43 | 11 | 17, 47, 19, 49 |

Unity rects count y from the bottom: `y = 63 - bottom`. Import settings are those of `Crate-Broken-Debris.png` except
`Multiple`, and every sprite pivots at its rect centre (alignment Custom, `(0.5, 0.5)`). The texture links the same
`Crate-Broken-Debris_NormalMap.png` as its `_NormalMap` secondary texture (the same asset, not a regenerated copy, so the
lighting is pixel-identical to the static debris when the game swaps one for the other).

Rules: no two rects overlap and every opaque pixel inside a rect belongs to that piece's component (otherwise a pushed
piece would drag a neighbour); the pieces composite back to `Crate-Broken-Debris` pixel for pixel. If the debris art
changes, re-copy the PNG, recompute the components, re-slice (Sprite Editor or `ISpriteEditorDataProvider`) and keep the
order rule. `BreakableDebrisPiecesAssetTests` pin all of this. The game shows the pieces instead of the static debris
only after a live break plays to its end (see `Docs/Architecture/BreakableLootArchitecture.md`, Debris pieces).

## Re-exporting

1. Open `aseprite/Crate.aseprite`, edit the layers of the frame you need (draw in the right frame: tags are 1-based
   frames `Intact` = 1, `Damaged` = 2, `Destroyed` = 3).
2. Export each state with its layer visibility: frames 1 and 2 with all layers visible, frame 3 flattened, and
   frame 3 with only `Base` and with only `Debris`, to the matching file names above (64x64, no trim, no scale).
3. Check: alpha only 0/255, only the seven palette colours, `Crate-Damaged` alpha mask equals `Crate-Intact`,
   `Crate-Broken-Base` and `Crate-Broken-Debris` share no opaque pixel and combine into `Crate-Broken`.
4. Unity keeps the import settings in the `.meta` files; do not delete them (GUIDs). After re-exporting, reimport and
   confirm the importer is still Single with an empty `sprites` list.
