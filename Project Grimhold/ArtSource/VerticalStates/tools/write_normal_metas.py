"""Copies the exported vertical-state `_NormalMap` sheets into Assets/Art/Character, writes their Unity .meta files and links
them from the colour sheets (ART-51).

    python write_normal_metas.py --src <export root> [--dst <Assets/Art/Character>] [--check]

--src is the VS_EXPORT_OUT folder written by export_normals.lua (same layout as Assets/Art/Character). For every
`*-<Clip>-<dir>-Sheet_NormalMap.png` of ClimbLadder, ClimbRope, Fall and Land it:

* writes the PNG next to its colour sheet and, right after it, its .meta, cloned from the `Walk` facing N `_NormalMap` meta of
  the same module (Base) or Set part (Sets): same texture settings (textureType Normal map, sRGB off, Point, Multiple with one
  sprite covering the strip, pivot {0,0}); only the GUID, the sprite name, its rect width (the strip width) and the internal ID
  change;
* adds to the colour sheet's .meta the secondary texture `_NormalMap` pointing at that GUID (the only change to that file: the
  `secondaryTextures: []` line becomes the three-line block the Walk sheets carry).

GUIDs and internal IDs derive from the asset path (SHA-256), so a re-run reproduces them. The script never overwrites a different
existing PNG or .meta, refuses to change a colour .meta that already links another texture, and aborts if a GUID it would use is
already present in any .meta under Assets, Packages or Library/PackageCache. --check only reports what it would write.
"""
import argparse
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import write_sheet_metas as sheets  # noqa: E402  (shared GUID / path helpers)

CLIPS = sheets.CLIPS
FRAME = sheets.FRAME
SUFFIX = "-Sheet_NormalMap.png"
BASE_NAME = re.compile(r"^Player-(?P<part>\w+)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet_NormalMap\.png$")
SET_NAME = re.compile(r"^Set-(?P<set>\w+?)-(?P<part>\w+)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet_NormalMap\.png$")
EMPTY_SECONDARY = "    secondaryTextures: []\n"


def reference_path(dst, rel):
    name = os.path.basename(rel)
    base = BASE_NAME.match(name)
    if base and rel.split("/")[0] in sheets.MODULES:
        part = base["part"]
        return os.path.join(dst, part, "Walk", f"Player-{part}-Walk-N-Sheet_NormalMap.png.meta")
    sets = SET_NAME.match(name)
    assert sets and rel.startswith("Sets/Sets/"), f"unrecognised normal sheet name: {rel}"
    skin, part = sets["set"], sets["part"]
    return os.path.join(dst, "Sets", "Sets", skin, "Walk", f"Set-{skin}-{part}-Walk-N-Sheet_NormalMap.png.meta")


def facts(text):
    """The asset-dependent values of a single-sprite normal .meta."""
    guid = re.search(r"^guid: (\w+)$", text, re.M).group(1)
    name = re.search(r"^    second: (.+)$", text, re.M).group(1)
    internal = int(re.search(r"^      213: (-?\d+)$", text, re.M).group(1))
    width = int(re.search(r"^        width: (\d+)$", text, re.M).group(1))
    assert text.count("      name: ") == 1 and text.count(name) == 3, "reference is not a single-sprite normal .meta"
    return guid, name, internal, width


def build_normal_meta(template, guid, name, internal, width):
    old_guid, old_name, old_internal, old_width = facts(template)
    text = template.replace("guid: " + old_guid, "guid: " + guid, 1)
    text = text.replace(old_name, name)
    text = text.replace(f"spriteID: {sheets.sprite_id(old_internal)}", f"spriteID: {sheets.sprite_id(internal)}")
    text = text.replace(str(old_internal), str(internal))
    text = text.replace(f"        width: {old_width}\n", f"        width: {width}\n", 1)
    return text


