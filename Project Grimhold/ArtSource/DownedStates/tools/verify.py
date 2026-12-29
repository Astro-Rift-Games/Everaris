"""Checks the saved sources, the exported sheets and the GIFs. Exits 1 when anything differs."""
import os
import struct
import sys
from concurrent.futures import ProcessPoolExecutor
from PIL import Image
from recipes import CLIPS, DIRS, M, SK, plans, render, stance
from previews import ART, composites, scaled, sheet_path

MIRROR = {"SE": "SW", "NE": "NW"}
SWAP = {"LeftHand": "RightHand", "RightHand": "LeftHand"}


def cut(im):
    return [im.crop((x, 0, x + 96, 96)) for x in range(0, im.width, 96)]


def same(a, b):
    return a.size == b.size and a.tobytes() == b.tobytes()


def clean(im):
    """Transparent pixels normalised, so only visible pixels are compared."""
    out = Image.new("RGBA", im.size)
    out.paste(im, (0, 0), im.getchannel("A").point(lambda a: 255 if a else 0))
    return out


def aseprite_info(path):
    """(frame durations, layer names) read from the .aseprite bytes."""
    data = open(path, "rb").read()
    count = struct.unpack_from("<H", data, 6)[0]
    pos, durations, layers = 128, [], []
    for _ in range(count):
        size, _, old, ms = struct.unpack_from("<IHHH", data, pos)
        chunks = struct.unpack_from("<I", data, pos + 12)[0] or old
        durations.append(ms)
        p = pos + 16
        for _ in range(chunks):
            csize, kind = struct.unpack_from("<IH", data, p)
            if kind == 0x2004:
                n = struct.unpack_from("<H", data, p + 6 + 16)[0]
                layers.append(data[p + 24:p + 24 + n].decode())
            p += csize
        pos += size
    return durations, layers


def check(skin):
    bad, n = [], dict(sheets=0, frames=0, gifs=0)
    sheets = {}
    for clip in CLIPS:
        plan = plans(clip)
        for d in DIRS:
            expected = [render(f, skin) for f in plan[d]]
            for m in M:
                im = Image.open(sheet_path(skin, m, clip, d))
                n["sheets"] += 1
                if im.mode != "RGBA" or im.size != (96 * len(expected), 96):
                    bad.append(f"format {clip} {d} {m} {im.mode} {im.size}")
                    continue
                if set(im.getchannel("A").get_flattened_data()) - {0, 255}:
                    bad.append(f"soft alpha {clip} {d} {m}")
                im = clean(im)
                shipped = {c for f in ("S", "N", "SE", "NE", "SW", "NW") for c in stance(skin, m, f).get_flattened_data() if c[3]}
                if {c for c in im.get_flattened_data() if c[3]} - shipped:
                    bad.append(f"colour outside the shipped part {clip} {d} {m}")
                frames = sheets[clip, d, m] = cut(im)
                for i, f in enumerate(frames):
                    n["frames"] += 1
                    if not same(f, clean(expected[i][m])):
                        bad.append(f"sheet differs from recipe {clip} {d} {m} frame {i + 1}")
                    if not f.getbbox():
                        bad.append(f"empty {clip} {d} {m} frame {i + 1}")
    for d in DIRS:
        for m in M:
            first, last = clean(stance(skin, m, d)), sheets["Downed_Idle", d, m][0]
            joins = {"Enter starts on Idle stance": (sheets["Downed_Enter", d, m][0], first),
                     "Recover ends on Idle stance": (sheets["Downed_Recover", d, m][-1], first),
                     "Enter ends on Downed_Idle": (sheets["Downed_Enter", d, m][-1], last),
                     "Recover starts on Downed_Idle": (sheets["Downed_Recover", d, m][0], last),
                     "Move starts on Downed_Idle": (sheets["Downed_Move", d, m][0], last)}
            bad += [f"{k}: {d} {m}" for k, (a, b) in joins.items() if not same(a, b)]
    if skin == "Base":
        for clip in CLIPS:
            for a, b in MIRROR.items():
                for m in M:
                    for i, (x, y) in enumerate(zip(sheets[clip, a, m], sheets[clip, b, SWAP.get(m, m)])):
                        if not same(x.transpose(Image.FLIP_LEFT_RIGHT), y):
                            bad.append(f"mirror {clip} {b} {m} frame {i + 1}")
    for clip, (_, ms, _) in CLIPS.items():
        for d in DIRS:
            frames = composites(skin, clip, d)
            for sub, k in (("", 1), ("/x4", 4)):
                g = Image.open(f"{ART}/preview/{skin}/{clip}{sub}/{clip}_{d}.gif")
                n["gifs"] += 1
                if g.n_frames != len(frames) or g.info.get("loop") != 0:
                    bad.append(f"gif frames/loop {clip} {d}{sub} {g.n_frames}")
                    continue
                for i, f in enumerate(frames):
                    g.seek(i)
                    if g.info["duration"] != ms or not same(clean(g.convert("RGBA")), clean(scaled(f, k))):
                        bad.append(f"gif {clip} {d}{sub} frame {i + 1} {g.info['duration']} ms")
    return skin, n, bad


def main():
    bad = []
    names = [x for s in SK for x in [s, *(SK[s] or M)]]
    for clip, (_, ms, _) in CLIPS.items():
        for d in DIRS:
            durations, layers = aseprite_info(f"{ART}/aseprite/{clip}_{d}.aseprite")
            if durations != [ms] * len(plans(clip)[d]) or layers != names:
                bad.append(f"source {clip}_{d}: {durations} {layers}")
    with ProcessPoolExecutor(4) as pool:
        for skin, n, b in pool.map(check, SK):
            print(f"{skin}: {n['sheets']} sheets, {n['frames']} layer frames, {n['gifs']} gifs, {len(b)} problems")
            bad += [f"{skin}: {x}" for x in b]
    print("\n".join(bad[:40]))
    print("VERIFY", "FAILED" if bad else "OK")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
