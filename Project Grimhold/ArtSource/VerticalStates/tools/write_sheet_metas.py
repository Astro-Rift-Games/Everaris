"""Copies the exported vertical-state sheets into Assets/Art/Character and writes their Unity .meta files (ART-51).

    python write_sheet_metas.py --src <export root> [--dst <Assets/Art/Character>] [--check]

--src is the VS_EXPORT_OUT folder written by export_sheets.lua (same layout as Assets/Art/Character). For every
`*-<Clip>-<dir>-Sheet.png` of ClimbLadder, ClimbRope, Fall and Land it:

* creates the missing clip folders under --dst with a folder .meta (template: an existing Walk folder .meta);
* writes the PNG and, right after it, its .meta, cloned from the Walk sheet of the same module (Base) or the same Set part
  (Sets), `Walk` facing N. The clone keeps every texture setting and replaces the GUID, the sprite slices (one 96x96 slice per
  frame, `<file name>_<i>`, pivot {0,0} as in the reference) and their internal IDs. The reference's `_NormalMap` secondary
  texture is dropped (no normal maps exist for these clips).

GUIDs and internal IDs are derived from the asset's path (SHA-256), so a re-run produces the same values. The script never
overwrites an existing asset or .meta (an identical PNG is skipped, a different one aborts) and aborts if a GUID it would
use is already present in any .meta under Assets, Packages or Library/PackageCache. --check only reports what it would write.
"""
import argparse
import hashlib
import os
import re
import struct
import sys

CLIPS = ("ClimbLadder", "ClimbRope", "Fall", "Land")
MODULES = ("Body", "Head", "Legs", "LeftHand", "RightHand")
FRAME = 96
HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
DEFAULT_DST = os.path.join(PROJECT, "Assets", "Art", "Character")

BASE_NAME = re.compile(r"^Player-(?P<part>\w+)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet\.png$")
SET_NAME = re.compile(r"^Set-(?P<set>\w+?)-(?P<part>\w+)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet\.png$")


def png_size(path):
    with open(path, "rb") as handle:
        head = handle.read(24)
    assert head[:8] == b"\x89PNG\r\n\x1a\n" and head[12:16] == b"IHDR", path
    return struct.unpack(">II", head[16:24])


def digest(label):
    return hashlib.sha256(label.encode("utf-8")).digest()


def make_guid(label):
    return digest("guid:" + label)[:16].hex()


def make_internal_id(label):
    value = int.from_bytes(digest("sprite:" + label)[:8], "little", signed=True)
    return value if value != 0 else 1


def sprite_id(internal_id):
    """spriteID = the little-endian bytes of internalID, nibble-swapped, + 0x08 (Sprite) and 7 zero bytes."""
    raw = (internal_id & (2 ** 64 - 1)).to_bytes(8, "little")
    return "".join(f"{b:02x}"[::-1] for b in raw) + "08000000" + "00000000"


def sprite_block(name, x, internal_id):
    return (
        "    - serializedVersion: 2\n"
        f"      name: {name}\n"
        "      rect:\n"
        "        serializedVersion: 2\n"
        f"        x: {x}\n"
        "        y: 0\n"
        f"        width: {FRAME}\n"
        f"        height: {FRAME}\n"
        "      alignment: 0\n"
        "      pivot: {x: 0, y: 0}\n"
        "      border: {x: 0, y: 0, z: 0, w: 0}\n"
        "      customData: \n"
        "      outline: []\n"
        "      physicsShape: []\n"
        "      tessellationDetail: -1\n"
        "      bones: []\n"
        f"      spriteID: {sprite_id(internal_id)}\n"
        f"      internalID: {internal_id}\n"
        "      vertices: []\n"
        "      indices: \n"
        "      edges: []\n"
        "      weights: []\n"
    )


# the parts of a sheet .meta that depend on the asset; everything between them is copied from the reference
HEAD = re.compile(r"\A(?P<a>fileFormatVersion: 2\nguid: )[0-9a-f]{32}(?P<b>\nTextureImporter:\n  internalIDToNameTable:\n).*?"
                  r"(?P<c>  externalObjects: \{\}\n.*?    sprites:\n).*?(?P<d>    outline: \[\]\n    customData: \n    physicsShape: \[\]\n"
                  r"    bones: \[\]\n    spriteID: \n    internalID: 0\n    vertices: \[\]\n    indices: \n    edges: \[\]\n    weights: \[\]\n)"
                  r"    secondaryTextures:\n.*?    spriteCustomMetadata:\n      entries: \[\]\n    nameFileIdTable:\n.*?"
                  r"(?P<e>  mipmapLimitGroupName: .*)\Z", re.S)


def build_meta(template, guid, name, frames, secondary=False, ids=None):
    match = HEAD.match(template)
    assert match, "unexpected reference .meta layout"
    ids = ids or [make_internal_id(f"{name}_{i}") for i in range(frames)]
    assert len(set(ids)) == frames
    table = "".join(f"  - first:\n      213: {ids[i]}\n    second: {name}_{i}\n" for i in range(frames))
    sprites = "".join(sprite_block(f"{name}_{i}", i * FRAME, ids[i]) for i in range(frames))
    names = "".join(f"      {name}_{i}: {ids[i]}\n" for i in range(frames))
    if secondary:
        second = f"    secondaryTextures:\n    - texture: {{fileID: 2800000, guid: {secondary}, type: 3}}\n      name: _NormalMap\n"
    else:
        second = "    secondaryTextures: []\n"
    return (match["a"] + guid + match["b"] + table + match["c"] + sprites + match["d"] + second
            + "    spriteCustomMetadata:\n      entries: []\n    nameFileIdTable:\n" + names + match["e"])


