#!/usr/bin/env python3
"""dotfx: turn any image into LED dots, halftone, dither or pixel art.
Usage: python dotfx.py IMAGE_OR_VIDEO [--preset NAME|all] [-o OUTDIR] [overrides]"""
import argparse, os
import numpy as np
from PIL import Image, ImageFilter, ImageEnhance

PRESETS = {
    "led":         dict(cell=14, shape="circle", dot=0.80, bg="black", blur=0,  sat=1.2,  bright=0.92, contrast=1.25, glow=0.12),
    "soft-led":    dict(cell=18, shape="circle", dot=0.80, bg="black", blur=18, sat=1.3,  bright=0.90, contrast=1.25, glow=0.20),
    "dither":      dict(cell=6,  shape="circle", dot=0.90, bg="black", levels=3, bayer=4, sat=1.3, contrast=1.25),
    "fine-dither": dict(cell=3,  shape="square", dot=1.00, levels=3, bayer=8, sat=1.3, bright=1.15, contrast=1.1),
    "duotone":     dict(cell=3,  shape="square", dot=1.00, levels=2, bayer=8, duo=("#2B45D6", "#FFFFFF"), stretch=True, contrast=1.1),
    "pixel":       dict(cell=9,  shape="square", dot=0.78, bg="soft", levels=6, bayer=4, sat=0.75, bright=1.05, contrast=1.1),
    # the photo at half strength with a halftone of itself on top, recoloured by a gradient map (see screen_print)
    "screenprint": dict(cell=7,  grad=("#2A0B03", "#C0601F", "#FFF4E2"), mix=0.5, contrast=1.1),
    # real characters (see ascii_art): green on black, ink on paper, and the screenprint colours
    "ascii-terminal": dict(cell=14, shape="ascii", duo=("#09120E", "#A6D8AE"), ink="light", contrast=1.1),
    "ascii-paper":    dict(cell=16, shape="ascii", duo=("#39342E", "#EEE6D7"), ink="dark", contrast=1.1),
    "ascii-print":    dict(cell=14, shape="ascii", grad=("#2A0B03", "#C0601F", "#FFF4E2"), mix=0.75, contrast=1.1),
}
DEFAULTS = dict(cell=12, shape="circle", dot=0.8, bg="black", blur=0, sat=1.0, bright=1.0, contrast=1.0,
                glow=0.0, levels=0, bayer=8, duo=None, stretch=False, width=1512, grad=None, mix=0.5,
                font="jetbrains", ramp="calm", ink="light", glyph_aspect=0.64, glyph_scale=0.85, cell_h=None)

def bayer(n):
    m = np.array([[0]])
    while m.shape[0] < n:
        m = np.block([[4 * m, 4 * m + 2], [4 * m + 3, 4 * m + 1]])
    return m.astype(np.float32) / (n * n) - 0.5 + 0.5 / (n * n)

def cell_mask(cell, frac, shape, ss=4):
    n = cell * ss
    y, x = np.mgrid[0:n, 0:n] + 0.5
    c, r = n / 2, frac * n / 2
    if shape == "circle":
        m = (x - c) ** 2 + (y - c) ** 2 <= r * r
    elif shape == "line":
        m = abs(y - c) <= r * 0.5
    else:
        m = (abs(x - c) <= r) & (abs(y - c) <= r)
    return m.astype(np.float32).reshape(cell, ss, cell, ss).mean(axis=(1, 3))

def hex_rgb(h):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)], np.float32) / 255

def _area_within(d, c):
    """share of a c x c cell lying within distance d of its centre (a circle, clipped by the cell's edges)"""
    h = c / 2
    a = np.pi * d * d
    out = d > h
    if np.any(out):
        do = d[out]
        a[out] -= 4 * (do * do * np.arccos(h / do) - h * np.sqrt(do * do - h * h))
    return np.clip(a / (c * c), 0, 1)


