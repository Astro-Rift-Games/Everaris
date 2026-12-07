# Player vertical states: ClimbLadder, ClimbRope, Fall, Land (ART-51, base character + the six equipment Sets)

HacknPlan ART-51 (Doc 24). The base modular character was approved first; this pass extends the same clips to the six
equipment Sets (ArcaneMage, ArmyRanger, FireMage, ForestRanger, HeavyArmor, LightArmor). Climb is two clips, each aligned to the real
prop sprites, **back facings only** (N, NE, NW), with the hands kept next to the body and no leg spread (see Technical sheet).
**Pending Art/Programming agreement**: nothing here is integrated. The sources live outside `Assets/` (Unity does not import
them); the per-module sheets were exported into `Assets/Art/Character` for testing (see Export to Unity). No AnimationClips,
Animator or code exist for these clips.

## Technical sheet

- Canvas 96x96 RGBA per frame, hard alpha, 12 fps (83 ms/frame), source palette only
  (the 8 colours of the shipped base module PNGs).
- Each source holds **seven groups**, bottom to top `Base, ArcaneMage, ArmyRanger, FireMage, ForestRanger, HeavyArmor,
  LightArmor`; only `Base` is visible by default. Each group has the five module layers (one per module, so each can be
  exported as its own sheet), named as in the Walk pipeline: Base `Legs, Body, LeftHand, Head, RightHand`; a Set uses its part
  names (`Trousers/Garb/Hat/LeftGlove/RightGlove`, `Trousers/Armor/Hat/...`, `Trousers/Garb/Hood/...`,
  `Trousers/LeatherArmor/Hood/...`, `LegPlate/Breastplate/Helmet/LeftGauntlet/RightGauntlet`,
  `ChainMailTrousers/ChainMailArmor/OpenSallet/...`). No reference layers.
- Layer order inside every group and facing: Fall and Land `Legs, Body, LeftHand, Head, RightHand`; **Climb
  `Legs, Body, LeftHand, RightHand, Head`** (both hands under the Head: they sit beside or above it, so the Head hides them
  where they overlap). The same order in the mirrored files keeps the Base SW/NW exact mirrors (0 px composite diff).
- A Set is an overlay of the Base: to see a Set in Aseprite show `Base` and the Set group. The previews and checks composite
  **per module, Base module then Set part** (assumed render order), which differs from the group stacking only where a Set
  part overlaps another module.
- Fall and Land: six facings. S, N, SE and NE are authored; SW and NW reuse the SE/NE frame plan mirrored (x' = 95 - x, hand
  roles swapped, as the Walk pipeline does). **Base**: the exact horizontal mirror of SE/NE (the shipped Base SW/NW are exact
  mirrors). **Sets**: the same mirrored plan applied to the Set's own shipped SW/NW sprites, which are re-lit/re-shaded, not mirrors
  of SE/NE (helmet eye slit, hat brim), so a Set's SW/NW is **not** a pixel mirror of its SE/NE.
- Climb: **back facings only (N, NE, NW)**; there are no S, SE or SW Climb sources. NW follows the same rule from NE.
- The character keeps independent floating hands and no arms (GD-11 section 4.2).

