# Elevation deployables: Portable Ladder and Rope (ART-49)

Inventory icons, world pickups and installed parts for the two deployable connections of Doc 24
(`NetworkDeployableConnection`): the Portable Ladder and the Rope. This is the technical sheet for
ART-49 scope item 1.

**Status: proposed.** The values below are what the delivered art follows and what the code consumes
today. They still need the agreement with Programming and Level Design, Art and Game Design approval,
and the in-context review listed under "Pending human steps". The EditMode tests listed under "Tests"
pass, but the art has not been reviewed in the Editor or in `CatacombsMap`.

| Folder | Content |
| --- | --- |
| `aseprite/` | One layered `<name>.aseprite` per PNG below, 18 files (10 base sprites and 8 Interactable variants). Layers are kept, the Interactable outline is its own layer; the PNGs are exported from a flattened copy (`saveCopyAs`), the source is never flattened. |
| `png/` | The unwired extras that have no place under `Assets/`: the two 2-cota rope parts and the six installed-part Interactable variants. |
| `previews/` | `Deployables-Context-Preview.png`, `Deployables-Interactable-Preview.png` and `Icons-Preview.png`, 8x nearest-neighbour, composited from the delivered PNGs with a throwaway script that is not part of the repository. |

Layers: ladder parts `Shadow`, `Rails`, `Rungs`, `Hardware`; rope parts `Shadow`, `Shaft`, `Knots`,
`Hardware`; ladder icon/base `Outline`, `Iron`, `Wood`; rope icon/base `Outline`, `Rope`; every
Interactable source adds a top `Interactable` layer (the `e8f4ff` outline). Every file is 8-bit RGBA,
transparent background, no indexed palette.

## Files

All sprites: Single sprite, PPU 16, Point filter, pivot center (0.5, 0.5), alpha is transparency (the
import settings already stored in the existing `.png.meta` files, which are untouched).

| File | Px | World size (u) | Consumed by |
| --- | --- | --- | --- |
| `Assets/Art/Consumables & Utilities/PortableLadder/UTIL_PORTABLE_LADDER-Icon.png` | 16x16 | 1.00 x 1.00 | `UTIL_PORTABLE_LADDER.asset` `_icon` |
| `Assets/Art/Consumables & Utilities/PortableLadder/UTIL_PORTABLE_LADDER-Base.png` | 16x16 | 1.00 x 1.00 | `UTIL_PORTABLE_LADDER.asset` `_worldSprite` |
| `Assets/Art/Consumables & Utilities/Rope/UTIL_ROPE-Icon.png` | 16x16 | 1.00 x 1.00 | `UTIL_ROPE.asset` `_icon` |
| `Assets/Art/Consumables & Utilities/Rope/UTIL_ROPE-Base.png` | 16x16 | 1.00 x 1.00 | `UTIL_ROPE.asset` `_worldSprite` |
| `Assets/Art/Consumables & Utilities/PortableLadder/UTIL_PORTABLE_LADDER-Interactable.png` (+ `.meta`) | 16x16 | 1.00 x 1.00 | none (asserted by `ElevationUtilitySpriteAssetsTests`; no `LootDefinition` field references it) |
| `Assets/Art/Consumables & Utilities/Rope/UTIL_ROPE-Interactable.png` (+ `.meta`) | 16x16 | 1.00 x 1.00 | none (same) |
| `Assets/Art/Elevation/PortableLadder_UpperPart.png` | 32x64 | 2.00 x 4.00 | `DeployableConnectionVisualPresenter._portableLadderUpperPart` |
| `Assets/Art/Elevation/PortableLadder_LowerPart.png` | 32x64 | 2.00 x 4.00 | `DeployableConnectionVisualPresenter._portableLadderLowerPart` |
| `Assets/Art/Elevation/HangingRope_UpperPart.png` | 32x64 | 2.00 x 4.00 | `DeployableConnectionVisualPresenter._ropeUpperPart` |
| `Assets/Art/Elevation/HangingRope_LowerPart.png` | 32x64 | 2.00 x 4.00 | `DeployableConnectionVisualPresenter._ropeLowerPart` |
| `png/HangingRope_UpperPart_2Cotas.png` | 32x64 | 2.00 x 4.00 | none yet (not wired) |
| `png/HangingRope_LowerPart_2Cotas.png` | 32x64 | 2.00 x 4.00 | none yet (not wired) |
| `png/PortableLadder_UpperPart-Interactable.png`, `png/PortableLadder_LowerPart-Interactable.png` | 32x64 each | 2.00 x 4.00 | none (the presenter has no Interactable field) |
| `png/HangingRope_UpperPart-Interactable.png`, `png/HangingRope_LowerPart-Interactable.png` | 32x64 each | 2.00 x 4.00 | none |
| `png/HangingRope_UpperPart_2Cotas-Interactable.png`, `png/HangingRope_LowerPart_2Cotas-Interactable.png` | 32x64 each | 2.00 x 4.00 | none (2-cota rope is not wired either) |

