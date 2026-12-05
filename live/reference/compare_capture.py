"""Compares the live renderer's captured frames with the answer key.

    loopscape-live.exe --style KEY --capture CAPTURED --frames 0,1,...,960
    python live/reference/compare_capture.py KEY CAPTURED [--save-diff DIR]

For each reference frame in KEY (frame-NNN.png) it reads CAPTURED/frame-NNN.rgb and reports how many colour values
are within 2/255 of the answer key and the largest difference. Passes when at least 99.9% are within 2/255 in every
frame. If CAPTURED also holds frame-960.rgb, checks the loop point: frame 960 must equal frame 0 exactly.
"""
import argparse
import json
import os
import sys

import numpy as np
from PIL import Image

GATE = 0.999


def main():
    a = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    a.add_argument("key")
    a.add_argument("captured")
    a.add_argument("--save-diff", help="save an amplified difference picture per frame here")
    o = a.parse_args()
    with open(os.path.join(o.key, "meta.json"), encoding="utf-8") as fh:
        meta = json.load(fh)
    W, H = meta["width"], meta["height"]

    def captured(i):
        path = os.path.join(o.captured, f"frame-{i:03d}.rgb")
        return np.fromfile(path, np.uint8).reshape(H, W, 3)

    ok = True
    worst_share = 1.0
    for i in meta["reference_frames"]:
        ref = np.asarray(Image.open(os.path.join(o.key, f"frame-{i:03d}.png")).convert("RGB")).astype(int)
        got = captured(i).astype(int)
        diff = np.abs(got - ref)
        share = float((diff <= 2).mean())
        worst_share = min(worst_share, share)
        print(f"frame {i:3d}: {share * 100:.4f}% within 2/255, largest difference {diff.max()}/255")
        ok &= share >= GATE
        if o.save_diff:
            os.makedirs(o.save_diff, exist_ok=True)
            Image.fromarray(np.clip(diff * 40, 0, 255).astype(np.uint8)).save(
                os.path.join(o.save_diff, f"diff-{i:03d}.png"))
    print(f"worst frame: {worst_share * 100:.4f}% within 2/255 (gate {GATE * 100:.1f}%)")

    loop_path = os.path.join(o.captured, f"frame-{meta['frames_per_loop']:03d}.rgb")
    if os.path.exists(loop_path):
        same = np.array_equal(captured(meta["frames_per_loop"]), captured(0))
        print("loop point: frame", meta["frames_per_loop"], "is identical to frame 0" if same else "DIFFERS from frame 0")
        ok &= same
    print("PASS" if ok else "FAIL")
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