| State | Frames | Loop | Tag | Notes |
| --- | --- | --- | --- | --- |
| ClimbLadder | 8 | yes | `ClimbLadder_<N,NE,NW>` | Hands stay on the two rails (stance columns, x 40-43 and 52-55), at shoulder/head height beside the Head (rows 42-49), hand over hand, one rung (6 px) apart; each hand grips for 4 frames at a fixed spot on the prop, then reaches back up (4 px of travel). Legs never move sideways: the rising foot gets shorter (interior leg rows dropped, the foot moves up 1-2 px), the lowering foot longer (one row duplicated, 1 px below the stance); the two legs alternate with the hands. Body and head rise 1 px on the pull. Rise 12 px per loop (2 rungs). |
| ClimbRope | 8 | yes | `ClimbRope_<N,NE,NW>` | The hands grip the rope just above the Head (hand rows 31-37), one on each side of the rope line (each on two rope columns), alternating grip/reach with 3 px of travel. Legs closed 1 px each toward the rope, same knee lift as the reviewed build (unchanged, Legs layer identical). Rise 10 px per loop (one knot). |
| Fall | 4 | yes | `Fall_<facing>` | Hands high and wide, legs spread, 1 px flutter of hands, legs and whole body. No air control. |
| Land | 6 | no | `Land_<facing>` | Frames 1-3 impact squash (1-3 px: Head and Body drop, one leg row removed, legs splay, hands out); frames 4-6 recover. Frame 6 is the shipped stance (`Directions/Player-<Module>-<dir>.png`, identical to Idle frame 1), pixel for pixel, for Base and for every Set in all six facings (a Set's SW/NW from its own shipped SW/NW Idle frame 1). |

Descent is the same clip played in reverse (time reversal keeps every grip fixed on the prop).

## Prop alignment (single source: `tools/climb_props.lua`)

The Climb clips are authored against the shipped props (`Assets/Art/Elevation/PortableLadder_LowerPart.png`
24x48 and `HangingRope_LowerPart.png` 20x48; Single sprite, 16 PPU, pivot 0.5/0.5; the character modules are
96x96, 16 PPU, pivot 0.5/0.5). The `.meta` sprite-sheet rects (e.g. 20x64) exceed the 48 px textures, so they look stale (inference); the PNG sizes and the
sandbox builder comments (`ElevationAssetsAndSandboxBuilder.cs:79-82`) agree on 24x40/24x48/20x40/20x48.

| Fact | Value | Source |
| --- | --- | --- |
| x alignment | character frame x = prop sprite x + 36 (ladder) / + 38 (rope); prop and character pivots coincide | anchors use the connection's x (`NetworkDeployableConnection.cs:54-63`; the lower anchor uses the breakable floor's receptor, placed at the same XY as the floor by `ElevationAssetsAndSandboxBuilder.cs:374`); climber position lerped between anchors: `EntityElevationNetworkController.cs:374-376`; prop parts have local x 0 (`Prefabs/Elevation/BreakableFloor.prefab:121,261,431,523`), player modules local position 0 and scale 1 (`NetworkPlayer.prefab`); both pivots 0.5 |
| Ladder geometry | rails sprite x 4-7 / 16-19 on every row (frame x 40-43 / 52-55); rungs 4 rows every 6 | pixel dump of the sprite |
| Rope geometry | 5 px wide, sprite x 8-12 (frame x 46-50); knots (x 7-13) every 10 rows | pixel dump of the sprite |
| Depth | character in front of the prop (layer `Characters` after `Floor`; prop parts use orders 16/28) | `ElevationAssetsAndSandboxBuilder.cs:381-386`, `NetworkPlayer.prefab`, `TagManager.asset` |
| Facing while climbing | not forced by movement: the climb branch returns before any facing update (`PlayerMovementNetworkController.cs:218-224`), so the six-bucket facing is whatever the character's facing was; the presentation-side resolution (`CharacterAnimatorView.cs:266-290`, `PlayerAnimatorView.cs:150`) was not traced, so aim input may still change it while climbing | `PlayerMovementNetworkController.cs:218-224` |
| Vertical alignment | not fixed by the code (the climber moves continuously between the anchors); previews choose a phase that puts the gripped rung/knot under the hand | assumption |

The stance hands already sit on the ladder rails for N (and overlap them by 3 px for NE/NW), so the
ladder clip keeps the stance columns and only moves the hands vertically, down to shoulder/head height.
The visual root's climb sway (about 0.02 u) and bob (0.03 u) in `EntityVerticalVisualPresenter.cs:119-133`
are sub-pixel at 16 PPU and ignored.

## Layout

| Path | Content |
| --- | --- |
| `aseprite/` | 18 sources: `{ClimbLadder,ClimbRope}_{N,NE,NW}.aseprite` and `{Fall,Land}_{S,N,SE,NE,SW,NW}.aseprite` (7 groups x 5 layers) |
| `preview/` | Base: 18 GIFs (character only, 4x nearest neighbour, 384x384, looping) and `contact_sheet.png` |
| `preview/sets/<Set>/` | per Set: 18 GIFs `<Clip>_<facing>.gif` (Base module + Set part, 4x, character only) and `onprop/ClimbLadder_N.gif`, `onprop/ClimbRope_N.gif` (same window and loop as `preview/onprop`) |
| `preview/sets/` | `contact_sheet_<Set>.png` (all clips and facings, same layout as the Base sheet) and `overview.png` |
| `preview/onprop/` | 8 GIFs (96x128 window at 4x, 384x512): `<Clip>_<facing>.gif` for the 6 climb clips, two loops while the character rises, plus `ClimbLadder_N_down.gif` and `ClimbRope_N_down.gif` (reverse, descending); and `contact_sheet_onprop.png` |
| `tools/` | `vertical_states.lua` (builder, recipes as data), `skins.lua` (skins, source sprites, layer order), `climb_props.lua` (prop alignment and grip rows), `verify.lua` (structural checks), `contact_sheet.lua` (sheets and overview), `onprop_preview.lua`, `export_sheets.lua` (per-module sprite sheets), `verify_sheets.lua` (round trip of the sheets), `write_sheet_metas.py` (copies the sheets into `Assets/` with their `.meta`) |