## Base, Icon and Interactable sizes

Measurements of the existing art, not a written rule in any document. Every sprite of the 63 PNGs
under `Assets/Art/Loot/World and Monsters Resources` and of the 10 items under
`Assets/Art/Consumables & Utilities/<Family>/<Family>/` has a 16x16 canvas.

The two new utilities use the same boxes as Lockpick, Throwing Dagger and Rune Compass, on a 16x16
canvas:

| Variant | Drawing size | Portable Ladder and Rope |
| --- | --- | --- |
| `-Icon.png` (inventory) | 14x14, bbox (1,1)-(14,14) | Both Icons. |
| `-Base.png` (world pickup) | 8x8, bbox (4,4)-(11,11) | Both Bases. |
| `-Interactable.png` | 10x10, bbox (3,3)-(12,12) | Both Interactables: the Base pixels unchanged plus a 1 px outline in one extra colour `e8f4ff` (232,244,255,255). |

Interactable outline rule, derived by diffing Base against Interactable on the 10 existing utilities:
the outline pixels are the transparent Base pixels that are 4-neighbours of an opaque Base pixel and
are connected to the canvas border through 4-connected transparent pixels (enclosed holes are not
outlined). That rule reproduces 9 of the 10 existing items exactly; Lockpick also outlines two pixels
of a diagonal pinch, which an 8-connected rule reproduces instead. `ElevationUtilitySpriteAssetsTests`
implements the 4-connected rule for the two new items.

Palette of the utility sprites: wood `483922` / `7a5e40` / `936f53`, iron `3b3a56` / `5d6080` / `8b93af`,
rope `dcc080` / `b08d56` / `725832` plus `483922` for seams. `e8f4ff` is reserved for the Interactable
outline.

- Portable Ladder: a ladder leaning from the lower left to the upper right. The rails use three wood
  tones (`483922` / `7a5e40` / `936f53`, with the dark tone on the upper-left edge), the rungs are
  `7a5e40`, and the iron tips at the upper end use `3b3a56` / `5d6080` / `8b93af`. The Icon has three
  rungs and the Base two. There is no full outline: the drawing language is the Lockpick's.
- Rope: a tilted braided ring with its long axis from the lower left to the upper right and an open
  centre. `dcc080` marks the top facets of the segments, `b08d56` and `725832` the lower faces and
  `483922` the seams between segments. The Base is the same ring reduced to 8x8.

The pixel designs were authored by hand as explicit grids and transcribed with the Aseprite MCP
`draw_from_grid`; they are not generated by a script, and the `.aseprite` sources are the editable
originals.

## Installed parts: placement and rim anchoring

`DeployableConnectionVisualPresenter` shows exactly one part at a time: the UpperPart when the local
viewer is on the upper cota (looking down into the pit), the LowerPart when the viewer is on the lower
cota. The pit is `BreakableFloor_BrokenPit.png` (32x32 px, 2x2 u) centred on the prefab origin.

