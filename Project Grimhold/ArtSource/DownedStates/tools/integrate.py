"""Imports the Downed sheets into Assets/Art/Character: sheets, .meta files, normal maps and sprite mappings.

    python integrate.py --check    # renders to a temporary folder and reports what would be written
    python integrate.py            # writes it

Needs Pillow. It reuses the vertical-state tools (`../../VerticalStates/tools`) with the Downed clip list, so GUIDs and sprite
IDs derive from the asset path, a re-run adds nothing and a different existing PNG is never overwritten. Steps:

1. DefaultOutfit (the clothes shown when no armor is equipped): Body and Legs sheets rendered with the same plan as the Base
   and the Sets (`recipes.py`) into `../png/DefaultOutfit`.
2. Normal maps: frame 1 of the shipped Idle `_NormalMap` of the same part, facing and skin, masked with the colour stance and
   moved with the plan. Where the plan turns a part, its vectors turn with it (red = right, green = up). DefaultOutfit has no
   normal maps in any clip, so it gets none here either.
3. Copies sheets and normal maps with their .meta files and links each `_NormalMap` as a secondary texture.
4. Appends the BaseSprite -> EquipmentSprite mappings of the 24 Set definitions and of DefaultCharacterOutfit.asset.
"""
import argparse
import os
import re
import sys
import tempfile
from functools import lru_cache

from PIL import Image, ImageChops

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(1, os.path.join(HERE, "..", "..", "VerticalStates", "tools"))
import recipes  # noqa: E402
import write_sheet_metas as sheets  # noqa: E402
import write_normal_metas as normals  # noqa: E402
import map_equipment as mappings  # noqa: E402

PNG = os.path.normpath(os.path.join(HERE, "..", "png"))
ART = recipes.C
OUTFIT = "DefaultOutfit"
OUTFIT_PARTS = ("Body", "Legs")
OUTFIT_ASSET = os.path.join(recipes.ROOT, "Assets", "Scriptable Objects", "DefaultCharacterOutfit.asset")
OUTFIT_NAME = re.compile(r"^DefaultOutfit-(?P<part>Body|Legs)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet\.png$")
FLAT = (128, 128, 255, 255)
FRAMES = {"Downed_Enter": 8, "Downed_Idle": 6, "Downed_Move": 8, "Downed_Recover": 5}


def sheet_rel(skin, module, clip, facing, suffix=""):
    if skin == "Base":
        return f"{module}/{clip}/Player-{module}-{clip}-{facing}-Sheet{suffix}.png"
    if skin == OUTFIT:
        return f"{OUTFIT}/{module}/{clip}/{OUTFIT}-{module}-{clip}-{facing}-Sheet{suffix}.png"
    part = recipes.SK[skin][recipes.M.index(module)]
    return f"Sets/Sets/{skin}/{clip}/Set-{skin}-{part}-{clip}-{facing}-Sheet{suffix}.png"


@lru_cache(None)
def outfit_stance(module, facing):
    return Image.open(f"{ART}/{OUTFIT}/{module}/Directions/{OUTFIT}-{module}-{facing}.png").convert("RGBA")


@lru_cache(None)
def normal_stance(skin, module, facing):
    """Idle normal, frame 1, transparent outside the colour silhouette."""
    normal = Image.open(os.path.join(ART, sheet_rel(skin, module, "Idle", facing, "_NormalMap"))).convert("RGBA").crop((0, 0, 96, 96))
    normal.putalpha(recipes.stance(skin, module, facing).getchannel("A"))
    return normal


def turn_vectors(image, clockwise):
    """Turns the XY of every normal; 128 is zero, so the opposite of v is 256 - v."""
    if not clockwise:
        return image
    red, green, blue, alpha = image.split()

    def opposite(channel):
        return channel.point([min(255, 256 - v) for v in range(256)])

    red, green = {90: (green, opposite(red)), 180: (opposite(red), opposite(green)), 270: (opposite(green), red)}[clockwise]
    return Image.merge("RGBA", (red, green, blue, alpha))


def render_module(parts, source, vectors=False):
    layer = Image.new("RGBA", (96, 96))
    for part in parts:
        image = recipes.xform(source(part["src"]), part)
        if vectors:
            image = turn_vectors(image, part.get("rot", 0))
        moved = Image.new("RGBA", (96, 96))
        moved.paste(image, (part["dx"], part["dy"]))
        layer.alpha_composite(moved)
    return layer


def write_strip(path, frames):
    strip = Image.new("RGBA", (96 * len(frames), 96))
    for index, frame in enumerate(frames):
        strip.paste(frame, (96 * index, 0))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    if os.path.exists(path) and ImageChops.difference(Image.open(path).convert("RGBA"), strip).getbbox(alpha_only=False) is None:
        return
    strip.save(path)