`contact_sheet.png`: rows are ClimbLadder N,NE,NW, ClimbRope N,NE,NW, Fall S,N,SE,NE,SW,NW, then Land (same order);
columns are frames 1-8 (unused cells are darker). Each cell is a 40x52 window of the frame at
3x on a flat grey background; the background is a review aid, not part of any sprite.
`sets/overview.png`: rows ClimbLadder N frame 4, ClimbRope N frame 4, Fall S frame 1, Land S frame 2; columns Base, ArcaneMage, ArmyRanger,
FireMage, ForestRanger, HeavyArmor, LightArmor (4x, 160x208 per cell).
`onprop/contact_sheet_onprop.png`: the 6 climb rows over the tiled prop (character fixed, prop scrolling by each frame's rise).
The prop pixels are preview-only (the repeating section of the shipped sprite, tiled); they are never written into the sources.

## How it was produced

Everything ran in Aseprite 1.3.14 through the Aseprite MCP `run_lua` tool. The builder never
draws a pixel: each frame is the shipped module image (Base: `Directions/Player-<Module>-<dir>.png`; Set part: **frame 1 of the
shipped Idle sheet** `Sets/Sets/<Set>/Idle/Set-<Set>-<Part>-Idle-<dir>-Sheet.png`, because the Sets ship no Directions folder and
for the base modules `Directions` is pixel-identical to Idle frame 1) moved by whole pixels, the legs split into
screen-left and screen-right parts (to change one leg), or with interior rows removed or duplicated
(squash on Land, leg length on the ladder). Palette, hard alpha and the stance silhouette are therefore preserved by
construction. Land feet stay on the Idle rows (y 58 for S/N, 59 for the diagonals); the ladder feet move up to 2 px up
and 1 px down with the leg length (the leg x-extent never changes); the rope legs move 1 px toward each other in x only;
Fall has no ground and bobs 1 px. Fall and Land hands are moved outward until they never overlap the Base Head. Climb hands are placed on
absolute rows/columns (the grip) and may sit behind the Head; they never touch each other, so swapping
the hand layers for the mirrored facings cannot change the composite.

**Sets**: each frame is planned once on the Base modules (rows to remove, leg stretch, hand grips and clearances, shifts) and the
same plan is applied unchanged to every Set part, so each part moves exactly with the Base module it dresses (leg piece on Legs,
torso piece on Body, head piece on Head, gloves/gauntlets on the hands; the glove takes the shift measured on the Base hand).
Rows removed or repeated are the **Base module's rows** (absolute rows of the stance), applied to the Set part.
SW/NW: the plan of SE/NE is mirrored (sides swapped, every dx negated, hand roles swapped, and the leg drawn last in the
mirrored order) and applied to the **Set's own shipped SW/NW sprites** and to the Base SW/NW modules alike, so each Set part keeps
its shipped offset from the Base module it dresses. Base SW/NW stay the flipped SE/NE render. The shipped Set SW/NW differ from
the flipped SE/NE by 3-118 px per part and facing (shading); that is why they are not flipped.

To regenerate, run in Aseprite (`run_lua`) with the globals set:

```lua
VS_ROOT = "<repo>/Project Grimhold/ArtSource/VerticalStates"
VS_CHAR = "<repo>/Project Grimhold/Assets/Art/Character"
dofile(VS_ROOT .. "/tools/vertical_states.lua")  -- 18 .aseprite + 18 GIFs per skin (Base in preview/, Sets in preview/sets/<Set>/)
dofile(VS_ROOT .. "/tools/contact_sheet.lua")    -- contact sheets (Base + Sets) and sets/overview.png
dofile(VS_ROOT .. "/tools/onprop_preview.lua")   -- preview/onprop/* and preview/sets/<Set>/onprop/*
dofile(VS_ROOT .. "/tools/verify.lua")           -- prints the structural checks
```

Optional globals for the builder: `VS_ONLY` (e.g. `{ "ClimbLadder", "ClimbRope" }`), `VS_DIRS` (e.g. `{ "N" }`),
`VS_NO_GIF`, `VS_SKINS` (skins whose GIFs are written; the sources always hold all seven). Sheets and on-prop previews take
`VS_SKINS` too (`contact_sheet.lua`: `VS_OVERVIEW_ONLY`). Optional globals for `verify.lua`: `VS_PREV` (folder of previous
sources; compares the ClimbRope Legs layers), `VS_CHECK_SKINS`, `VS_SKIP_BASE`. A single `run_lua` call times out after 30 s:
the builder and previews fit; run `verify.lua` once per Set (`VS_CHECK_SKINS = { "<Set>" }, VS_SKIP_BASE = true`) plus once for Base.

## Export to Unity (per-module sprite sheets)

630 PNGs in `Assets/Art/Character`, one per clip, facing, skin and module (18 clip-facings x 5 modules x 7 skins), named and laid
out like the Walk sheets: horizontal strip of 96x96 frames (768x96 Climb, 384x96 Fall, 576x96 Land), RGBA, hard alpha, only that
module's layer, frame 1 first.

| Skin | Path |
| --- | --- |
| Base | `<Module>/<Clip>/Player-<Module>-<Clip>-<dir>-Sheet.png`, modules `Body, Head, Legs, LeftHand, RightHand` |
| Set | `Sets/Sets/<Set>/<Clip>/Set-<Set>-<Part>-<Clip>-<dir>-Sheet.png` (part names as in Technical sheet) |

`<Clip>` is `ClimbLadder`, `ClimbRope`, `Fall` or `Land`. A Set sheet holds only the Set part; the Base module under it is the Base
sheet of the same module (the same per-module composite as the previews). Draw order is the clip's layer order (Technical
sheet): Climb puts both hands under the Head, Fall and Land use the Walk order, so Climb needs its own hand sorting in Unity.

