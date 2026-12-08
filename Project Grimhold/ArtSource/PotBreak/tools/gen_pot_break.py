"""Builds the Pot break frames from the shipped intact jar (Pot-Close.png).

Usage: python -I gen_pot_break.py <Pot-Close.png> <out_dir> [<props_dir>]

Writes the 8 frames to <out_dir> and the per-layer frames to <out_dir>/base and <out_dir>/shards. With
<props_dir> it also writes the two explosion sheets (frames 2..7, 6 cells of 64x64) that the game draws
on separate renderers: Pot-Break-Base-Sheet.png (the jar base/stump, drawn in front like the intact jar)
and Pot-Break-Shards-Sheet.png (flying/landed shards and dust, drawn on the floor under walls), plus
Pot-Break-Shards-Pieces.png: the last shards cell (the landed remains) as its own 64x64 image, which Unity
slices into one sprite per 8-connected piece so characters can push them (BreakableDebrisPresenter). The
generator asserts it equals the last cell of the shards sheet and prints the piece rects.

Every frame is 64x64 at the same canvas coordinates as Pot-Close.png, so the pivot and the baseline
never move. The jar is split into a base (the lower body that stays as the stump) and SHARDS (the
upper body cut along fixed seeds). Shards keep the original pixels, so the sequence only uses the
colours of the intact jar. Perspective is top-down: a shard's screen position is its ground position
minus its height, so "up" in the air is "up" on screen, and landing brings it back to the ground.
Frame 0 is the intact jar and equals Pot-Close.png pixel-exactly.
"""
import os
import sys

from PIL import Image

SIZE = 64
OUTLINE = (33, 22, 18, 255)
SHADOW = (80, 55, 43, 255)
MID = (119, 85, 61, 255)
LIGHT = (147, 108, 62, 255)

# Fracture seeds (canvas px) that cut the upper body into shards, and the base cut line.
SEEDS = [(31, 24), (26, 27), (37, 27), (25, 32), (38, 32), (31, 30)]
BASE_TOP = {  # first row that belongs to the base, per column (jagged break line)
    24: 34, 25: 33, 26: 33, 27: 34, 28: 34, 29: 35, 30: 35, 31: 34,
    32: 34, 33: 33, 34: 33, 35: 34, 36: 34, 37: 33, 38: 33, 39: 34,
}
CENTER = (31.5, 31.0)

# Per shard: (final ground offset dx, dy, quarter turns when landed).
LANDING = [(1, -12, 0), (-11, -6, 1), (11, -8, 3), (-13, 5, 2), (13, 6, 1), (-3, 13, 0)]
H = 9  # peak height in px of a shard thrown from the jar

# Per frame: (travel fraction t, height fraction z, turned yet).
FLIGHT = {
    2: (0.10, 0.20, False),
    3: (0.40, 1.00, False),
    4: (0.75, 0.70, True),
    5: (1.00, 0.00, True),
    6: (1.00, 0.00, True),
    7: (1.00, 0.00, True),
}
HOP = {6: {1: 1, 3: 1, 4: 1}}  # shards that bounce 1 px on the settle frame
DURATIONS_MS = [80, 70, 60, 60, 60, 70, 70, 150]
CRACK_REACH = 7.5  # frame 1: crack length in px from the top of the jar


def load(path):
    img = Image.open(path).convert("RGBA")
    assert img.size == (SIZE, SIZE)
    return img


def jar_pixels(img):
    return {(x, y): img.getpixel((x, y)) for y in range(SIZE) for x in range(SIZE) if img.getpixel((x, y))[3]}


def split(jar):
    """Returns (base pixels, [shard pixels]) from the intact jar."""
    base = {p: c for p, c in jar.items() if p[1] >= BASE_TOP.get(p[0], 99)}
    shards = [dict() for _ in SEEDS]
    for p, c in jar.items():
        if p in base:
            continue
        nearest = min(range(len(SEEDS)), key=lambda i: (p[0] - SEEDS[i][0]) ** 2 + (p[1] - SEEDS[i][1]) ** 2)
        shards[nearest][p] = c
    owner = {p: -1 for p in base}
    for i, sh in enumerate(shards):
        for p in sh:
            owner[p] = i
    for i, sh in enumerate(shards):  # freshly broken ceramic: cut edges show the light core
        for p in list(sh):
            x, y = p
            cut = any(q in owner and owner[q] != i for q in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)))
            if cut and sh[p] != OUTLINE:
                sh[p] = LIGHT
    return base, shards


