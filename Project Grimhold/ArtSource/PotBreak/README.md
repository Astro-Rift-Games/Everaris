# Pot break animation

Destruction sequence for the breakable jar (`Assets/Art/Props/Pot-Close.png`). The art is played by
`BreakableDestructionPresenter` on `Assets/Prefabs/JarBreakable.prefab` (see
`Docs/Architecture/BreakableLootArchitecture.md`, section Destruction presentation).

| Folder | Content |
| --- | --- |
| `aseprite/Pot-Break.aseprite` | 64x64, two layers (`Base` above `Shards`), 8 frames with their durations, tag `Break` (forward). Frames 0 to 2 live in `Base`. Editable source. |
| `frames/Pot-Break-00.png` ... `07.png` | Individual 64x64 RGBA frames (base over shards), written by the generator. |
| `frames/base/`, `frames/shards/` | The same frames split per layer, written by the generator. |
| `tools/gen_pot_break.py` | Builds the frames from `Pot-Close.png` and asserts frame 0 == `Pot-Close.png`. |
| `previews/` | `Pot-Break.gif` (6x) and `Pot-Break-Contact.png` (4x contact sheet). Regenerable, not versioned. |

Exports in `Assets/Art/Props/`:

- `Pot-Break-Sheet.png`: horizontal strip, 8 cells of 64x64 (512x64), no padding or trim, exported
  from Aseprite. Slice with a 64x64 grid.
- `Pot-Broken.png`: the final frame as a standalone static sprite (identical to frame 7).
- `Pot-Break-Base-Sheet.png` and `Pot-Break-Shards-Sheet.png`: the explosion frames 2 to 7 split by layer, 6 cells of
  64x64 each (384x64), written by the generator (`python -I tools/gen_pot_break.py <Pot-Close.png> frames <props dir>`).
  Base cells hold the jar base/stump (frame 2, the split, is entirely base); shard cells hold the flying and
  landed shards and dust. Base over shards equals the combined frame pixel for pixel and the two never share an
  opaque pixel; the generator asserts both.

- `Pot-Break-Shards-Pieces.png`: the last cell of `Pot-Break-Shards-Sheet.png` (the landed shards and dust) as its own
  64x64 image, written by the same generator run (it asserts equality with that cell). Unity slices it into one sprite
  per 8-connected piece (see "Debris pieces").

Normal maps (`_NormalMap.png`) do not exist for the new frames or for `Pot-Broken.png`.

## Frames

| Frame | ms | Shows |
| --- | --- | --- |
| 00 | 80 | Intact jar, identical to `Pot-Close.png`. |
| 01 | 70 | Cracks open from the top of the jar. |
| 02 | 60 | The jar bulges and splits: upper shards pushed 1 px out, the break line of the base shows. |
| 03 | 60 | Burst: six shards fly out and up on screen (peak height), the stump is left. |
| 04 | 60 | Shards fall outward, tumbling (quarter turns). |
| 05 | 70 | Impact: shards touch the floor, 1-px dust puffs at their lower corners. |
| 06 | 70 | Bounce and settle: three shards hop 1 px, dust fades to the mid tone. |
| 07 | 150 | Final remains: broken base stump plus shards resting around it. Held; also `Pot-Broken.png`. |

Total 0.62 s.

## Unity import

Both PNGs are imported as pixel art, like `Pot-Close.png`: Sprite, 16 pixels per unit, Point filter,
uncompressed, no mipmaps, tight mesh.

- `Pot-Break-Sheet.png`: Multiple, exactly 8 slices `Pot-Break-Sheet_0` ... `Pot-Break-Sheet_7` on the
  64x64 grid (`x = 64 * frame`, `y = 0`).
- `Pot-Broken.png`: Single sprite.
- Every slice and `Pot-Broken` use the custom pivot `(0.5, 0.5078125)` (texel `(32, 32.5)`). `Pot-Close_0`
  is a trimmed 16x17 sprite at `(24, 24)` with its pivot at its centre, i.e. the same texel, so frame 0
  overlays the intact jar pixel for pixel. Do not use the default centre pivot: it shifts the jar by half
  a texel.
- `Pot-Break-Base-Sheet.png` and `Pot-Break-Shards-Sheet.png`: Multiple, 6 slices `..._0` to `..._5`, same
  settings and pivot as above.