Each PNG has a `.meta` cloned from the Walk sheet of the same module (Base) or Set part (Sets), `Walk` facing N: same texture
settings (PPU 16, Point, no compression, Multiple, slice pivot `{0,0}`); new GUID; one 96x96 slice per frame named
`<file name>_<i>` (`_0` is frame 1) with unique internal IDs. The reference's `_NormalMap` secondary texture is dropped: no
normal maps exist for these clips (Walk sheets ship one per sheet). Each new folder has a folder `.meta` too.

```text
VS_ROOT, VS_CHAR as above; VS_EXPORT_OUT = "<scratch folder>"        -- Aseprite run_lua, filter with VS_ONLY / VS_DIRS / VS_SKINS
dofile(VS_ROOT .. "/tools/export_sheets.lua")                        -- ~210 PNGs per call is fine; one call per clip
dofile(VS_ROOT .. "/tools/verify_sheets.lua")                        -- same globals: reads the PNGs back (F1, per-layer and composite 0 px diff)
python tools/write_sheet_metas.py --src "<scratch folder>"           -- copies PNG + .meta into Assets/Art/Character (never overwrites); --check dry run
```

GUIDs and internal IDs derive from the asset path, so a re-run reproduces them; the script aborts on any GUID already used in
`Assets`, `Packages` or `Library/PackageCache`. Export to a scratch folder first, so the Editor never sees a PNG without its `.meta`.

## Checks (`tools/verify.lua`, reopening the saved files)

Size, frame count, 83 ms durations, layer names and order, one tag per file, no partial alpha,
no colour outside the base palette, Base SW/NW composites and per-layer mirrors of SE/NE, Land
frame 6 against the stance sprites, no hand/Head overlap (Fall, Land), no hand/hand overlap (Climb),
each Climb hand's gap to the nearest Body/Head pixel (empty px, 0 = touching or overlapping), the per-frame x-extent and
length of each ladder leg (the extent must be constant), the rope Legs layer against `VS_PREV`,
Legs + Body + Head forming a single 8-connected shape in every frame (no seams), and for every Climb
clip and frame: each hand's pixels on prop pixels (with the count not covered by the Head), the hand
centre against the rail/rope centre, each hand keeping one world row for 4 frames (its grip), and the
lowest Legs row per frame against the stance.