def owner_map(base, shards):
    owner = {p: -1 for p in base}
    for i, s in enumerate(shards):
        for p in s:
            owner[p] = i
    return owner


def crack_pixels(owner):
    """One-pixel crack lines on the seams between pieces."""
    seam = set()
    for (x, y), o in owner.items():
        for q in ((x + 1, y), (x, y + 1)):
            if q in owner and owner[q] != o:
                seam.add((x, y))
    return seam


def centroid(pixels):
    xs = [p[0] for p in pixels]
    ys = [p[1] for p in pixels]
    return round(sum(xs) / len(xs)), round(sum(ys) / len(ys))


def turn(pixels, pivot, quarters):
    out = {}
    for (x, y), c in pixels.items():
        dx, dy = x - pivot[0], y - pivot[1]
        for _ in range(quarters % 4):
            dx, dy = -dy, dx
        out[(pivot[0] + dx, pivot[1] + dy)] = c
    return out


def stamp(img, pixels, dx=0, dy=0):
    for (x, y), c in pixels.items():
        nx, ny = x + dx, y + dy
        assert 0 <= nx < SIZE and 0 <= ny < SIZE, f"pixel out of canvas at {(nx, ny)}"
        img.putpixel((nx, ny), c)


def stump(base):
    """The base with a lit, jagged break line over a dark hollow, so the remains read as a broken pot."""
    pix = dict(base)
    top = {}
    for (x, y) in base:
        top[x] = min(top.get(x, 99), y)
    for x, ty in top.items():
        pix[(x, ty)] = LIGHT if pix[(x, ty)] != OUTLINE else OUTLINE  # fracture edge
        if 26 <= x <= 37:
            pix[(x, ty + 1)] = OUTLINE  # hollow under the break line
    return pix


def dust(landed, color):
    """One-pixel puffs at the lower corners of each landed shard, only on empty pixels."""
    out = {}
    for pix in landed:
        xs = [p[0] for p in pix]
        ys = [p[1] for p in pix]
        out[(min(xs) - 1, max(ys) + 1)] = color
        out[(max(xs) + 1, max(ys) + 1)] = color
    return out


def build_frames(jar_img):
    jar = jar_pixels(jar_img)
    base, shards = split(jar)
    owner = owner_map(base, shards)
    pivots = [centroid(s) for s in shards]
    seams = crack_pixels(owner)
    broken_base = stump(base)

    frames = []
    shard_layers = []
    base_layers = []
    for f in range(8):
        img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
        shard_layer = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
        if f <= 1:
            stamp(img, jar)
            if f == 1:
                cr = {p: OUTLINE for p in seams if ((p[0] - 31.5) ** 2 + (p[1] - 24) ** 2) ** 0.5 <= CRACK_REACH}
                stamp(img, cr)
            frames.append(img)
            base_layers.append(img.copy())  # the jar is still whole: it all belongs to the base
            shard_layers.append(shard_layer)
            continue
        t, z, turned = FLIGHT[f]
        stamp(img, broken_base)
        landed = []
        order = sorted(range(len(shards)), key=lambda i: pivots[i][1] + LANDING[i][1] * t)
        for i in order:
            gx, gy, q = LANDING[i]
            px, py = pivots[i]
            pix = turn(shards[i], (px, py), q if turned else 0)
            if f == 2:  # bulge: one pixel out from the jar centre
                dx = 1 if px > CENTER[0] else -1
                dy = (1 if py > CENTER[1] else -1) - 1
            else:
                lift = round(H * z) + HOP.get(f, {}).get(i, 0)
                dx, dy = round(gx * t), round(gy * t) - lift
            stamp(img, pix, dx, dy)
            if f != 2:
                stamp(shard_layer, pix, dx, dy)
            if f in (5, 6):
                landed.append({(x + dx, y + dy): c for (x, y), c in pix.items()})
        if f in (5, 6):  # dust goes on empty pixels only, after everything else
            occupied = {(x, y) for y in range(SIZE) for x in range(SIZE) if img.getpixel((x, y))[3]}
            puffs = {p: c for p, c in dust(landed, LIGHT if f == 5 else MID).items() if p not in occupied}
            stamp(img, puffs)
            stamp(shard_layer, puffs)
        frames.append(img)
        shard_layers.append(shard_layer)
        if f == 2:  # the split: the jar is still nearly whole, so the whole frame is the base
            base_layers.append(img.copy())
        else:  # the stump, except the pixels a shard covers (shards were drawn over it)
            base_layer = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
            stamp(base_layer, {p: c for p, c in broken_base.items() if not shard_layer.getpixel(p)[3]})
            base_layers.append(base_layer)
    return frames, base_layers, shard_layers


