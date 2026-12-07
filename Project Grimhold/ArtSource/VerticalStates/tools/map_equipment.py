"""Appends the ClimbLadder, ClimbRope, Fall and Land sprite mappings to every Set LootDefinition (ART-51).

Each Set part is dressed on its Base module by `_equipmentVisualDefinition._spriteMappings` (BaseSprite -> EquipmentSprite).
The pairs are learned from the mappings a definition already has (its Idle/S mappings name the base module and the Set part),
then, for every vertical-state clip, facing and frame, the base sprite `Player-<Module>-<Clip>-<dir>-Sheet_<i>` is mapped to
`Set-<Set>-<Part>-<Clip>-<dir>-Sheet_<i>`. Entries are appended after the last existing one; nothing else in the asset is
touched (line endings are preserved), and a base sprite that is already mapped is skipped, so a re-run adds nothing.

    python map_equipment.py --check    # dry run: prints what would be added
    python map_equipment.py            # writes the definitions

Run it from anywhere; paths derive from this file. The Unity Editor reimports the changed assets on its next refresh.
"""
import argparse
import glob
import os
import re
import sys

UNITY = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))
ART = os.path.join(UNITY, "Assets", "Art", "Character")
DEFINITIONS = os.path.join(UNITY, "Assets", "Scriptable Objects", "Loot", "Definitions")

BACK = ("N", "NE", "NW")
SIX = ("N", "NE", "NW", "S", "SE", "SW")
# (clip, frames, facings): the order the mappings are appended in.
CLIPS = (("ClimbLadder", 8, BACK), ("ClimbRope", 8, BACK), ("Fall", 4, SIX), ("Land", 6, SIX))

MAPPING = re.compile(
    r"    - BaseSprite: \{fileID: (-?\d+), guid: (\w+), type: 3\}\r?\n"
    r"      EquipmentSprite: \{fileID: (-?\d+), guid: (\w+), type: 3\}\r?\n")
GUID = re.compile(r"^guid: (\w+)$", re.M)
NAME_TABLE = re.compile(r"      213: (-?\d+)\n    second: (.+)\n")


def read(path):
    with open(path, encoding="utf8", newline="") as handle:
        return handle.read()


def index_sheets():
    """Returns ({guid: sheet stem}, {(guid): {sprite name: fileID}}) for every sheet under Assets/Art/Character."""
    stems, sprites = {}, {}
    for meta in glob.glob(os.path.join(ART, "**", "*.png.meta"), recursive=True):
        text = read(meta)
        guid = GUID.search(text).group(1)
        stems[guid] = os.path.basename(meta)[: -len(".png.meta")]
        sprites[guid] = {name: int(file_id) for file_id, name in NAME_TABLE.findall(text.replace("\r\n", "\n"))}
    return stems, sprites


def sheet_guid(stems, stem):
    for guid, name in stems.items():
        if name == stem:
            return guid
    raise SystemExit(f"no sheet imported for {stem}")


def part_pairs(matches, stems):
    """(base module, Set name, Set part) of every part a definition dresses, from its Idle/S mappings, in file order."""
    pairs = []
    for match in matches:
        base_stem, equipment_stem = stems.get(match.group(2), ""), stems.get(match.group(4), "")
        base = re.fullmatch(r"Player-(\w+)-Idle-S-Sheet", base_stem)
        equipment = re.fullmatch(r"Set-(\w+?)-(\w+)-Idle-S-Sheet", equipment_stem)
        if base and equipment and (base.group(1), equipment.group(1), equipment.group(2)) not in pairs:
            pairs.append((base.group(1), equipment.group(1), equipment.group(2)))
    return pairs


def map_definitions(write):
    stems, sprites = index_sheets()
    added = {}
    for path in sorted(glob.glob(os.path.join(DEFINITIONS, "*.asset"))):
        text = read(path)
        matches = list(MAPPING.finditer(text))
        if not matches:
            continue
        pairs = part_pairs(matches, stems)
        if not pairs:
            continue
        newline = "\r\n" if "\r\n" in text else "\n"
        mapped = {(m.group(1), m.group(2)) for m in matches}
        extra = []
        for module, set_name, part in pairs:
            for clip, frames, facings in CLIPS:
                for facing in facings:
                    base_stem = f"Player-{module}-{clip}-{facing}-Sheet"
                    equipment_stem = f"Set-{set_name}-{part}-{clip}-{facing}-Sheet"
                    base_guid, equipment_guid = sheet_guid(stems, base_stem), sheet_guid(stems, equipment_stem)
                    for frame in range(frames):
                        base_id = sprites[base_guid][f"{base_stem}_{frame}"]
                        equipment_id = sprites[equipment_guid][f"{equipment_stem}_{frame}"]
                        if (str(base_id), base_guid) in mapped:
                            continue
                        extra.append(
                            f"    - BaseSprite: {{fileID: {base_id}, guid: {base_guid}, type: 3}}{newline}"
                            f"      EquipmentSprite: {{fileID: {equipment_id}, guid: {equipment_guid}, type: 3}}{newline}")
        if extra:
            added[os.path.basename(path)] = len(extra)
            if write:
                end = matches[-1].end()
                with open(path, "w", encoding="utf8", newline="") as handle:
                    handle.write(text[:end] + "".join(extra) + text[end:])
    return added


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="dry run: report the mappings that would be added")
    args = parser.parse_args()
    result = map_definitions(write=not args.check)
    print(("would add" if args.check else "added"), sum(result.values()), "mappings to", len(result), "definitions")
    for name, count in result.items():
        print(f"  {name}: {count}")
    sys.exit(0)