Set checks (every skin; `VS_CHECK_SKINS`): Land frame 6 against the shipped Set stance (0 px required in all six facings); seven groups with five layers in the file's order and only Base visible; no partial alpha;
no colour outside base + the shipped sprites of that Set; the exact mirror check (composite and per layer, 0 px) applies to **Base only**;
registration of each Set part on its Base module in every frame of every facing (SW/NW against the shipped SW/NW stances): when the Base layer is its stance moved by whole pixels
(Legs: each leg on its own, either leg may be the one drawn on top) the Set layer must be its stance moved by exactly the same shifts, otherwise (rows removed or
added) the top/bottom offset of the Set part to the Base module must equal the stance's; Set pixels more than 1 px from any Base
pixel of the module must not exceed the stance count; every pixel of the skin lies far from the canvas border. Informational: left/right
extent changes and Base pixels showing through differently than in the stance.

## Climb hand and leg rules (third pass)

- Back facings only. The S, SE and SW Climb sources and previews were removed.
- Hands stay next to the body. Gap = empty pixels between a hand and the nearest Body/Head pixel (0 = touching or
  overlapping): **ladder 0 px in every frame** (hands sit on the rails beside the Head and shoulders, partly behind the
  Head); **rope 0-2 px** (min 0, max 2; per frame, one hand touches the Head while the other is up to 2 px above it).
  The ladder hand path travels 4 px (was 6) and the rope hand path 3 px (was 5); the grip still holds one prop spot for 4 frames.
- Ladder hands are on the rails in every frame (12 of 12 hand px on the rail for N); rope hands cover two rope columns each
  (6-8 px on the rope for N and NE/NW). NE/NW rope hands use the mirror-symmetric x pair 44-47 / 48-51 so NW keeps both hands on the rope.
- Ladder legs: no sideways motion and no spread. Per leg the x-extent is constant over the loop (N: 43-47 and 48-52);
  only the length changes. Leg length in rows for N, left/right: `5,6,6,5,4,3,3,4` / `4,3,3,4,5,6,6,5` (stance 5).
  NE/NW can shorten the near leg by one row only (its stance leg has 3 rows).
- Rope legs are untouched (Legs layer identical to the reviewed build, 0 px diff).
- The ladder lean (body and head 1 px toward the reaching hand) was dropped: with the legs fixed in x it split the Legs/Body
  silhouette on NE/NW and added nothing the hands and legs do not already show.

## Known limitations

- First pass of motion, judged only on the 4x GIFs and the contact sheet; not seen in Unity.
  The character is about 12 px wide, so poses are small by nature.
- GIF delays are stored in centiseconds, so the previews play at 80 ms (12.5 fps). The
  `.aseprite` files keep 83 ms.
- Squash depth is limited to 3 px by the rows that can be removed without redrawing the
  Body (3 identical interior rows). A stronger impact would need redrawn Body/Head pixels.
- Leg changes reuse the shipped leg pixels. The rope knee lift hides part of the lifted leg behind the Body; the ladder
  leg length only drops or repeats interior rows, so the shortest legs are 3 rows (N) or 2 rows (NE/NW near leg) and
  read as stubs, like the shipped stance legs.