def self_test(dst):
    """Every Walk N normal reference must rebuild to itself, and all of them must match one canonical form."""
    forms = set()
    refs = []
    for module in sheets.MODULES:
        refs.append(os.path.join(dst, module, "Walk", f"Player-{module}-Walk-N-Sheet_NormalMap.png.meta"))
    sets_root = os.path.join(dst, "Sets", "Sets")
    for skin in sorted(os.listdir(sets_root)):
        walk = os.path.join(sets_root, skin, "Walk")
        if os.path.isdir(walk):
            refs += [os.path.join(walk, f) for f in sorted(os.listdir(walk)) if f.endswith("-Walk-N-Sheet_NormalMap.png.meta")]
    for ref in refs:
        text = sheets.read_text(ref)
        guid, name, internal, width = facts(text)
        assert build_normal_meta(text, guid, name, internal, width) == text, f"self-test failed for {ref}"
        assert f"spriteID: {sheets.sprite_id(internal)}" in text, f"spriteID derivation differs: {ref}"
        canon = text.replace(guid, "GUID").replace(name, "NAME").replace(str(internal), "ID")
        canon = canon.replace(sheets.sprite_id(internal), "SPRITEID").replace(f"width: {width}\n", "width: W\n")
        forms.add(canon)
    return len(refs), len(forms)


def overwrite_in_place(path, text):
    """Rewrites an existing file keeping its attributes (a colour .meta may carry the Windows Hidden attribute, which makes a
    plain open(path, "wb") fail with PermissionError)."""
    with open(path, "r+b") as handle:
        handle.write(text.encode("utf-8"))
        handle.truncate()


def link_colour_meta(text, guid):
    block = f"    secondaryTextures:\n    - texture: {{fileID: 2800000, guid: {guid}, type: 3}}\n      name: _NormalMap\n"
    assert "\r" not in text, "unexpected CRLF in a colour .meta"
    if block in text:
        return text, False
    assert text.count(EMPTY_SECONDARY) == 1, "colour .meta does not have an empty secondaryTextures list"
    return text.replace(EMPTY_SECONDARY, block, 1), True


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--src", required=True)
    parser.add_argument("--dst", default=sheets.DEFAULT_DST)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    src, dst = os.path.normpath(args.src), os.path.normpath(args.dst)
    project = os.path.normpath(os.path.join(dst, "..", "..", ".."))

    refs, forms = self_test(dst)
    assert forms == 1, f"the {refs} Walk N normal .meta files differ beyond GUID, name, ID and width ({forms} forms)"
    found = []
    for folder, _, files in os.walk(src):
        for file in sorted(files):
            if file.endswith(SUFFIX) and any(f"-{clip}-" in file for clip in CLIPS):
                found.append(os.path.relpath(os.path.join(folder, file), src).replace("\\", "/"))
    found.sort()

    used = sheets.project_guids(project)
    planned = {}

    def claim(label):
        guid = sheets.make_guid(label)
        assert guid not in used and guid not in planned, f"GUID collision for {label}"
        planned[guid] = label
        return guid

    work = []
    for rel in found:
        width, height = sheets.png_size(os.path.join(src, rel))
        colour_rel = rel[: -len("_NormalMap.png")] + ".png"
        colour_png = os.path.join(dst, colour_rel)
        assert os.path.exists(colour_png) and os.path.exists(colour_png + ".meta"), f"no colour sheet for {rel}"
        assert sheets.png_size(colour_png) == (width, height) == (width, FRAME), f"size differs from the colour sheet: {rel}"
        target = os.path.join(dst, rel)
        guid = None
        if os.path.exists(target + ".meta"):
            guid = facts(sheets.read_text(target + ".meta"))[0]  # already written: keep its GUID for the link
            meta = None
        else:
            guid = claim(rel)
            name = os.path.basename(rel)[: -len(".png")]
            meta = build_normal_meta(sheets.read_text(reference_path(dst, rel)), guid, name + "_0",
                                     sheets.make_internal_id(name + "_0"), width)
        colour_meta, changed = link_colour_meta(sheets.read_text(colour_png + ".meta"), guid)
        work.append((rel, target, meta, colour_png + ".meta", colour_meta, changed))

    print(f"reference .meta files: {refs} (one canonical form), normal sheets: {len(found)}, normal .meta to write: "
          f"{sum(1 for w in work if w[2])}, colour .meta to link: {sum(1 for w in work if w[5])}")
    if args.check:
        return 0
    for rel, target, meta, colour_meta_path, colour_meta, changed in work:
        with open(os.path.join(src, rel), "rb") as handle:
            data = handle.read()
        if os.path.exists(target):
            with open(target, "rb") as handle:
                assert handle.read() == data, f"refusing to overwrite a different existing PNG: {target}"
        else:
            with open(target, "wb") as handle:
                handle.write(data)
        if meta:
            sheets.write_text(target + ".meta", meta)  # the .meta follows its PNG immediately
        if changed:
            overwrite_in_place(colour_meta_path, colour_meta)
    print("done")
    return 0


if __name__ == "__main__":
    sys.exit(main())
