# dev-grant — test items and gold for a local character

Developer-only tool to test Town upgrades (TASK-303), trading or equipment without raiding. It writes
directly to your **local** MongoDB; it never touches backend code and refuses any non-local database.

## Requirements

- Backend dependencies installed (`cd backend && npm install`).
- `MONGODB_URI` in the backend's local configuration pointing to `mongodb://localhost`, `127.0.0.1` or `[::1]`.
  `mongodb+srv://` and remote hosts are rejected before connecting.
- The game must play against that same local backend: in Unity choose **Grimhold > Backend > Use Local Backend
  (localhost:3000)** and run it (`cd backend && npm run dev`). With the Editor on the deployed backend (Render) a grant
  succeeds in the local database but never reaches your character; the Editor window warns about it.
- The account must exist (log in once from the game) and have a character whose inventory schema is migrated (v3 up to v8; granted equipment, gems, and stackable materials are created in that schema).

## Unity Editor window

**Grimhold/Dev/Grant Items...** — nothing to run by hand. In Play Mode with your character it shows quick buttons for:
- **Dar materiales de mejora**, **Dar equipo de prueba de mejoras**, and **Dar 10000 de oro**
- **Gemas**: **Dar TODAS las gemas (43 → Stash)**, **Dar gemas para fusión (x3 Fragment / Shard / Gem)**, **Elementales (4)**, **Especiales (3)**, and **Convencionales (x9 al Inventario)** (**Fragment**, **Shard**, **Gem**, **Perfect**)

They target the character of the running session (`--character <id>`) and the game rereads the profile automatically.
"Opciones" adds loose catalog items, custom gold, target container (**Inventario (loadout)** / **Stash (stash)**), or (outside Play Mode) an account username. The result appears
in the window and the Console. If `node` is not on the Editor's PATH, set its full path in "Ejecutable de node".
Editor-only code (`Assets/Editor/DevTools/`); it never ships.

## Usage (from the repository root)

```bash
node tools/dev-grant/grant.js --user tester_a --preset upgrade-materials
node tools/dev-grant/grant.js --user tester_a --preset upgrade-gear --gold 5000
node tools/dev-grant/grant.js --user tester_a --preset gems-all --target stash
node tools/dev-grant/grant.js --user tester_a --item RES_RUNE_FRAGMENT:10 --item rapier:1
```

| Option | Meaning |
|---|---|
| `--user <username>` | Account username (or use `--character`). |
| `--character <id>` | Character id (24 hex), as used by the Editor window. |
| `--target loadout\|stash` | Destination container (default `loadout`, 30 slots; `stash`, 60 slots). |
| `--preset upgrade-materials` | 20 of each upgrade material: `RES_RUNE_FRAGMENT`, `RES_ETHER_DUST`, `RES_ATTUNEMENT_GEM`, `RES_BLACK_IRON`, `RES_TANNED_LEATHER`, `RES_ANCIENT_ARMOR`. |
| `--preset upgrade-gear` | 13 pieces: rapier without scaling, rapier at C, rapier with one empty socket, `magic_wand`, `heavy_armor_breastplate` +0 and +3 (NPC limits), `shield`, `heavy_armor_helmet`, `vitality_necklace`, `heavy_armor_gauntlets`, `heavy_armor_leg_plate`, `army_ranger_armor`, `fire_mage_garb`. |
| `--preset gems-all` | All 43 catalog gems (use `--target stash`; exceeds the 30-slot loadout). |
| `--preset gems-elemental` | All 4 elemental gems (`FIRE`, `ICE`, `LIGHTNING`, `TOXIC`). |
| `--preset gems-special` | All 3 special gems (`STABILITY`, `HEALING`, `RECOVERY`). |
| `--preset gems-conventional-fragment` | All 9 conventional `FRAGMENT` gems. |
| `--preset gems-conventional-shard` | All 9 conventional `SHARD` gems. |
| `--preset gems-conventional-gem` | All 9 conventional `GEM` gems. |
| `--preset gems-conventional-perfect` | All 9 conventional `PERFECT` gems. |
| `--preset gems-fusion` | 3× `GEM_SWIFTNESS_FRAGMENT`, 3× `GEM_SWIFTNESS_SHARD`, 3× `GEM_SWIFTNESS_GEM` for Arcanist fusion testing. |
| `--item lootId:amount` | Any catalog lootId, amount 1..999; repeatable (max. 50). Equipment and v4+ gems get one new instance per unit. |
| `--gold N` | Adds gold, 1..100000. |

- Everything goes to the chosen target (`loadout` by default, or `stash`), in one write. If it does not fit it fails with
  `INVENTORY_FULL` and nothing changes; also `RESERVATION_PENDING`, `INVENTORY_MIGRATION_REQUIRED`,
  `INVALID_INVENTORY`, `VALIDATION_FAILED`, `ACCOUNT_NOT_FOUND`.
- The character revision advances, so the game syncs the new items the next time it reads the backend: re-enter
  the Town (or relaunch) after running the command.

## Tests

```bash
node --test tools/dev-grant/grant.test.js
```

Uses an in-memory MongoDB and synthetic configuration; it never reads your local database or secrets.