def screen_print(img, cell, grad, mix, stretch=False):
    """Screen-print look: the photo at (1 - mix) strength plus, at mix strength, a halftone of itself (round white
    dots on a fixed square grid; a dot covers as much of its cell as the photo is bright there, so dots merge in the
    highlights). Fine detail survives between the dots; smooth areas read as pure halftone. The grey result is then
    recoloured by a gradient map through the `grad` colours, dark to light."""
    w, h = img.width // cell * cell, img.height // cell * cell
    if w == 0 or h == 0:
        raise ValueError(f"the picture ({img.width}x{img.height}) is smaller than one {cell}px dot cell")
    img = img.crop((0, 0, w, h))
    lum = np.asarray(img.convert("L"), np.float32) / 255
    if stretch:
        lo, hi = np.percentile(lum, [2, 98])
        if hi - lo > 0.05:      # a flat frame would otherwise go all dark
            lum = np.clip((lum - lo) / (hi - lo), 0, 1)
    # dot size follows a slightly softened copy, so dots stay round rather than tracing every edge
    soft = np.asarray(Image.fromarray((lum * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(cell * 0.35)),
                      np.float32) / 255
    if cell < 3:
        dot = soft              # too small for round dots: the halftone is just the brightness
    else:
        # radius whose clipped circle covers `soft` of the cell
        rs = np.linspace(0, cell / np.sqrt(2), 256)
        radius = np.interp(soft, _area_within(rs, cell), rs)
        yy, xx = np.mgrid[0:cell, 0:cell] + 0.5 - cell / 2
        dist = np.tile(np.hypot(xx, yy), (h // cell, w // cell))
        dot = np.clip(radius - dist + 0.5, 0, 1)      # one pixel of anti-aliasing at the edge
        dot[soft <= 0.002] = 0
    g = (1 - mix) * lum + mix * dot
    stops = np.array([hex_rgb(c) for c in grad], np.float32)
    pos = np.linspace(0, 1, len(stops))
    rgb = np.stack([np.interp(g, pos, stops[:, k]) for k in range(3)], axis=-1)
    return Image.fromarray((np.clip(rgb, 0, 1) * 255 + 0.5).astype(np.uint8))


# ---------- ASCII: real characters from a font, one per cell, chosen by how much ink they put down ----------
# (designed with ChatGPT gpt-6.2-astra)
FONT_DIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), os.pardir, "fonts")
FONTS = {"jetbrains": "JetBrainsMono.ttf", "grotesk": "SpaceGrotesk-Medium.ttf",   # all SIL OFL 1.1, in ../fonts
         "pixel": "GeistPixel-Circle.ttf"}
RAMP_POOL = " .`',:;-~_=+!*^ivxzcoeasunrOCQ0AKXUZ8B&%$#NMW@"   # no slashes or bars: they flash as edges move
RAMPS = {"calm": 10, "detailed": 16}
_ATLAS = {}


def font_path(font):
    if font in FONTS:
        path = os.path.normpath(os.path.join(FONT_DIR, FONTS[font]))
    else:
        path = os.path.abspath(font)
    if not os.path.isfile(path):
        raise ValueError(f"can't find the font {path} (use {', '.join(FONTS)} or a .ttf/.otf file)")
    return path


def glyph_atlas(cw, ch, font="jetbrains", scale=0.85, ramp="calm"):
    """Characters drawn at 4x and averaged down to cw x ch, all at one font size (the widest fits the width, all of
    them together fit `scale` of the height, on one shared baseline), and the ones whose ink coverage is closest to
    evenly spaced steps from blank to the densest. Returns (alpha masks n x ch x cw, coverage n, characters),
    lightest first. Kept per process, so each worker builds it once."""
    path, ss = font_path(font), 4
    key = (cw, ch, path, scale, ramp)
    if key in _ATLAS:
        return _ATLAS[key]
    from PIL import ImageDraw, ImageFont
    W, H = cw * ss, ch * ss

    def fits(size):
        f = ImageFont.truetype(path, size)
        boxes = [f.getbbox(c, anchor="ls") for c in RAMP_POOL if c != " "]
        wide = max(b[2] - b[0] for b in boxes)
        top, bottom = min(b[1] for b in boxes), max(b[3] for b in boxes)
        return wide <= W - 2 * ss and bottom - top <= scale * H, f, boxes, top, bottom

    lo, hi = 1, H * 2               # largest size that fits
    while lo < hi:
        mid = (lo + hi + 1) // 2
        if fits(mid)[0]:
            lo = mid
        else:
            hi = mid - 1
    ok, f, boxes, top, bottom = fits(lo)
    if not ok:
        raise ValueError(f"characters can't fit in a {cw}x{ch} cell; use a bigger cell")
    base = (H - (bottom - top)) / 2 - top           # the whole set's height centred: '.' sits low, '-' mid
    masks, cover = [], []
    for c in RAMP_POOL:
        im = Image.new("L", (W, H), 0)
        if c != " ":
            b = f.getbbox(c, anchor="ls")
            ImageDraw.Draw(im).text(((W - (b[2] - b[0])) / 2 - b[0], base), c, font=f, fill=255, anchor="ls")
        m = np.asarray(im.resize((cw, ch), Image.BOX), np.float32) / 255
        masks.append(m)
        cover.append(float(m.mean()))
    cover = np.array(cover)
    n = RAMPS.get(ramp, 10)
    picked = []
    for t in np.linspace(0, cover.max(), n):        # nearest unused character to each step; ties go to the earlier
        order = np.argsort(np.abs(cover - t), kind="stable")     # (more legible) one in the pool
        j = next((int(j) for j in order                 # skipping ones too close to a character already picked
                  if all(abs(cover[j] - cover[k]) > 0.004 for k in picked)), None)
        if j is not None:
            picked.append(j)
    picked.sort(key=lambda j: cover[j])
    out = (np.stack([masks[j] for j in picked]), cover[picked], "".join(RAMP_POOL[j] for j in picked))
    _ATLAS[key] = out
    return out


def ascii_art(img, p):
    """ASCII look: the picture as a grid of characters (cw wide, ch tall), each picked by its cell's brightness.
    Light ink on a dark ground by default (`ink` "dark": dark ink on paper, where bright areas go blank)."""
    cw = max(2, int(p["cell"]))
    ch = max(2, int(p.get("cell_h") or round(cw / p["glyph_aspect"])))
    W0, H0 = img.size
    gw, gh = -(-W0 // cw), -(-H0 // ch)            # whole cells; partial ones at the edges are padded, then cut off
    if (gw * cw, gh * ch) != (W0, H0):
        img = Image.fromarray(np.pad(np.asarray(img), ((0, gh * ch - H0), (0, gw * cw - W0), (0, 0)), mode="edge"))
    masks, cover, _ = glyph_atlas(cw, ch, p["font"], p["glyph_scale"], p["ramp"])
    g = np.asarray(img.resize((gw, gh), Image.BOX), np.float32) / 255
    lum = g @ np.array([.299, .587, .114], np.float32)
    # the character follows a slightly smoothed brightness (the colour doesn't), so small moving details don't make
    # characters flick back and forth
    pad = np.pad(lum, 1, mode="edge")
    near = (pad[:-2, 1:-1] + 2 * lum + pad[2:, 1:-1]) / 4
    near = np.pad(near, ((0, 0), (1, 1)), mode="edge")
    near = (near[:, :-2] + 2 * lum + near[:, 2:]) / 4
    t = 0.75 * lum + 0.25 * near
    dark_ink = p["ink"] == "dark"
    if dark_ink:
        t = 1 - t
    target = cover[0] + np.clip(t, 0, 1) * (cover[-1] - cover[0])
    idx = np.searchsorted((cover[1:] + cover[:-1]) / 2, target)
    alpha = masks[idx].transpose(0, 2, 1, 3).reshape(gh * ch, gw * cw)        # (rows, cols, ch, cw) -> picture
    if p["grad"]:
        if len(p["grad"]) < 2:
            raise ValueError("grad needs at least two colours")
        full = np.asarray(img.convert("L"), np.float32) / 255
        mix = float(np.clip(p["mix"], 0, 1))
        grey = (1 - mix) * full + mix * (1 - alpha if dark_ink else alpha)
        stops = np.array([hex_rgb(c) for c in p["grad"]], np.float32)
        lut = np.stack([np.interp(np.linspace(0, 1, 256), np.linspace(0, 1, len(stops)), stops[:, k])
                        for k in range(3)], -1)
        rgb = lut[np.clip(grey * 255 + 0.5, 0, 255).astype(np.uint8)]
    elif p["duo"]:
        d, l = (hex_rgb(c) for c in p["duo"])
        ground, ink = (l, d) if dark_ink else (d, l)
        rgb = ground + (ink - ground) * alpha[..., None]
    else:
        # each character in its cell's colour, lifted a little so dark areas still show their letters
        inkc = 0.75 * g + 0.25 * np.array([1.0, 0.96, 0.88], np.float32)
        inkc = np.repeat(np.repeat(inkc, ch, 0), cw, 1)
        bg = p["bg"]
        ground = (hex_rgb(bg) if bg.startswith("#") else
                  np.ones(3, np.float32) if bg == "white" else np.zeros(3, np.float32))
        rgb = ground + (inkc - ground) * alpha[..., None]
    out = Image.fromarray((np.clip(rgb, 0, 1) * 255 + 0.5).astype(np.uint8))
    return out if out.size == (W0, H0) else out.crop((0, 0, W0, H0))


def apply(img, **o):
    p = {**DEFAULTS, **{k: v for k, v in o.items() if v is not None}}
    img = img.convert("RGB")
    if p["width"] and img.width > p["width"]:
        img = img.resize((p["width"], round(img.height * p["width"] / img.width)), Image.LANCZOS)
    if p["blur"]:
        img = img.filter(ImageFilter.GaussianBlur(p["blur"]))
    img = ImageEnhance.Color(img).enhance(p["sat"])
    img = ImageEnhance.Brightness(img).enhance(p["bright"])
    img = ImageEnhance.Contrast(img).enhance(p["contrast"])
    cell = max(1, int(p["cell"]))
    if p["shape"] == "ascii":       # before the gradient: --grad recolours the characters, not round dots
        return ascii_art(img, p)
    if p["grad"]:
        if len(p["grad"]) < 2:
            raise ValueError("grad needs at least two colours")
        return screen_print(img, cell, p["grad"], float(np.clip(p["mix"], 0, 1)), p["stretch"])
    gw, gh = img.width // cell, img.height // cell
    g = np.asarray(img.resize((gw, gh), Image.BOX), np.float32) / 255
    t = np.tile(bayer(p["bayer"]), (gh // p["bayer"] + 1, gw // p["bayer"] + 1))[:gh, :gw, None]
    L = p["levels"] - 1
    if p["duo"]:
        lum = (g @ np.array([.299, .587, .114], np.float32))[..., None]
        if p["stretch"]:
            lo, hi = np.percentile(lum, [3, 97])
            lum = np.clip((lum - lo) / (hi - lo + 1e-6), 0, 1) ** 1.6
        if L > 0:
            lum = np.clip(np.round(lum * L + t), 0, L) / L
        d, l = (hex_rgb(c) for c in p["duo"])
        g = d + (l - d) * lum
    elif L > 0:
        g = np.clip(np.round(g * L + t), 0, L) / L
    col = np.repeat(np.repeat(g, cell, 0), cell, 1)
    m = np.tile(cell_mask(cell, p["dot"], p["shape"]), (gh, gw))[..., None]
    if p["bg"] == "soft":
        b = np.asarray(img.filter(ImageFilter.GaussianBlur(cell * 1.5)).crop((0, 0, gw * cell, gh * cell)), np.float32) / 255
        b = np.clip(b * 1.12 + 0.06, 0, 1)
    elif p["bg"] == "white":
        b = np.ones_like(col)
    elif p["bg"].startswith("#"):
        b = np.ones_like(col) * hex_rgb(p["bg"])
    else:
        b = np.zeros_like(col)
    out = Image.fromarray((np.clip(b * (1 - m) + col * m, 0, 1) * 255).astype(np.uint8))
    if p["glow"]:
        gl = np.asarray(out.filter(ImageFilter.GaussianBlur(cell * 0.8)), np.float32)
        out = Image.fromarray(np.clip(np.asarray(out, np.float32) + gl * p["glow"], 0, 255).astype(np.uint8))
    return out

VIDEO_EXT = (".mp4", ".mov", ".m4v", ".webm", ".mkv", ".avi", ".gif")


def _probe(path):
    import json, subprocess
    r = subprocess.run(["ffprobe", "-v", "error", "-show_streams", "-of", "json", path],
                       capture_output=True, text=True, check=True)
    st = json.loads(r.stdout)["streams"]
    v = next(x for x in st if x["codec_type"] == "video")
    num, den = (v.get("avg_frame_rate") or v.get("r_frame_rate") or "30/1").split("/")
    fps = float(num) / float(den or 1) if float(num) else 30.0
    return int(v["width"]), int(v["height"]), fps, any(x["codec_type"] == "audio" for x in st)


def _frame_job(job):
    raw, size, cfg = job
    return apply(Image.frombytes("RGB", size, raw), **cfg)


def process_video(path, cfg, out_path, max_width=1080, workers=None):
    """Apply one effect to every frame of a video with ffmpeg pipes; keeps the audio track."""
    import subprocess
    from multiprocessing import Pool
    w, h, fps, has_audio = _probe(path)
    tw = min(w, max_width)
    tw -= tw % 2
    th = round(h * tw / w)
    th -= th % 2
    cfg = {**cfg, "width": tw}
    dec = subprocess.Popen(["ffmpeg", "-v", "error", "-i", path, "-vf", f"scale={tw}:{th}:flags=lanczos",
                            "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], stdout=subprocess.PIPE)
    fsz = tw * th * 3
    enc = None
    ow = oh = None
    n = 0

    def frames():
        while True:
            raw = dec.stdout.read(fsz)
            if len(raw) < fsz:
                return
            yield (raw, (tw, th), cfg)

    with Pool(workers) as pool:
        for img in pool.imap(_frame_job, frames(), chunksize=4):
            if enc is None:
                ow, oh = img.width - img.width % 2, img.height - img.height % 2
                cmd = ["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24",
                       "-s", f"{ow}x{oh}", "-r", f"{fps:.3f}", "-i", "-"]
                if has_audio:
                    cmd += ["-i", path, "-map", "0:v", "-map", "1:a", "-c:a", "aac", "-b:a", "160k", "-shortest"]
                cmd += ["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                        "-movflags", "+faststart", out_path + ".part.mp4"]
                enc = subprocess.Popen(cmd, stdin=subprocess.PIPE)
            if img.size != (ow, oh):
                img = img.crop((0, 0, ow, oh))
            enc.stdin.write(img.tobytes())
            n += 1
    dec.wait()
    enc.stdin.close()
    if enc.wait() != 0:
        raise SystemExit("ffmpeg failed while encoding")
    os.replace(out_path + ".part.mp4", out_path)
    return n


def main():
    a = argparse.ArgumentParser(description=__doc__)
    a.add_argument("image", help="an image, or a video (mp4, mov, webm, gif…)")
    a.add_argument("--preset", default=None, help="all, " + ", ".join(PRESETS) + " (images default to all, videos to led)")
    a.add_argument("-o", "--out", default="dotfx_out")
    for k in ("cell", "levels", "bayer", "width"):
        a.add_argument("--" + k, type=int)
    for k in ("dot", "blur", "sat", "bright", "contrast", "glow", "mix"):
        a.add_argument("--" + k, type=float)
    a.add_argument("--shape", choices=["circle", "square", "line", "ascii"])
    a.add_argument("--font", help="ascii: jetbrains (default), grotesk, pixel, or a .ttf/.otf file")
    a.add_argument("--ramp", choices=list(RAMPS), help="ascii: calm (10 characters, default) or detailed (16)")
    a.add_argument("--ink", choices=["light", "dark"], help="ascii: light (on dark, default) or dark (on paper)")
    a.add_argument("--glyph-aspect", type=float, help="ascii: character width / height, 0.55-1 (default 0.64)")
    a.add_argument("--glyph-scale", type=float, help="ascii: how much of the height a character fills, 0.7-1 (default 0.85)")
    a.add_argument("--bg", help="black, white, soft or #hex")
    a.add_argument("--duo", nargs=2, metavar=("DARK", "LIGHT"), help="two hex colors")
    a.add_argument("--grad", nargs="+", metavar="HEX", help="screenprint: gradient map colours, dark to light")
    args = vars(a.parse_args())
    if args["grad"] is not None and len(args["grad"]) < 2:
        a.error("--grad needs at least two colours")
    path, out, preset = args.pop("image"), args.pop("out"), args.pop("preset")
    os.makedirs(out, exist_ok=True)
    base = os.path.splitext(os.path.basename(path))[0]
    overrides = {k: v for k, v in args.items() if v is not None}
    if path.lower().endswith(VIDEO_EXT):
        names = list(PRESETS) if preset == "all" else [preset or "led"]
        for n in names:
            cfg = {**PRESETS[n], **overrides}
            dest = os.path.join(out, f"{base}_{n}.mp4")
            count = process_video(path, cfg, dest, max_width=overrides.get("width") or 1080)
            print(f"{dest} ({count} frames)")
        return
    src = Image.open(path)
    names = list(PRESETS) if (preset or "all") == "all" else [preset]
    for n in names:
        res = apply(src, **{**PRESETS[n], **overrides})
        dest = os.path.join(out, f"{base}_{n}.jpg")
        res.save(dest, quality=92)
        print(dest)


if __name__ == "__main__":
    main()