def export(normal_root):
    count = 0
    for clip in FRAMES:
        for facing, frames in recipes.plans(clip).items():
            assert len(frames) == FRAMES[clip]
            for module in OUTFIT_PARTS:
                write_strip(os.path.join(PNG, sheet_rel(OUTFIT, module, clip, facing)),
                            [render_module(f[module], lambda d, m=module: outfit_stance(m, d)) for f in frames])
            for skin in recipes.SK:
                for module in recipes.M:
                    colour = Image.open(os.path.join(PNG, sheet_rel(skin, module, clip, facing))).convert("RGBA")
                    strip = []
                    for index, frame in enumerate(frames):
                        layer = render_module(frame[module], lambda d, s=skin, m=module: normal_stance(s, m, d), vectors=True)
                        expected = colour.crop((96 * index, 0, 96 * index + 96, 96)).getchannel("A")
                        name = sheet_rel(skin, module, clip, facing)
                        assert ImageChops.difference(layer.getchannel("A"), expected).getbbox() is None, f"silhouette: {name} {index}"
                        flat = Image.new("RGBA", (96, 96), FLAT)
                        flat.alpha_composite(layer)
                        strip.append(flat)
                    # Enter starts and Recover ends on the shipped stance, so their normals must be the shipped ones.
                    joint = {"Downed_Enter": 0, "Downed_Recover": -1}.get(clip)
                    if joint is not None:
                        shipped = Image.open(os.path.join(ART, sheet_rel(skin, module, "Idle", facing, "_NormalMap"))).convert("RGBA")
                        assert ImageChops.difference(strip[joint], shipped.crop((0, 0, 96, 96))).getbbox(alpha_only=False) is None, name
                    write_strip(os.path.join(normal_root, sheet_rel(skin, module, clip, facing, "_NormalMap")), strip)
                    count += 1
    return count


def configure():
    """Points the vertical-state tools at the Downed clips and teaches the sheet importer the DefaultOutfit names."""
    sheets.CLIPS = normals.CLIPS = tuple(FRAMES)
    mappings.CLIPS = tuple((clip, frames, mappings.SIX) for clip, frames in FRAMES.items())
    shipped_references, shipped_build, shipped_guids = sheets.references, sheets.build_meta, sheets.project_guids

    def references(dst, rel):
        match = OUTFIT_NAME.match(os.path.basename(rel))
        if not match:
            return shipped_references(dst, rel)
        part = match["part"]
        return os.path.basename(rel), match["clip"], os.path.join(dst, OUTFIT, part, "Walk", f"{OUTFIT}-{part}-Walk-N-Sheet.png.meta")

    def build_meta(template, *args, **kwargs):
        return shipped_build(template.replace("    secondaryTextures: []\n", "    secondaryTextures:\n", 1), *args, **kwargs)

    def project_guids(project):  # some PackageCache paths are longer than the Windows 260 character limit
        return shipped_guids("\\\\?\\" + os.path.abspath(project) if os.name == "nt" else project)

    sheets.references, sheets.build_meta, sheets.project_guids = references, build_meta, project_guids


def run(module, *args):
    sys.argv = [module.__file__, *args]
    code = module.main()
    assert not code, f"{module.__name__} failed"


def map_outfit(write):
    stems, sprites = mappings.index_sheets()
    text = mappings.read(OUTFIT_ASSET)
    split = text.index("  _legsVisual:")
    result, added = [], 0
    for module, section in (("Body", text[:split]), ("Legs", text[split:])):
        found = list(mappings.MAPPING.finditer(section))
        mapped = {(m.group(1), m.group(2)) for m in found}
        extra = []
        for clip, frames, facings in mappings.CLIPS:
            for facing in facings:
                pair = []
                for skin in ("Base", OUTFIT):
                    stem = os.path.basename(sheet_rel(skin, module, clip, facing))[:-len(".png")]
                    guid = mappings.sheet_guid(stems, stem)
                    pair.append([(sprites[guid][f"{stem}_{i}"], guid) for i in range(frames)])
                for (base_id, base_guid), (outfit_id, outfit_guid) in zip(*pair):
                    if (str(base_id), base_guid) not in mapped:
                        extra.append(f"    - BaseSprite: {{fileID: {base_id}, guid: {base_guid}, type: 3}}\n"
                                     f"      EquipmentSprite: {{fileID: {outfit_id}, guid: {outfit_guid}, type: 3}}\n")
        end = found[-1].end()
        result.append(section[:end] + "".join(extra) + section[end:])
        added += len(extra)
    if write and added:
        with open(OUTFIT_ASSET, "w", encoding="utf8", newline="") as handle:
            handle.write("".join(result))
    return added


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--normals", help="folder for the rendered normal sheets (default: a temporary one)")
    args = parser.parse_args()
    check = ["--check"] if args.check else []
    configure()
    with tempfile.TemporaryDirectory() as temporary:
        root = args.normals or temporary
        print("normal sheets rendered:", export(root))
        run(sheets, "--src", PNG, "--dst", ART, *check)
        if args.check:
            return 0  # the next steps read the imported sheets
        run(normals, "--src", root, "--dst", ART)
    added = mappings.map_definitions(write=True)
    print("mappings:", sum(added.values()), "in", len(added), "Set definitions,", map_outfit(write=True), "in the default outfit")
    return 0


if __name__ == "__main__":
    sys.exit(main())
