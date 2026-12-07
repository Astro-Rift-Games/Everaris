"""Structural checks of the vertical-state `_NormalMap` sheets (ART-51). Needs Pillow and numpy.

    python verify_normal_sheets.py [--normals <root>] [--colour <Assets/Art/Character>]

--normals is the folder holding the `_NormalMap.png` sheets in the Assets layout (default: --colour, i.e. the exported assets;
pass the scratch folder of export_normals.lua to check before copying). For every colour sheet of ClimbLadder, ClimbRope, Fall
and Land under --colour it checks:

* the normal sheet exists, has the colour sheet's size and is fully opaque;
* G2 coverage: per frame, the pixels that differ from the flat background (128,128,255) are exactly the opaque pixels of the
  colour frame (mismatching pixel counts are reported; the target is 0);
* the normal values of a frame all occur in the Idle frame-1 normal of the same part (nothing is invented);
* G3: Land frame 6 equals frame 1 of the shipped Idle normal sheet of the same part, facing and skin (0 px), all six facings.
"""
import argparse
import os
import re
import sys

import numpy as np
from PIL import Image

FRAME = 96
BG = (128, 128, 255)
CLIPS = ("ClimbLadder", "ClimbRope", "Fall", "Land")
BASE_NAME = re.compile(r"^Player-(?P<part>\w+)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet\.png$")
SET_NAME = re.compile(r"^Set-(?P<set>\w+?)-(?P<part>\w+)-(?P<clip>\w+)-(?P<dir>N|NE|NW|S|SE|SW)-Sheet\.png$")


def load(path):
    return np.array(Image.open(path).convert("RGBA"))


def is_bg(img):
    return (img[..., 0] == BG[0]) & (img[..., 1] == BG[1]) & (img[..., 2] == BG[2])


def main():
    parser = argparse.ArgumentParser()
    here = os.path.dirname(os.path.abspath(__file__))
    default = os.path.normpath(os.path.join(here, "..", "..", "..", "Assets", "Art", "Character"))
    parser.add_argument("--colour", default=default)
    parser.add_argument("--normals")
    args = parser.parse_args()
    colour_root = os.path.normpath(args.colour)
    normal_root = os.path.normpath(args.normals or args.colour)

    sheets = []
    for folder, _, files in os.walk(colour_root):
        for file in sorted(files):
            if file.endswith("-Sheet.png") and any(f"-{clip}-" in file for clip in CLIPS):
                sheets.append(os.path.relpath(os.path.join(folder, file), colour_root).replace("\\", "/"))
    sheets.sort()

    problems = []
    frames_checked = 0
    land6 = 0
    coverage_bad = 0
    for rel in sheets:
        name = os.path.basename(rel)
        base, sets = BASE_NAME.match(name), SET_NAME.match(name)
        m = base or sets
        assert m, rel
        clip, direction = m["clip"], m["dir"]
        normal_path = os.path.join(normal_root, rel[: -len(".png")] + "_NormalMap.png")
        if not os.path.exists(normal_path):
            problems.append(f"missing {normal_path}")
            continue
        colour, normal = load(os.path.join(colour_root, rel)), load(normal_path)
        if colour.shape != normal.shape:
            problems.append(f"size {normal.shape} != {colour.shape}: {rel}")
            continue
        if (normal[..., 3] != 255).any():
            problems.append(f"alpha < 255: {rel}")
        if base:
            idle = os.path.join(colour_root, rel.split("/")[0], "Idle", f"Player-{m['part']}-Idle-{direction}-Sheet_NormalMap.png")
        else:
            idle = os.path.join(colour_root, "Sets", "Sets", m["set"], "Idle", f"Set-{m['set']}-{m['part']}-Idle-{direction}-Sheet_NormalMap.png")
        idle_f1 = load(idle)[:, :FRAME]
        idle_values = {tuple(v) for v in idle_f1.reshape(-1, 4)}
        for f in range(normal.shape[1] // FRAME):
            n, c = normal[:, f * FRAME:(f + 1) * FRAME], colour[:, f * FRAME:(f + 1) * FRAME]
            frames_checked += 1
            mismatch = int(((~is_bg(n)) != (c[..., 3] > 0)).sum())
            if mismatch:
                coverage_bad += 1
                problems.append(f"coverage mismatch {mismatch} px: {rel} frame {f + 1}")
            if not {tuple(v) for v in n.reshape(-1, 4)} <= idle_values:
                problems.append(f"values not in the Idle normal: {rel} frame {f + 1}")
            if clip == "Land" and f == 5:
                land6 += 1
                diff = int((n != idle_f1).any(axis=-1).sum())
                if diff:
                    problems.append(f"Land frame 6 differs from Idle frame 1 by {diff} px: {rel}")

    print(f"colour sheets: {len(sheets)}, frames checked: {frames_checked}, frames with coverage mismatch: {coverage_bad}, Land frame-6 checks: {land6}")
    for p in problems[:60]:
        print("PROBLEM", p)
    print(f"problems: {len(problems)}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
