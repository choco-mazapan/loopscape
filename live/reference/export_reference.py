"""Answer key for the live code-rain renderer.

Runs the style maker's own code-rain code (make_style.rain_prepare / rain_frame) at 1080p and saves:
  - the data the renderer loads: brightness per cell, the photo's and the stream's letter per cell, the letter atlas,
    the streams, the colour table (raw little-endian binaries described in meta.json);
  - lossless frames at 12 moments of the 40 s loop (frame-NNN.png), including the loop point.
Then it rebuilds every frame from the saved data alone, with plain numpy written the way the shader will work, and
checks that it matches the style maker exactly. If it does, the export holds everything the renderer needs.

    python live/reference/export_reference.py PHOTO OUT_DIR [--seed 7]
"""
import argparse
import json
import math
import os
import sys
import tempfile

import numpy as np
from PIL import Image, ImageOps

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, os.pardir, os.pardir, "skills", "loopscape-style", "scripts"))
import dotfx  # noqa: E402
import make_style as ms  # noqa: E402

W, H, N = 1920, 1080, 960
# integer frames, frames where heads sit mid-row, a run of neighbours, and the end of the loop
FRAMES = (0, 1, 2, 3, 120, 240, 241, 480, 600, 720, 958, 959)


def prepare(photo, seed):
    cfg = dict(dotfx.PRESETS["ascii-terminal"])
    cfg["cell"], cfg["cell_h"] = 14, int(round(14 / dotfx.DEFAULTS["glyph_aspect"]))
    pw = math.ceil(W / cfg["cell"]) * cfg["cell"]
    ph = math.ceil(H / cfg["cell_h"]) * cfg["cell_h"]
    src = ImageOps.fit(ImageOps.exif_transpose(Image.open(photo)).convert("RGB"), (pw, ph), Image.LANCZOS)
    with tempfile.TemporaryDirectory() as tmp:
        path = os.path.join(tmp, "source.png")
        src.save(path)
        ms._init(cfg, (pw, ph), path, size=(W, H),
                 extra=("coderain", dict(laps=1, strength=1.0, seed=seed, palette=ms.RAIN_PALETTE)))
    return ms.G["extra_prep"], (pw, ph)


def rebuild(R, pad, i):
    """One frame from the exported data only: the same steps the pixel shader takes, per cell then per pixel."""
    gw, gh, cw, ch = R["gw"], R["gh"], R["cw"], R["ch"]
    st = R["streams"]
    rows = np.arange(gh)[None, :]
    col, track, phase, tail, amp = (st[:, q] for q in range(5))
    h = track * ((phase + R["laps"] * i / N) % 1)
    k0 = np.floor(h).astype(np.int64)
    f = (h - np.floor(h))[:, None]
    t = track.astype(np.int64)[:, None]
    d0, d1 = (k0[:, None] - rows) % t, (k0[:, None] + 1 - rows) % t
    T = lambda d: np.maximum(0, 1 - d / tail[:, None]) ** 2 * (d < tail[:, None])  # noqa: E731
    s = amp[:, None] * ((1 - f) * T(d0) + f * T(d1))
    hd = amp[:, None] * ((1 - f) * (d0 == 0) + f * (d1 == 0))
    dark, unlit = np.ones((gw, gh)), np.ones((gw, gh))
    np.multiply.at(dark, col.astype(np.int64), 1 - s)
    np.multiply.at(unlit, col.astype(np.int64), 1 - hd)
    r = np.clip((1 - dark.T) * R["strength"], 0, 1)
    head = np.clip((1 - unlit.T) * R["strength"], 0, 1)
    p = R["p"]
    floor = 0.06 + 0.62 * p
    b = floor + (1 - floor) * r ** 1.3 * (0.75 + 0.25 * p)
    b = b + (1 - b) * 0.85 * head
    colour = R["lut"][np.clip(b * 255 + 0.5, 0, 255).astype(np.uint8)]
    w = np.clip(r / 0.35, 0, 1)
    atlas = R["atlas"]
    up = lambda a: np.repeat(np.repeat(a, ch, 0), cw, 1)  # noqa: E731
    glyph = lambda idx: atlas[idx].transpose(0, 2, 1, 3).reshape(gh * ch, gw * cw)  # noqa: E731
    a0, a1 = glyph(R["photo_idx"]), glyph(R["code_idx"])
    alpha = (a0 + (a1 - a0) * up(w[..., None])[..., 0])[..., None]
    bg = R["lut"][0]
    out = bg + (up(colour) - bg) * alpha
    x, y = (pad[0] - W) // 2, (pad[1] - H) // 2
    return (out[y:y + H, x:x + W] * 255 + 0.5).astype(np.uint8)


def main():
    a = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    a.add_argument("photo")
    a.add_argument("out")
    a.add_argument("--seed", type=int, default=7)
    o = a.parse_args()
    os.makedirs(o.out, exist_ok=True)
    R, pad = prepare(o.photo, o.seed)

    def save(name, arr, dtype):
        arr = np.ascontiguousarray(arr, dtype)
        arr.astype(arr.dtype.newbyteorder("<")).tofile(os.path.join(o.out, name))
        return dict(file=name, dtype=np.dtype(dtype).name, shape=list(arr.shape))

    meta = dict(
        version=1, style="code-rain", width=W, height=H, frames_per_loop=N, fps=24, seed=o.seed,
        pad=list(pad), crop=[(pad[0] - W) // 2, (pad[1] - H) // 2],
        cell=[R["cw"], R["ch"]], grid=[R["gw"], R["gh"]], laps=R["laps"], strength=R["strength"],
        brightness=save("brightness.f32", R["p"], np.float32),            # gh x gw, 0..1
        photo_letter=save("photo_letter.u8", R["photo_idx"], np.uint8),   # gh x gw, index into the atlas
        code_letter=save("code_letter.u8", R["code_idx"], np.uint8),      # gh x gw
        atlas=save("atlas.f32", R["atlas"], np.float32),                  # letters x ch x cw, ink 0..1
        streams=save("streams.f64", R["streams"], np.float64),            # column, track rows, phase, tail, strength
        palette=save("palette.f32", R["lut"], np.float32),                # 256 x RGB 0..1, index 0 = background
        reference_frames=list(FRAMES),
    )
    with open(os.path.join(o.out, "meta.json"), "w", encoding="utf-8", newline="\n") as fh:
        json.dump(meta, fh, indent=1)

    worst = 0
    if ms.rain_frame(N, N) != ms.rain_frame(0, N):     # the loop point: frame 960 must be frame 0
        sys.exit("frame 960 differs from frame 0: the loop would jump")
    for i in FRAMES:
        ref = np.frombuffer(ms.rain_frame(i, N), np.uint8).reshape(H, W, 3)
        Image.fromarray(ref).save(os.path.join(o.out, f"frame-{i:03d}.png"), optimize=False)
        diff = np.abs(rebuild(R, pad, i).astype(int) - ref).max()
        worst = max(worst, int(diff))
    print(f"exported {len(FRAMES)} frames and the data to {o.out}")
    print(f"rebuilt from the exported data: largest difference {worst}/255")
    if worst > 1:
        sys.exit("the exported data does not reproduce the frames")


if __name__ == "__main__":
    main()
