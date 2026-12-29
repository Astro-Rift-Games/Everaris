# Player Downed animations: Enter, Idle, Move, Recover (art sources)

Downed ("Abatido", GD 13) set for the modular player: Base plus the six equipment Sets, six facings. The game
uses copies of these sheets (see "Importing into Unity"). Downed is recoverable: the character lies low with the head up and the eyes open, and
nothing here is a death, corpse or loot pose.

| Clip | Frames | Frame time | Length | Loop | Content |
| --- | --- | --- | --- | --- | --- |
| `Downed_Enter` | 8 | 100 ms | 0.8 s | no | stance, stagger, knees give way, kneel, tip forward, hit the ground, small rebound, rest |
| `Downed_Idle` | 6 | 200 ms | 1.2 s | yes | breathing (torso rises 1 px, then torso and head sink 1 px) and one 1 px twitch of a hand |
| `Downed_Move` | 8 | 150 ms | 1.2 s | yes | hand-over-hand crawl in place; torso and head follow the pull, the legs drag |
| `Downed_Recover` | 5 | 100 ms | 0.5 s | no | rest, push up on the hands, kneel, light squash, stance |

Joins (0 px, every layer, facing and skin): Enter frame 1 and Recover frame 5 are the shipped Idle frame 1; Enter frame 8,
Recover frame 1, Move frame 1 and Downed_Idle frame 1 are the same pose. Frame times are multiples of 10 ms so a GIF can store
them exactly. Recover is presentation only: GD 13 section 10 gives control back at once, so gameplay must not wait for it.

## Layout

| Path | Content |
| --- | --- |
| `aseprite/` | 24 sources `<Clip>_<dir>.aseprite`, 96x96: seven groups (`Base` visible, six Sets hidden) of five module layers, one tag |
| `png/` | 840 sheets with the folders and names of `Assets/Art/Character` (`Player-<Module>-<Clip>-<dir>-Sheet.png`, `Set-<Set>-<Part>-<Clip>-<dir>-Sheet.png`), plus 48 of the default outfit written by `integrate.py` |
| `preview/<Skin>/<Clip>/` | `<Clip>_<dir>.gif` at the original 96x96, and `x4/` with the same frames at 4x nearest neighbour |
| `preview/<Skin>/` | `Downed_Sequence.gif` (stance, Enter, Idle, Move, Idle, Recover, six facings) and one contact sheet per clip |
| `tools/` | `recipes.py` (the animation, as data), `build.lua`, `previews.py`, `verify.py`, `build.py`, `integrate.py` (import into Unity) |

## How it is made

Every pixel comes from a shipped sprite (Base `Directions`, Set `Idle` frame 1): parts are moved by whole pixels, squashed by
dropping interior rows or columns, or turned by 90 or 180 degrees, which is lossless. The Head is never turned. The same step
is applied to the Base module and to the Set part over it. Conventions match `../VerticalStates`: layer order
`Legs, Body, LeftHand, Head, RightHand`, hard alpha, SW/NW mirrored from SE/NE (Base exactly; a Set uses its own SW/NW art).

- Diagonals: torso and legs lie behind the head (back view turned by 90 degrees), hands planted in front.
- S: the head is nearest to the camera, the back (N torso) and the legs (S legs, so FireMage keeps its boots) lie behind it, turned by 180 degrees.
- N: the S pose turned upside down and seen from behind: head and hands lead up, torso and spread legs lie below.

Weapons are not drawn: weapon visuals are already hidden while Downed (`DownedAndReviveArchitecture.md`).

## Regenerating

After any change in `recipes.py`, one command rebuilds the sources, the sheets and all GIFs, and runs the checks. It needs
Aseprite and a clone of https://github.com/diivi/aseprite-mcp :

```powershell
$env:ASEPRITE_PATH = "<path>\aseprite.exe"
uv run --project <aseprite-mcp> python tools/build.py --mcp <aseprite-mcp>
```

`--clip Downed_Idle` rebuilds only that clip (the GIFs are always rebuilt). The build overwrites `aseprite/`, so a hand edit made
in Aseprite must be exported on its own, followed by `python tools/previews.py`, which reads only `png/`.

## Importing into Unity

`python tools/integrate.py` (needs Pillow; `--check` only reports) copies the sheets with their `.meta` files, derives the
normal maps from the shipped Idle normals, turning the vectors of turned parts, and appends the Set and default outfit
mappings. A re-run adds nothing: a sheet that already has a `.meta` is skipped, even when its art changed. After an art change,
delete the affected `Downed_*` PNGs (and their `_NormalMap` PNGs) under `Assets/Art/Character` together with their `.meta`
files and run it again with Unity closed. GUIDs and sprite IDs derive from the path, so clips and mappings keep working. If a
frame count or frame time changed, also run `Tools/Animations/Build Downed Clips And States` in Unity.

## Limits

- The default outfit has no normal maps, like the rest of its shipped clips.
- N is the least explicit facing: in a still frame it differs from standing mostly by the raised hands and the spread legs.
- Base skin beside the armor, compared with the stance of the same facing: ForestRanger 1-3 px and FireMage 1-2 px on the diagonals,
  HeavyArmor 1 px in SE/SW (Enter frame 5, Recover frame 2). The other Sets show none.
- The headgear is wider or taller than the Base head and can hide part of a hand, mostly in N (plume, hat).