Every installed part is a 32x64 px sprite: 2x4 tiles at 16 PPU, pivot centre, at the prefab origin
(local position (0, 0, 0)). It covers the 2x2-tile pit plus one full tile above and one full tile below,
world x -1.0 to +1.0 and world y +2.0 (image row 0) to -2.0 (image row 63), so its edges fall on tile
boundaries (the Catacombs tileset document asks for pieces of 16 px or multiples of 16 px). The parts
used to be 24x40, 24x48, 20x40 and 20x48 px; the art was moved into the 32x64 canvas without changing a
pixel, so nothing moves on screen. `ElevationAssetsAndSandboxBuilder` creates the four children (sorting
layer `Floor`):

| Part | Local position | Sorting order | Art in image rows | Canvas world y |
| --- | --- | --- | --- | --- |
| UpperPart | (0, 0, 0) | 28 | 8-47 | -2.00 to +2.00 |
| LowerPart | (0, 0, 0) | 16 | 8-55 | -2.00 to +2.00 |

Before this change the UpperPart sat at local y +0.25 with a 40 px canvas, which is exactly rows 8-47 of
the new 64 px canvas, and the LowerPart sat at y 0 with a 48 px canvas, which is exactly rows 8-55.

Row layout, image rows counted from the top (row r is the same world height in both parts, so the
anchor is the image top, not the sprite pivot). The rows below are the new rows; the old rows were 8
lower (old row + 8 = new row):

| Rows | UpperPart | LowerPart |
| --- | --- | --- |
| 0-7 | Transparent tile margin above the art (world y +2.0 to +1.5). | Same. |
| 8-15 | On the upper floor above the pit's top rim. Anchor hardware lives here (ladder header bar and hooks, rope piton ring and anchor knot). | Same artwork, faded in from alpha 0 (row 8) to full (row 16). |
| 15-17 | The hardware grips the rim at the row 15/16 boundary: ladder claws, bottom of the rope anchor knot. | Same. |
| 17-37 | Body over the pit opening. | Pixel-identical to the UpperPart (phase lock). |
| 38-47 | Same body, alpha fading to 0: the part descends into darkness. | Full body. |
| 48-55 | Transparent. | Below the 2x2 footprint: ladder feet (rows 52-53) or rope tail (rows 51-52) and a soft ground shadow (rows 53-55). |
| 48-63 / 56-63 | Transparent bottom margin. | Transparent bottom margin (rows 56-63). |

Horizontal: the art is centred in the 32 px canvas. The ladder (24 px wide) sits at columns 4-27, with
rails at columns 8-11 and 20-23 and rungs at 12-19; the rope (20 px wide) sits at columns 6-25 with the
shaft centred on column 16 (columns 14-18 with outline). No art touches the canvas edge: columns 0-3
and 28-31 (ladder) or 0-5 and 26-31 (rope) and the first 8 rows are empty, and the four canvas corners
are transparent.

Interactable variants of the six installed parts: the part pixels unchanged plus the same `e8f4ff`
outline rule (4-neighbours of the part art, outside-reachable), in the same 32x64 canvas. The ground
shadow does not get an outline, and where the art fades the outline takes the alpha of its neighbouring
art pixel, so it fades with the part. The art never touches the canvas edge, so the outline is not
clipped anywhere. Rows 17-37 stay identical between the Upper and Lower Interactable files. No consumer
exists: `DeployableConnectionVisualPresenter` has no Interactable field, so these are unwired extras.

Phase lock: image rows 17-37 of the UpperPart and the LowerPart of the same object are identical (same
rung, knot and braid rows and columns), so the swap at mid height does not shift anything. Fades only
touch rows 8-16 (Lower) and rows 38-47 (Upper). Rungs repeat every 6 rows starting at row 18; rope
braid repeats every 4 rows; ladder rungs and rope knots are fixed by image row, never by part.

## Length per cota

