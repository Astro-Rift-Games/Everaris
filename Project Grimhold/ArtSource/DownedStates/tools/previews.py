"""Builds every GIF and contact sheet in preview/ from the exported sheets in png/ (never from the recipes).

GIFs: one per clip, facing and skin, all frames, the clip's own frame time, infinite loop, transparent background.
  preview/<Skin>/<Clip>/<Clip>_<dir>.gif       96x96, original resolution
  preview/<Skin>/<Clip>/x4/<Clip>_<dir>.gif    the same frames at 4x, nearest neighbour
  preview/<Skin>/Downed_Sequence.gif           six facings: stance, Enter, Idle, Move x2, Idle, Recover, stance (4x)
  preview/<Skin>/contact_sheet_<Clip>.png      rows S N SE NE SW NW, columns frames (4x)
"""
import os
import shutil
import sys
from concurrent.futures import ProcessPoolExecutor
from PIL import Image
from recipes import CLIPS, DIRS, M, SK, HERE

ART = os.path.normpath(os.path.join(HERE, ".."))
WIN = (28, 30, 68, 66)
BG = (70, 70, 85, 255)


def sheet_path(skin, module, clip, d):
    if skin == "Base":
        return f"{ART}/png/{module}/{clip}/Player-{module}-{clip}-{d}-Sheet.png"
    return f"{ART}/png/Sets/Sets/{skin}/{clip}/Set-{skin}-{SK[skin][M.index(module)]}-{clip}-{d}-Sheet.png"


def composites(skin, clip, d):
    """Frames as the character renders: per module, the Base module and then the Set part."""
    out = None
    for m in M:
        for s in dict.fromkeys(("Base", skin)):
            im = Image.open(sheet_path(s, m, clip, d)).convert("RGBA")
            out = out or Image.new("RGBA", im.size)
            out.alpha_composite(im)
    return [out.crop((x, 0, x + 96, 96)) for x in range(0, out.width, 96)]


def save_gif(path, frames, durations):
    """Exact colours: one shared palette, index 0 transparent, no dithering."""
    index = {}
    pages = []
    for f in frames:
        data = bytearray()
        for r, g, b, a in f.get_flattened_data():
            data.append(0 if a == 0 else index.setdefault((r, g, b), len(index) + 1))
        pages.append(bytes(data))
    assert len(index) < 256, path
    flat = [255, 0, 255] + [v for c in index for v in c]
    flat += [0] * (768 - len(flat))
    images = []
    for f, data in zip(frames, pages):
        p = Image.frombytes("P", f.size, data)
        p.putpalette(flat)
        images.append(p)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    images[0].save(path, save_all=True, append_images=images[1:], duration=durations, loop=0, transparency=0, disposal=2,
                   optimize=False)


def scaled(im, k):
    return im.resize((im.width * k, im.height * k), Image.NEAREST)


def grid(cells, columns):
    w, h = (WIN[2] - WIN[0]) * 4, (WIN[3] - WIN[1]) * 4
    rows = (len(cells) + columns - 1) // columns
    out = Image.new("RGBA", (columns * (w + 4), rows * (h + 4)), (20, 20, 24, 255))
    for i, c in enumerate(cells):
        cell = Image.new("RGBA", (w, h), BG)
        if c:
            cell.alpha_composite(scaled(c.crop(WIN), 4))
        out.paste(cell, (i % columns * (w + 4), i // columns * (h + 4)))
    return out


def build(skin):
    base = f"{ART}/preview/{skin}"
    if os.path.isdir(base):
        shutil.rmtree(base)
    clips = {(c, d): composites(skin, c, d) for c in CLIPS for d in DIRS}
    for (c, d), frames in clips.items():
        ms = CLIPS[c][1]
        save_gif(f"{base}/{c}/{c}_{d}.gif", frames, [ms] * len(frames))
        save_gif(f"{base}/{c}/x4/{c}_{d}.gif", [scaled(f, 4) for f in frames], [ms] * len(frames))
    for c in CLIPS:
        n = len(clips[c, "S"])
        grid([f for d in DIRS for f in clips[c, d]], n).save(f"{base}/contact_sheet_{c}.png")
    order = ["Downed_Enter", "Downed_Idle", "Downed_Move", "Downed_Move", "Downed_Idle", "Downed_Recover"]
    steps = [([clips["Downed_Enter", d][0] for d in DIRS], 600)]
    for c in order:
        steps += [([clips[c, d][i] for d in DIRS], CLIPS[c][1]) for i in range(len(clips[c, "S"]))]
    steps.append(([clips["Downed_Recover", d][-1] for d in DIRS], 600))
    save_gif(f"{base}/Downed_Sequence.gif", [grid(cells, 3) for cells, _ in steps], [ms for _, ms in steps])
    return skin


if __name__ == "__main__":
    with ProcessPoolExecutor(4) as pool:
        print("previews:", ", ".join(pool.map(build, sys.argv[1:] or list(SK))))