def references(dst, rel):
    """(PNG name, folder rel path, reference sheet .meta path) for an exported sheet."""
    name = os.path.basename(rel)
    base = BASE_NAME.match(name)
    if base and rel.split("/")[0] in MODULES:
        part, clip, direction = base["part"], base["clip"], base["dir"]
        reference = os.path.join(dst, part, "Walk", f"Player-{part}-Walk-N-Sheet.png.meta")
        return name, clip, reference
    sets = SET_NAME.match(name)
    assert sets and rel.startswith("Sets/Sets/"), f"unrecognised sheet name: {rel}"
    skin, part, clip = sets["set"], sets["part"], sets["clip"]
    reference = os.path.join(dst, "Sets", "Sets", skin, "Walk", f"Set-{skin}-{part}-Walk-N-Sheet.png.meta")
    return name, clip, reference


def read_text(path):
    with open(path, "rb") as handle:
        return handle.read().decode("utf-8")


def write_text(path, text):
    with open(path, "wb") as handle:
        handle.write(text.encode("utf-8"))


def project_guids(project):
    found = set()
    for top in ("Assets", "Packages", os.path.join("Library", "PackageCache")):
        for folder, _, files in os.walk(os.path.join(project, top)):
            for file in files:
                if file.endswith(".meta"):
                    with open(os.path.join(folder, file), "rb") as handle:
                        match = re.search(rb"^guid: ([0-9a-f]{32})", handle.read(512), re.M)
                    if match:
                        found.add(match.group(1).decode())
    return found


def self_test(dst):
    """Rebuilding a reference meta from its own GUID, IDs and secondary texture must give it back byte for byte."""
    for ref in (os.path.join(dst, "Body", "Walk", "Player-Body-Walk-N-Sheet.png.meta"),
                os.path.join(dst, "Sets", "Sets", "HeavyArmor", "Walk", "Set-HeavyArmor-Helmet-Walk-N-Sheet.png.meta")):
        text = read_text(ref)
        name = os.path.basename(ref)[:-len(".png.meta")]
        ids = [int(v) for v in re.findall(r"^      213: (-?\d+)$", text, re.M)]
        guid = re.search(r"^guid: (\w+)", text, re.M).group(1)
        secondary = re.search(r"secondaryTextures:\n    - texture: \{fileID: 2800000, guid: (\w+)", text).group(1)
        assert build_meta(text, guid, name, len(ids), secondary, ids) == text, f"self-test failed for {ref}"
        assert all(f"spriteID: {sprite_id(i)}" in text for i in ids), "spriteID derivation differs from the reference"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--src", required=True)
    parser.add_argument("--dst", default=DEFAULT_DST)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    src, dst = os.path.normpath(args.src), os.path.normpath(args.dst)
    project = os.path.normpath(os.path.join(dst, "..", "..", ".."))

    self_test(dst)
    sheets = []
    for folder, _, files in os.walk(src):
        for file in sorted(files):
            if file.endswith("-Sheet.png"):
                sheets.append(os.path.relpath(os.path.join(folder, file), src).replace("\\", "/"))
    sheets.sort()
    sheets = [s for s in sheets if any(f"-{clip}-" in os.path.basename(s) for clip in CLIPS)]

    used = project_guids(project)
    planned = {}
    folder_template = read_text(os.path.join(dst, "Body", "Walk.meta"))
    plan_folders, plan_sheets = [], []
    for rel in sheets:
        name, clip, reference = references(dst, rel)
        folder = os.path.dirname(rel)
        width, height = png_size(os.path.join(src, rel))
        assert height == FRAME and width % FRAME == 0, f"{rel}: {width}x{height}"
        if folder not in plan_folders:
            plan_folders.append(folder)
        plan_sheets.append((rel, name, width // FRAME, reference))

    def claim(label):
        guid = make_guid(label)
        assert guid not in used and guid not in planned, f"GUID collision for {label}"
        planned[guid] = label
        return guid

    folder_metas = []
    for folder in plan_folders:
        target = os.path.join(dst, folder + ".meta")
        if os.path.exists(target):
            continue
        folder_metas.append((target, re.sub(r"^guid: \w+", "guid: " + claim(folder + "/"), folder_template, count=1, flags=re.M)))
    sheet_metas = []
    for rel, name, frames, reference in plan_sheets:
        target = os.path.join(dst, rel)
        if os.path.exists(target + ".meta"):
            continue
        sheet_metas.append((rel, target, build_meta(read_text(reference), claim(rel), name[:-len(".png")], frames)))

    print(f"sheets: {len(plan_sheets)}, folder .meta to write: {len(folder_metas)}, sheet .meta to write: {len(sheet_metas)}")
    if args.check:
        return 0
    for target, text in folder_metas:
        os.makedirs(os.path.dirname(target), exist_ok=True)
        write_text(target, text)
    for rel, target, text in sheet_metas:
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(os.path.join(src, rel), "rb") as handle:
            data = handle.read()
        if os.path.exists(target):
            with open(target, "rb") as handle:
                assert handle.read() == data, f"refusing to overwrite a different existing PNG: {target}"
        else:
            with open(target, "wb") as handle:
                handle.write(data)
        write_text(target + ".meta", text)  # the .meta follows its PNG immediately
    print("done")
    return 0


if __name__ == "__main__":
    sys.exit(main())