One logical cota is 3.5 world units (`ElevationConfig._cotaVerticalWorldUnits`). The visual parts do
not scale with the span: the art is fixed at 2.5 u (UpperPart) and 3.0 u (LowerPart) tall inside the
fixed 32x64 canvas, because the presenter only dresses the pit opening and the viewer's side of the drop. The ladder reaches one cota
(`DeployableConnectionRules.PortableLadderMaxSpan = 1`), the rope two (`RopeMaxSpan = 2`).

| Object | Span in rules | Delivered parts | Distinguishing shape |
| --- | --- | --- | --- |
| Portable Ladder | 1 cota | `PortableLadder_*Part` | Wide iron header bar with two rim claws, wooden rails and rectangular rungs (horizontal rhythm). |
| Rope | 1 cota | `HangingRope_*Part` (the only rope visual in code today) | Narrow braided shaft, single piton ring, one anchor knot, three grip knots, frayed tail. |
| Rope | 2 cotas | `png/HangingRope_*Part_2Cotas` | Doubled anchor: two piton rings with a Y bridle into a wide splice knot, a hanging brass tag with two pips on the shaft, two grip knots. |

Doc 24 section 10.1 asks to tell the installed connections apart by shape, texture, shadow and
interaction cues, not only colour, to avoid jump icons, and to show whether the drop is one or two
cotas. The set does that with silhouette (bar and rungs versus single braided shaft versus Y bridle),
texture (wood grain and rungs versus braid), ground shadow, and interaction glints (`e8f4ff` pixels on
the ladder hooks and the rope pitons for the upper viewer, on the ladder feet and the rope's iron
ferrule for the lower viewer, because the top rows of the LowerPart fade out). No jump icon is
reused.

## Nomenclature

The existing file names are kept: `ElevationAssetsAndSandboxBuilder` pins the paths and the `.meta`
GUIDs are referenced by prefabs and `LootDefinition` assets. Overwrite the PNG bytes in place; never
recreate or delete a `.meta`.

- Installed parts: `PortableLadder_<Upper|Lower>Part`, `HangingRope_<Upper|Lower>Part`, flat in
  `Assets/Art/Elevation/`.
- New 2-cota rope: `HangingRope_<Upper|Lower>Part_2Cotas`, kept under `ArtSource/` until wired.
- Utilities: `UTIL_PORTABLE_LADDER-<Icon|Base|Interactable>` and `UTIL_ROPE-<Icon|Base|Interactable>`. The `UTIL_` prefix and the
  flat `PortableLadder/` and `Rope/` folders differ from the `UTL_` prefix and the nested
  `<Item>/<Item>/` folders of the other utilities (`UTL_RUNE_COMPASS`, `UTL_ARCANE_DETECTOR`).
  Renaming would break GUID-pinned references, so the difference is documented, not changed.
- Installed-part Interactable variants: `<part name>-Interactable`, kept under `png/` until the
  presenter can use them.

## Interactable variants

The existing utilities ship a `-Interactable.png` next to Base and Icon (Lockpick, Rune Compass, Arcane
Detector and the rest); no asset, prefab or scene references them and
`ConsumableUtilitySpriteAssetsTests` only asserts they exist with the shared import settings. The
same trio now exists for the Portable Ladder and the Rope, in their flat folders:

- `UTIL_PORTABLE_LADDER-Interactable.png` and `UTIL_ROPE-Interactable.png` under `Assets/`: the
  redesigned Base plus the `e8f4ff` outline described above. Each has a hand-written
  `.png.meta`: a clone of the sibling `-Icon.png.meta` with a new random `guid`, and new per-sprite
  `spriteID`, `internalID` and name, with every import setting unchanged (Single sprite, PPU 16, Point,
  no mipmaps, Uncompressed, alpha is transparency, pivot center). Unity left both files as written.
- Six Interactable variants of the installed parts under `png/`, unwired (see the placement
  section).

## Free and occupied state

