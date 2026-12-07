"""Checks that the hand sorting orders keyed by the vertical-state clips reproduce the authored layer order (ART-51).

The Unity depth of each module is its SpriteRenderer sortingOrder, and an equipment layer sits one slot above the base part it
dresses (EquipmentLayerSortingRule). This script composites the shipped sheets (Base, and each Set part over its Base module)
with the orders the clips key, and compares the result with the source composite (README "Technical sheet", layer order):

  Climb          Legs, Body, LeftHand, RightHand, Head        hands keyed 4 / 4 (Body 2 < hands 4, glove 5 < Head 6)
  Fall and Land  Legs, Body, LeftHand, Head, RightHand        hands keyed 4 / 30
  Land, last frame of N, NE, NW   must equal the shipped Idle stance, drawn with Idle's orders (hands behind the Body, -2 / -2)

Every count must be 0 px. Needs Pillow and numpy; run from anywhere:  python verify_sorting.py
"""
import os
import sys

import numpy as np
from PIL import Image

UNITY = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))
ART = os.path.join(UNITY, "Assets", "Art", "Character")

SHEET_ORDER = ("Legs", "Body", "LeftHand", "Head", "RightHand")
CLIMB_ORDER = ("Legs", "Body", "LeftHand", "RightHand", "Head")
PREFAB = {"Legs": 0, "Body": 2, "LeftHand": 4, "Head": 6, "RightHand": 30}
BACK = ("N", "NE", "NW")
SIX = ("N", "NE", "NW", "S", "SE", "SW")
CLIPS = (("ClimbLadder", 8, BACK), ("ClimbRope", 8, BACK), ("Fall", 4, SIX), ("Land", 6, SIX))

SETS = {
    "Base": None,
    "ArcaneMage": dict(Legs="Trousers", Body="Garb", Head="Hat", LeftHand="LeftGlove", RightHand="RightGlove"),
    "ArmyRanger": dict(Legs="Trousers", Body="Armor", Head="Hat", LeftHand="LeftGlove", RightHand="RightGlove"),
    "FireMage": dict(Legs="Trousers", Body="Garb", Head="Hood", LeftHand="LeftGlove", RightHand="RightGlove"),
    "ForestRanger": dict(Legs="Trousers", Body="LeatherArmor", Head="Hood", LeftHand="LeftGlove", RightHand="RightGlove"),
    "HeavyArmor": dict(Legs="LegPlate", Body="Breastplate", Head="Helmet", LeftHand="LeftGauntlet", RightHand="RightGauntlet"),
    "LightArmor": dict(Legs="ChainMailTrousers", Body="ChainMailArmor", Head="OpenSallet", LeftHand="LeftGlove", RightHand="RightGlove"),
}


def load(skin, clip, module, facing):
    if skin == "Base":
        path = f"{ART}/{module}/{clip}/Player-{module}-{clip}-{facing}-Sheet.png"
    else:
        part = SETS[skin][module]
        path = f"{ART}/Sets/Sets/{skin}/{clip}/Set-{skin}-{part}-{clip}-{facing}-Sheet.png"
    return np.array(Image.open(path).convert("RGBA"))


def composite(layers):
    """layers: (sort, tie, image); painted bottom to top by (sort, tie)."""
    out = np.zeros_like(layers[0][2])
    for _, _, image in sorted(layers, key=lambda layer: (layer[0], layer[1])):
        out = np.where(image[..., 3:4] > 0, image, out)
    return out


def drawn(base, part, orders, ties, frame):
    layers = []
    for module in SHEET_ORDER:
        layers.append((orders[module], ties.get(module, 0), base[module][:, frame * 96:(frame + 1) * 96]))
        if part:
            layers.append((orders[module] + 1, ties.get(module, 0), part[module][:, frame * 96:(frame + 1) * 96]))
    return composite(layers)


def source(base, part, order, frame):
    layers = []
    for index, module in enumerate(order):
        layers.append((index * 2, 0, base[module][:, frame * 96:(frame + 1) * 96]))
        if part:
            layers.append((index * 2 + 1, 0, part[module][:, frame * 96:(frame + 1) * 96]))
    return composite(layers)


def differing(a, b):
    return int((a != b).any(axis=2).sum())


def main():
    failures = 0
    checked = 0
    for clip, frames, facings in CLIPS:
        climb = clip.startswith("Climb")
        for skin in SETS:
            for facing in facings:
                base = {m: load("Base", clip, m, facing) for m in SHEET_ORDER}
                part = {m: load(skin, clip, m, facing) for m in SHEET_ORDER} if skin != "Base" else None
                for frame in range(frames):
                    last_land_back = clip == "Land" and frame == frames - 1 and facing in BACK
                    if climb:
                        orders = dict(PREFAB, RightHand=4)
                        tie_sets = ({"LeftHand": 0, "RightHand": 1}, {"LeftHand": 1, "RightHand": 0})
                        expected = source(base, part, CLIMB_ORDER, frame)
                    elif last_land_back:
                        orders = dict(PREFAB, LeftHand=-2, RightHand=-2)
                        tie_sets = ({},)
                        idle_base = {m: load("Base", "Idle", m, facing) for m in SHEET_ORDER}
                        idle_part = {m: load(skin, "Idle", m, facing) for m in SHEET_ORDER} if skin != "Base" else None
                        expected = drawn(idle_base, idle_part, orders, {}, 0)  # the shipped Idle stance, Idle's orders
                    else:
                        orders = dict(PREFAB)
                        tie_sets = ({},)
                        expected = source(base, part, SHEET_ORDER, frame)
                    for ties in tie_sets:
                        checked += 1
                        diff = differing(drawn(base, part, orders, ties, frame), expected)
                        if diff:
                            failures += 1
                            print(f"MISMATCH {clip} {skin} {facing} frame {frame + 1}: {diff} px")
    print(f"{checked} composites checked, {failures} mismatching")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