- Hand/Head depth: Fall and Land keep the sheet order and the Base hands never overlap the Base Head (a Set's headgear can, see the Set limitations below). Climb stacks the hands
  under the Head (see Technical sheet); in Unity the back facings key hand sorting per frame, so the in-game
  depth is the integration's choice, but the previews and the mirror guarantee assume this order.
- Climb on the real props: back facings only (N, NE, NW). The facing is not forced while climbing (see Prop
  alignment), so a front facing can still occur in game; no Climb pose exists for it (the requester chose back-only).
  The character has no arms, so the hands read as small skin-coloured nubs beside the Head (ladder) or on both sides of
  the rope above the Head (rope); at the lowest point of a pull a hand is partly behind the Head. Rung/knot phase is aligned only in the previews; in game the climber moves continuously, so the
  gripped hand lands wherever the prop pixels are (rails and rope are continuous, so the hand is always on them).
- Climb playback speed is not tied to the climb velocity (`VerticalMovementRules.StepClimbProgress`): the clips
  assume 18 px/s = 1.125 u/s (ladder, 12 px per 8-frame loop) and 15 px/s = 0.94 u/s (rope, 10 px per loop) at 12 fps; other speeds make
  the gripped hand slide. Tying clip speed to climb speed is a Programming decision.
- The on-prop GIFs restart with the character jumping back to the start of the prop after 2 loops
  (previews only).
- No AnimationClips, Animator states, hand-grip offsets or Unity integration beyond the sheet export (none were requested). The sheets
  have no `_NormalMap` companions, so the Lit sprites use the default flat normal until Art provides them.
- Sets, headgear vs hands (same offsets as the Base hands, so the gloves stay registered): the Hat, Hood, Helmet and plume rise up to 4
  rows above the Base Head, so in Climb they hide hands. Visible hand pixels per frame: **ClimbRope** ArcaneMage right hand 0 px in frames
  2-6 (N and NE; **NW uses the shipped NW hat, so it is not the mirror**: right hand 0 px in frames 1, 2, 6, 7, 8 and 3-7 px in frames 3-5, left hand 2-11 px), HeavyArmor left hand 0 px in frames 1, 2, 6, 7, 8 (N and NE; NE right hand 3-7 px in frames 1-4, 8; NW with the shipped NW helmet: left hand 0 px in frames 2-6, 3-7 px in frames 1, 7, 8, right hand 3-10 px); the other Sets match the
  Base (12/10 px). **ClimbLadder** FireMage and ForestRanger show about half the Base hand pixels (hood), ArmyRanger about 2/3,
  ArcaneMage/HeavyArmor/LightArmor lose up to 3 px in the low frames; NE has the lowest counts (2 px). Fixing it needs either the hand
  layers above the Head for Climb in the Set groups, or a per-Set grip row; neither was done (both break "same offsets" or the layer order).
- Sets, headgear overlapping a glove in Fall/Land (the hat/helmet is wider than the Base Head): ArcaneMage Fall S/N frames 1, 2, 4
  (right hand, 4/2/2 px) and SE/NE frame 1 (2 px); HeavyArmor Fall S/N all frames (left hand, 6-8 px) and SE/NE all frames (2-4 px);
  FireMage and ForestRanger Land frame 6, SE/NE (2 px; that is the shipped stance). Depth follows the layer order above.
- Sets, SW/NW: built from the Set's own shipped SW/NW sprites (mirrored plan, see Sets above), so Land frame 6 equals the shipped Idle
  frame 1 (0 px, all Sets) and there is no pop on Land -> Idle. The cost: a Set's SW/NW is **not** the pixel mirror of its SE/NE
  (D4 exact mirror holds for Base only). Per-part differences between the shipped SW/NW and the flipped SE/NE are shading (3-118 px
  per part; hands 3-4 px, bodies 5-61, heads 29-118). Registration: the only case where a shipped Set part is not registered on its Base
  module like the mirrored SE/NE part is the **HeavyArmor Head** (SW: shipped offset to the Base Head x0/y0/x1/y1 = 0,-4,+2,0 vs
  -2,-4,+1,0 mirrored; NW: -1,-4,0,0 vs -1,-4,+1,0); the shipped offset is kept in every frame. The two legs of a mirrored clip are drawn
  in the mirrored order (the leg drawn last in SE/NE is drawn first in SW/NW) so overlapping leg pixels match the Base mirror.
- Sets, shipped quirks kept as they are: the N-facing hat of ArcaneMage and the open sallet of LightArmor leave the Base back of the head
  uncovered (48 px at the shipped Idle frame 1), so skin shows under the headgear; FireMage N trousers leave 10 Base leg pixels uncovered.
- Sets, squash/stretch rows come from the Base module, not from the Set part: the Set row removed is usually *not* a repeat of its
  neighbour, so one row of Set detail (a belt line, plate seam, shading) is dropped on Land frames 1-3 and on the ladder legs. Body
  rows removed are rows 50-51 (S/N) and 49-50 (SE/NE) of the stance; only ArcaneMage S/N row 51 and the SE leg row 59 (all Sets but
  LightArmor) repeat their neighbour. No gap or seam appears (rows are removed, never blanked); the registration check passes.
- The reverse (descent) playback is the same 8 frames backwards: hands rise slowly and drop fast;
  it reads acceptably but has not been animated separately.