None. Doc 24 section 3.2 defines no free or occupied visual state for the deployables, and
`DeployableConnectionVisualPresenter` has no field or logic for one, so no free/occupied variants were
drawn. If Game Design adds the distinction, it needs a presenter change first.

## Wiring status and builder behaviour

- The 2-cota rope has no consumer: the presenter and the builder use one rope visual for both spans.
  The variant uses the same 32x64 canvas and the same placement contract so a later integration can
  swap the sprite without moving anything.
- Hazard resolved for the four installed parts: `ElevationAssetsAndSandboxBuilder.CreateOrLoadPixelSpriteRect`
  used to rewrite `Assets/Art/Elevation/*Part.png` on every run of the menu "Grimhold/Elevation/Build
  All Assets, Prefabs & Test Scene (US-94)". The four part calls now pass `preserveExisting: true`: an
  existing PNG keeps its bytes and only its import settings are enforced, and a missing PNG is still
  generated as the old placeholder. The Icon and Base PNGs were already generated only when missing.
- Still regenerated on every run: the four `BreakableFloor_*` placeholders (the helper's default mode
  is unchanged), including the `BreakableFloor_BrokenPit.png` the parts sit on. Replacing that pit
  art would be overwritten by the menu until the same treatment is requested for it.
- Canvas and placement: the builder names the part size once (`DeployablePartWidthPx` = 32,
  `DeployablePartHeightPx` = 64, `DeployablePartTopMarginRows` = 8) and uses it for the four part
  sprites. The placeholder generators return 32x64 arrays with the legacy placeholder art embedded
  through the small pure helper `EmbedPixels` (Texture2D rows are bottom-up, so the UpperPart's bottom
  row lands on row 16 from the bottom and the LowerPart's on row 8). `CreateDeployablePart` places all
  four parts at `Vector3.zero`. In `Assets/Prefabs/Elevation/BreakableFloor.prefab` only the two
  `m_LocalPosition` values of `PortableLadder_UpperPart` and `Rope_UpperPart` changed, from (0, 0.25, 0)
  to (0, 0, 0). The scene `CatacombsElevationTest` only overrides `m_SortingOrder` on those children, and
  no code or architecture document assumed the old sizes or the 0.25 offset.
- The menu was not run to verify this; the behaviour is pinned by the tests below.

## Tests

- `Assets/Tests/EditMode/Editor/Elevation/ElevationBuilderSpritePreservationTests.cs`: against a
  temporary folder under `Assets/` (removed in TearDown) it pins that an existing PNG keeps its bytes
  and still gets the sprite import settings, that a missing PNG is generated at the requested size, and
  that the default mode still rewrites an existing PNG.
- `Assets/Tests/EditMode/Editor/Elevation/ElevationDeployablePartLayoutTests.cs`: loads the real
  `BreakableFloor.prefab` and, for the four part renderers referenced by the presenter, asserts a 32x64
  sprite at 16 PPU with a centre pivot, local position zero and a local extent of x -1..+1, y -2..+2; on the
  four PNGs it asserts the transparent tile margins and that the Upper and Lower parts of one object are
  identical over rows 17-37; on the placeholder generators it asserts 32x64 output with the art inside the
  expected rows and columns; and it pins `EmbedPixels` with a small source array.
- `Assets/Tests/EditMode/Editor/Loot/ElevationUtilitySpriteAssetsTests.cs`: the same assertions as
  `ConsumableUtilitySpriteAssetsTests` for `UTIL_PORTABLE_LADDER` and `UTIL_ROPE` in their flat folders
  (Base, Icon and Interactable sprites and import settings, `definition.WorldSprite` and `Icon`,
  `TryValidate`, catalog registration), plus one test that pins each Interactable as its Base plus the
  `e8f4ff` outline by the rule above. It does not pin any bounding box: the sizes above are
  measurements of existing art, not rules.

## Palette

| Use | Hex |
| --- | --- |
| Part outline | `171719` |
| Wood (dark, mid, light, highlight) | `483922`, `7a5e40`, `936f53`, `b9936a` |
| Iron (outline/dark, mid, light, glint) | `3b3a56`, `5d6080`, `8b93af`, `e8f4ff` |
| Rope (dark, mid, light) | `725832`, `b08d56`, `dcc080` |
| Brass tag (dark, mid, light) | `856e17`, `af8a23`, `dba733` |
| Ground shadow | `06050a` at alpha 90 to 140 |

Outline colours in the existing art (measured on the 31 icons under `Assets/Art/Loot` and
`Assets/Art/Consumables & Utilities`, new sprites excluded): there is no single outline colour. Each icon
outlines itself with the darkest tone of its own ramp, for example `453312` on the brown resources
(`RES_ANCIENT_ROOT`, `RES_GOBLIN_SCRAP`), `28283d` on `RES_ANCIENT_ARMOR` and `RES_RUNE_FRAGMENT`,
`2a2626` as the darkest tone of `RES_BLACK_IRON`. `3b3a56` appears in only 5 of the 31 (Lockpick, Rune
Compass, Arcane Detector, Self Revive, Throwing Dagger). The new utility sprites have no full outline:
the ladder uses `483922` as its dark wood tone and `3b3a56` in its iron tips, and the rope uses `483922`
for its seams. Installed parts use `171719`, the darkest colour of the Catacombs kit, so the outline
still reads against the stone rim colours `483e34` and `8a8072` of the pit.

Kit comparison (colours sampled from `Catacombs-Atlas.png` and `Catacombs-Tileset-StairsVariants.png`):
the kit is cool slate stone, `34383e` (most common), `2d2e33`, `29292e`, outline `171719`, highlights
`3a3e45` / `444e55` / `4b575e`, with warm accents only in the door wood (`592b16`, `4b2015`, `1e0c0a`).
The part outline and the iron ramp sit in that family; the wood and rope ramps are deliberately
lighter and warmer than the kit wood so they keep contrast against the black pit and match the
inventory icons, and Art should confirm that choice in context. Note that the existing pit
placeholder (`483e34` / `8a8072`) is warm and does not match the cool kit stone; it is outside this
task.

## Preview

`previews/Deployables-Context-Preview.png` composites each part over `BreakableFloor_BrokenPit.png`
on a background of the kit floor colours (`34383e`, `2d2e33`, `29292e`) at 8x nearest-neighbour: normal
light (top row) and dimmed light (bottom row, RGB multiplied by 0.45 over the whole composite). Each
cell is 48x64 px with the pit at (8, 16); the 32x64 part is drawn at the pit centre (its top is the pit
top minus 16 px). It is a flat approximation of the 2D lights, not an in-engine render.

`previews/Deployables-Interactable-Preview.png` is the same composite for the six installed-part
Interactable variants.

`previews/Icons-Preview.png` shows Icon, Base and Interactable of both items at 8x with their real
1x size below, next to existing utility and resource icons.

## Pending human steps

1. Agree this sheet (size, PPU, pivot, rim anchoring, length per cota, nomenclature) with
   Programming and Level Design.
2. Art and Game Design approve the set.
3. In-context review in `CatacombsMap` under normal and dimmed light, including the Upper/Lower swap
   at mid height and the fit with HGT-05 and the existing kit edges.
4. Decide the integration of the 2-cota rope (presenter and builder) and whether the installed-part
   Interactable variants are wanted; both need Unity changes outside ART-49.
5. Decide whether `BreakableFloor_*` should also stop being regenerated by the builder if its art is
   replaced (not requested so far).

## Editing

Open the `.aseprite` file, edit the layers, then export a flattened copy to the PNG path from the
file table (File > Export As, or `saveCopyAs`); do not flatten the source. After editing a ladder or
rope part, keep rows 17-37 identical between its Upper and Lower file, keep the 8 top rows and the
bottom margin transparent, and keep the file at 32x64.