- In game, frame 1 is the cracked look of the intact renderer (shown while the jar is alive and damaged).
  On destruction two renderers play frames 2 to 7 in lockstep for the durations above (0.47 s) and hold
  frame 7 (their default sprites are the last cell of each sheet). Frame 0 is not played: it is identical to
  `Pot-Close.png`.
  - `Remains` (the base/stump sheet) sits on `Floor`, order 31 (just above the shards), like the crate's
    stump: the remains of every breakable lie on the floor so characters walk over them (the jar variant carries
    no sorting override). A wall's foot can therefore cover remains lying next to it.
  - `RemainsShards` (the shards sheet) sits on `Floor`, order 30 (above every Floor-layer renderer in the
    dungeon content), so flying and landed shards lie under walls and characters instead of over the walls.
  No `_NormalMap` secondary texture exists for the new frames.
- `EditMode` tests in `JarBreakableTests` pin the slicing, pivots, import settings and prefab wiring.

## Debris pieces

`Assets/Art/Props/Pot-Break-Shards-Pieces.png` (64x64, same pixels as the last shards cell) is imported `Multiple` with
6 sprites `Pot-Break-Shards-Pieces_0` ... `_5`, one per 8-connected component, ordered by top row then left column,
pivot at each rect centre, no normal map (the static shards have none). The generator prints the rects (image rows,
inclusive, `top, left, bottom, right`); they are:

| Piece | top, left, bottom, right | Unity rect (x, y, w, h) |
| --- | --- | --- |
| 0 | 11, 30, 15, 35 | 30, 48, 6, 5 |
| 1 | 18, 44, 22, 49 | 44, 41, 6, 5 |
| 2 | 20, 15, 24, 19 | 15, 39, 5, 5 |
| 3 | 35, 10, 39, 15 | 10, 24, 6, 5 |
| 4 | 35, 48, 39, 51 | 48, 24, 4, 5 |
| 5 | 41, 25, 47, 31 | 25, 16, 7, 7 |

The game places each piece from its centre texel measured from the pivot of the static shards sprite (texel
`(32, 32.5)`), so the pieces land on the static pixels whatever that pivot is. After a live break plays to its end
the pieces replace the static shards; characters push them and they fade away (see
`Docs/Architecture/BreakableLootArchitecture.md`, Debris pieces). `BreakableDebrisPiecesAssetTests` pin the slicing.

## Rules

- Canvas 64x64, same coordinates as `Pot-Close.png` (the jar is not moved, scaled or re-centred), so
  the pivot (centre) and baseline match the intact sprite and the sheet cells slice at 64x64.
- Only the 4 colours of `Pot-Close.png` / `Pot-Open.png` plus transparency; hard alpha (0 or 255),
  no anti-aliasing. Shards keep the original jar pixels; fractured edges use the light tone
  `(147, 108, 62)`, the hollow under the stump's break line uses the outline tone `(33, 22, 18)`.
- Top-down perspective: a shard's screen position is its ground position minus its height, so airborne
  shards rise on screen and land back on the floor. Everything stays inside the canvas (shards end
  at most about 13 px from the jar centre).

## Regenerating

1. `python -I tools/gen_pot_break.py "<project>/Assets/Art/Props/Pot-Close.png" frames`
   writes the 8 frames and asserts frame 0 == `Pot-Close.png`, 64x64 and hard alpha.
2. In Aseprite, import `frames/Pot-Break-00.png`, add the other 7 as frames of the `Pot` layer, set the
   durations above and a forward tag `Break` over all frames; save into `aseprite/`.
3. Export a horizontal sprite sheet to `Assets/Art/Props/Pot-Break-Sheet.png` (no padding, no trim),
   copy `frames/Pot-Break-07.png` to `Assets/Art/Props/Pot-Broken.png`, and export the GIF to `previews/`.
4. Passing a third argument (a props directory) also writes the two explosion sheets and `Pot-Break-Shards-Pieces.png`,
   asserts the pieces image equals the last shards cell and prints the piece rects. The generator is deterministic: the
   sheets it writes are byte-identical to the ones in `Assets/Art/Props/`. Write to a scratch directory and copy only
   `Pot-Break-Shards-Pieces.png`, then re-slice it in Unity with exactly the printed rects (Sprite Editor or
   `ISpriteEditorDataProvider`; names `Pot-Break-Shards-Pieces_<i>`, pivot at each rect centre) and keep its `.meta`.