def opaque(img):
    return {(x, y) for y in range(SIZE) for x in range(SIZE) if img.getpixel((x, y))[3]}


def check_layers(frames, base_layers, shard_layers):
    """Base over shards must equal every frame exactly, and the two layers never overlap."""
    for f in range(2, 8):
        assert not (opaque(base_layers[f]) & opaque(shard_layers[f])), f"frame {f}: base and shards overlap"
        merged = shard_layers[f].copy()
        merged.alpha_composite(base_layers[f])
        assert merged.tobytes() == frames[f].tobytes(), f"frame {f}: base over shards != original frame"
    assert not opaque(shard_layers[2]), "frame 2 must live entirely in the base"
    assert opaque(shard_layers[3]) and opaque(base_layers[3]), "frame 3 splits into stump and shards"


def sheet(layers):
    out = Image.new("RGBA", (SIZE * len(layers), SIZE), (0, 0, 0, 0))
    for i, img in enumerate(layers):
        out.paste(img, (i * SIZE, 0))
    return out


def piece_rects(img):
    """Bounding boxes (top, left, bottom, right, inclusive, image rows top-down) of the 8-connected opaque
    components of img, ordered by top row and then left column. Unity sprite rects are the same boxes with
    y counted from the bottom: y = SIZE - 1 - bottom. The slicing in Unity must use exactly these rects."""
    pixels = opaque(img)
    seen = set()
    rects = []
    for start in sorted(pixels, key=lambda p: (p[1], p[0])):
        if start in seen:
            continue
        stack = [start]
        seen.add(start)
        xs, ys = [], []
        while stack:
            x, y = stack.pop()
            xs.append(x)
            ys.append(y)
            for dx in (-1, 0, 1):
                for dy in (-1, 0, 1):
                    n = (x + dx, y + dy)
                    if n in pixels and n not in seen:
                        seen.add(n)
                        stack.append(n)
        rects.append((min(ys), min(xs), max(ys), max(xs)))
    return sorted(rects)


def main(close_path, out_dir, props_dir=None):
    os.makedirs(out_dir, exist_ok=True)
    jar_img = load(close_path)
    frames, base_layers, shard_layers = build_frames(jar_img)
    check_layers(frames, base_layers, shard_layers)
    assert frames[0].tobytes() == jar_img.tobytes(), "frame 0 must equal Pot-Close.png"
    for img in frames:
        assert img.size == (SIZE, SIZE)
        assert set(img.getchannel("A").tobytes()) <= {0, 255}, "hard alpha only"
    for i, img in enumerate(frames):
        img.save(os.path.join(out_dir, f"Pot-Break-{i:02d}.png"))
    for name, layers in (("base", base_layers), ("shards", shard_layers)):
        os.makedirs(os.path.join(out_dir, name), exist_ok=True)
        for i, img in enumerate(layers):
            img.save(os.path.join(out_dir, name, f"Pot-Break-{name}-{i:02d}.png"))
    if props_dir:
        os.makedirs(props_dir, exist_ok=True)
        sheet(base_layers[2:]).save(os.path.join(props_dir, "Pot-Break-Base-Sheet.png"))
        shards_sheet = sheet(shard_layers[2:])
        shards_sheet.save(os.path.join(props_dir, "Pot-Break-Shards-Sheet.png"))
        pieces = shard_layers[7]
        last_cell = shards_sheet.crop((SIZE * 5, 0, SIZE * 6, SIZE))
        assert pieces.tobytes() == last_cell.tobytes(), "pieces image must equal the last shards cell"
        pieces.save(os.path.join(props_dir, "Pot-Break-Shards-Pieces.png"))
        rects = piece_rects(pieces)
        print("Pot-Break-Shards-Pieces: %d pieces (top, left, bottom, right): %s" % (len(rects), rects))
    print("frames", len(frames), "frame 0 == Pot-Close OK; base over shards == frames 2..7 OK, layers disjoint OK")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else None)
