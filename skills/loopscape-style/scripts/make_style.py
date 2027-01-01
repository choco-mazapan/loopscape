#!/usr/bin/env python3
"""Turn a photo or a video into a Loopscape wallpaper style.

The picture gets a dotfx look (LED dots, halftone, dither, pixel art; dotfx.py next to this file, by Thibaud Francony,
MIT), is made into a 1920x1080 video that loops without a jump, and is saved in Loopscape's styles folder. Loopscape
lists it in the tray icon's style menu straight away. For a monitor larger than 1080p it also makes a copy in that
size (styles/1440p/NAME.mp4 or styles/2160p/NAME.mp4), which Loopscape plays on that monitor.

  python make_style.py photo.jpg --name harbour --preset led
  python make_style.py clip.mp4 --name waves --preset dither --preview waves.png   (one frame only, to check the look)

A photo gets slow motion so the wallpaper isn't a still: --motion drift (a slow circle, default), breathe (slow zoom
in and out), beam (a still camera with a lighthouse beam sweeping round, --beam X Y), clouds (a still camera with cloud
shadows crossing the land and the sun breaking through), fog (a still camera with fog banks drifting through the
trees), sunbeams (shafts of sunlight pulsing, with dust, --shaft X0 Y0 X1 Y1), sway (grass bending in the wind),
ripple (rings on a pond bending the view) or none. A video is cut to --seconds and its end is crossfaded into its start (--fade).
Needs Python 3, Pillow, NumPy and ffmpeg.
"""
import argparse, json, math, os, re, shutil, subprocess, sys, tempfile, time
from multiprocessing import Pool

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np
from PIL import Image, ImageFilter, ImageOps
import dotfx

W, H, FPS = 1920, 1080, 24   # W x H: the size being rendered (_init sets it in each worker); 1920x1080 by default
SIZES = (1080, 1440, 2160)   # the heights a style can come in (16:9); Loopscape plays the one that suits each monitor
VIDEO_EXT = (".mp4", ".mov", ".m4v", ".webm", ".mkv", ".avi", ".gif")
# Loopscape's own styles: a file with one of these names would be taken for the official video
BUILT_IN = {"spectrum", "halftone", "bluesky", "pixelclouds", "sunset", "riso", "dunes", "lake", "pastel", "crt", "shore",
            "nightclouds", "aurora", "nebula", "moon", "embers", "deepsea", "rain", "bounce", "loop", "gradient", "rotate",
            "hills", "city", "balloons", "rings", "eclipse", "pond", "radar", "street",
            "halftoneglow", "risowaves", "tealclouds", "spectrumglow"}
# Loopscape's own videos (wallpaper/styles/Render.cs) use a keyframe every 2 s. On halftone dots each keyframe shows as
# a pop (the whole pattern re-quantises at once), so these refresh the picture in a band that sweeps across it instead
# (intra refresh). The first frame is still a full keyframe, so the player can jump back to it at the end of each loop;
# loop_zones softens the one pop left there. Each finished sweep is marked as a point to start playing from, every 4 s
# (Loopscape's crossfade starts the old style there, Mpv.cs SwitchTo). x265 doesn't mark them, so the whole loop would
# be one stretch: HEVC keeps keyframes every 2 s, pops included.
ENCODERS = {
    "h264": ["-c:v", "libx264", "-preset", "medium", "-crf", "21", "-x264-params", f"keyint={FPS * 4}:intra-refresh=1"],
    "hevc": ["-c:v", "libx265", "-preset", "slow", "-crf", "23",
             "-x265-params", f"log-level=error:keyint={FPS * 2}:min-keyint={FPS * 2}", "-tag:v", "hvc1"],
}


def loop_zones(n):
    """x264 zones for a photo loop of n frames: quality rises gently over the last and first 4 seconds, so the full
    keyframe the loop restarts on differs less from the frame before it. Measured on postcard-fog: the jump at the
    loop point halves (1.34 -> 0.63, against 0.12 for an ordinary frame), with no new jumps, for 12% more file."""
    mults, step = (4.0, 3.2, 2.6, 2.1, 1.8, 1.55, 1.38, 1.25, 1.15, 1.08, 1.04, 1.01), FPS // 3
    if n < 4 * len(mults) * step:
        return ""
    z = []
    for k, m in enumerate(mults):
        z += [(k * step, k * step + step - 1, m), (n - (k + 1) * step, n - 1 - k * step, m)]
    return "zones=" + "/".join(f"{a},{b},b={m}" for a, b, m in sorted(z))


def encoder(fmt, n=None):
    """ffmpeg output options; n = frames in a photo loop (gets loop_zones)"""
    enc = list(ENCODERS[fmt])
    if fmt == "h264" and n:
        z = loop_zones(n)
        if z:
            enc[enc.index("-x264-params") + 1] += ":" + z
    return enc


def fail(msg):
    sys.exit("make_style: " + msg)


def monitor_heights():
    """How tall a 16:9 video must be to fill each monitor without being scaled up (Loopscape fills the monitor, so a
    wide one needs the width). Windows only; [] elsewhere or if it can't tell."""
    if sys.platform != "win32":
        return []
    try:
        import ctypes
        from ctypes import wintypes
        try:    # real pixels, not the ones scaled for display scaling
            ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
        except (AttributeError, OSError):
            pass
        out = []
        proc = ctypes.WINFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(wintypes.RECT),
                                  ctypes.c_void_p)

        def cb(m, dc, r, d):
            w, h = r.contents.right - r.contents.left, r.contents.bottom - r.contents.top
            out.append(math.ceil(max(h, w * 9 / 16)))
            return 1
        ctypes.windll.user32.EnumDisplayMonitors(None, None, proc(cb), None)
        return out
    except Exception:
        return []


def pick_sizes(given):
    """--sizes: 'auto' (1080 plus a size for each larger monitor on this PC) or a list like 1080,1440"""
    if given == "auto":
        need = monitor_heights()
        return sorted({1080} | {next((s for s in SIZES if s >= h), SIZES[-1]) for h in need})
    try:
        sizes = sorted({int(x.strip().rstrip("p")) for x in given.split(",") if x.strip()})
    except ValueError:
        sizes = []
    if not sizes or 1080 not in sizes or any(s not in SIZES for s in sizes):
        fail("--sizes: 1080 plus any of 1440 and 2160, e.g. 1080,1440 (or auto)")
    return sizes


def variant_path(styles_dir, name, h):
    """where the style's video in height h goes: the 1080p one is the style itself, others in a subfolder"""
    return os.path.join(styles_dir, name + ".mp4") if h == 1080 else os.path.join(styles_dir, f"{h}p", name + ".mp4")


def loopscape_dir():
    return os.path.join(os.path.expanduser("~"), "Loopscape")


def find_tool(name, given=None):
    if given:
        if not os.path.isfile(given):
            fail(f"can't find {given}")
        return given
    p = shutil.which(name)
    if p:
        return p
    # winget's ffmpeg (Gyan.FFmpeg) isn't always on PATH for programs started before it was installed
    root = os.path.join(os.environ.get("LOCALAPPDATA", ""), "Microsoft", "WinGet", "Packages")
    for dirpath, _, files in os.walk(root) if os.path.isdir(root) else []:
        if name + ".exe" in files:
            return os.path.join(dirpath, name + ".exe")
    fail(f"{name} not found. Install it (winget install Gyan.FFmpeg) or pass --ffmpeg C:\\path\\to\\ffmpeg.exe")


def check_name(name, styles_dir, force):
    if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,39}", name):
        fail("--name: use lowercase letters, digits and dashes, e.g. harbour-night")
    if re.fullmatch(r"con|prn|aux|nul|com[0-9]|lpt[0-9]", name):
        fail(f"--name: Windows doesn't allow '{name}' as a file name; pick another")
    taken = set(BUILT_IN)
    manifest = os.path.join(os.environ.get("LOCALAPPDATA", ""), "Programs", "Loopscape", "styles.json")
    try:
        with open(manifest, encoding="utf-8") as f:
            taken |= {s["name"] for s in json.load(f)["styles"] if "name" in s}   # (not the "retired" entries)
    except (OSError, ValueError, KeyError):
        pass
    if name in taken:
        fail(f"'{name}' is one of Loopscape's own styles; pick another name")
    if os.path.exists(os.path.join(styles_dir, name + ".mp4")) and not force:
        fail(f"a style called '{name}' already exists; pick another name, or add --force to replace it")


# ---------- frames ----------
# Workers get the settings once (initializer); jobs are frame numbers (photo) or raw RGB frames (video).
G = {}


def _init(cfg, pad, src, beam=None, clouds=None, fog=None, size=(1920, 1080), extra=None):
    global W, H
    W, H = size     # workers start from a fresh import (Windows), so they get the size here
    G["cfg"], G["pad"], G["beam"], G["clouds"], G["fog"] = cfg, pad, beam, clouds, fog
    G["extra"] = extra          # (motion, options) for sunbeams, sway and ripple
    G["src"] = Image.open(src).convert("RGB") if src else None
    if G["src"] is not None:
        G["src"].load()
        if clouds is not None:
            G["cloud_prep"] = clouds_prepare(G["src"], pad, clouds)
        if fog is not None:
            G["fog_prep"] = fog_prepare(G["src"], pad, fog)
        if extra is not None:
            G["extra_prep"] = PREPARE[extra[0]](G["src"], pad, extra[1])


# ---------- cloud shadows and sun breaking through (--motion clouds) ----------
CLOUD_TILE = 256        # the cloud pattern repeats every CLOUD_TILE texels, so moving it one tile per loop is seamless
CLOUD_DOWN = 4          # clouds are soft: work out their light at 1/4 size, then scale up


def _tile_noise(seed, power=2.6):
    """smooth random pattern that wraps round at its edges (filtered noise via FFT), 0..1"""
    r = np.random.default_rng(seed)
    f = np.fft.fft2(r.standard_normal((CLOUD_TILE, CLOUD_TILE)))
    k = np.fft.fftfreq(CLOUD_TILE)
    kk = np.sqrt(k[:, None] ** 2 + k[None, :] ** 2)
    kk[0, 0] = 1
    n = np.real(np.fft.ifft2(f / kk ** (power / 2)))
    return ((n - n.min()) / (n.max() - n.min())).astype(np.float32)


CLOUD_DRIFT = 4         # the clouds drift 1/CLOUD_DRIFT of a tile per loop (slow) and still join up seamlessly


def _loop_spectrum(tex, speed=1):
    """For a slow drift that still loops: every horizontal wave of the pattern turns a whole number of times per
    loop, as close as it can to the slow drift's speed. Fine detail drifts at about that speed; the broadest shapes
    change outline slowly instead of sliding (suggested by ChatGPT gpt-6.2-astra)."""
    f = np.fft.rfft2(tex)
    f[:, -1] = 0                                            # the Nyquist column can't turn and stay real
    turns = np.rint(np.arange(f.shape[1]) * speed / CLOUD_DRIFT)   # --speed: that many times faster
    return f, turns


def _loop_tex(spec, phase):
    f, turns = spec
    return np.fft.irfft2(f * np.exp(2j * np.pi * (phase % 1.0) * turns),
                         s=(CLOUD_TILE, CLOUD_TILE)).astype(np.float32)


def _sample(tex, u, v):
    """bilinear lookup in a wrapping texture"""
    u0, v0 = np.floor(u).astype(np.int64), np.floor(v).astype(np.int64)
    fu, fv = u - u0, v - v0
    t = CLOUD_TILE
    u0, v0, u1, v1 = u0 % t, v0 % t, (u0 + 1) % t, (v0 + 1) % t
    return ((tex[v0, u0] * (1 - fu) + tex[v0, u1] * fu) * (1 - fv) +
            (tex[v1, u0] * (1 - fu) + tex[v1, u1] * fu) * fv)


def _k():
    """how much larger than 1080p the frames being rendered are: sizes in pixels are multiplied by this"""
    return H / 1080


def _smooth(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def _blur(a, sigma):
    """gaussian blur of a 2-D float array (edges extended)"""
    r = max(1, int(3 * sigma))
    k = np.exp(-np.arange(-r, r + 1) ** 2 / (2 * sigma * sigma)).astype(np.float32)
    k /= k.sum()
    a = np.pad(a, r, mode="edge")
    a = np.apply_along_axis(lambda v: np.convolve(v, k, "valid"), 1, a)
    return np.apply_along_axis(lambda v: np.convolve(v, k, "valid"), 0, a)


def clouds_prepare(src, pad, opt):
    """once per worker: the photo as floats, where the land is (darker than the sky, found automatically), and the
    cloud pattern with the sampling positions for land (stretched flat, as seen at a low angle) and sky"""
    pw, ph = pad
    img = np.asarray(src.resize((pw, ph), Image.BICUBIC), np.float32) / 255
    lum = np.asarray(src.resize((pw, ph), Image.BICUBIC).convert("L").filter(ImageFilter.GaussianBlur(6 * _k())),
                     np.float32) / 255
    # Otsu: the brightness that best splits the picture into two groups (sky and land)
    hist = np.histogram(lum, 256, (0, 1))[0].astype(np.float64)
    w0 = np.cumsum(hist)
    m = np.cumsum(hist * np.arange(256))
    with np.errstate(divide="ignore", invalid="ignore"):
        between = (m[-1] * w0 / w0[-1] - m) ** 2 / (w0 * (w0[-1] - w0))
    between = np.nan_to_num(between[:-1], nan=-1.0, posinf=-1.0)
    if between.max() <= 0:          # one flat brightness: no sky to tell apart, so it's all land
        land = np.ones_like(lum)
    else:
        thr = (np.argmax(between) + 0.5) / 256
        land = 1 - _smooth(thr - 0.04, thr + 0.04, lum)
    sw, sh = pw // CLOUD_DOWN + 1, ph // CLOUD_DOWN + 1
    xs = np.arange(sw, dtype=np.float32)[None, :] * CLOUD_DOWN
    ys = np.arange(sh, dtype=np.float32)[:, None] * CLOUD_DOWN
    # The shadows fall on a ground plane seen in perspective: big and quick near the bottom of the screen, small and
    # slow towards the horizon, so the clouds read as high up rather than as fog on the ground. The horizon is put at
    # the top of the skyline, so slopes and cliffs count as ground too (land above the horizon would get stripes).
    rows = np.where((land > 0.5).any(axis=0), (land > 0.5).argmax(axis=0), ph)
    yh = float(np.percentile(rows, 5)) if (rows < ph).any() else 0.4 * ph
    d = np.maximum(ys - yh, 0.04 * H)                       # rows below the horizon (land above it counts as far)
    d_b = max(ph - yh, 0.04 * H)
    rate = CLOUD_TILE / (1.25 * W) * opt["scale"]           # at the bottom, one tile is 1.25 screens wide
    z_b = 60.0 * opt["scale"]                               # ground depth (texels) at the bottom of the screen
    z = z_b * d_b / d                                       # depth grows towards the horizon
    gu = (xs - pw / 2) * z * rate / z_b
    fade = np.exp(-(z - z_b) / (25 * z_b))                  # the farthest shadows fade a little (haze)
    sscale = CLOUD_TILE / (1.3 * W) * opt["scale"]
    return dict(img=img, land=land[..., None], tex=_loop_spectrum(_tile_noise(11, power=3.4), opt["speed"]),
                sky_tex=_loop_spectrum(_tile_noise(7), opt["speed"]),
                gu=gu, gv=z + 0 * xs, fade=fade + 0 * xs,
                su=xs * sscale * 0.5 + 0 * ys, sv=ys * sscale * 0.7 + 0 * xs + 97)   # sky: big, soft gaps


def clouds_frame(phase):
    p, o = G["cloud_prep"], G["clouds"]
    pw, ph = G["pad"]
    small = (pw // CLOUD_DOWN + 1, ph // CLOUD_DOWN + 1)

    def up(a):
        im = Image.fromarray(a.astype(np.float32), "F").resize((small[0] * CLOUD_DOWN, small[1] * CLOUD_DOWN),
                                                              Image.BICUBIC)
        return np.asarray(im, np.float32)[:ph, :pw, None]

    # land: soft shadows where clouds pass overhead
    # big simple cloud shapes, soft-edged like shadows of high clouds; mostly sun, some shade
    cover = _smooth(0.38, 0.65, _sample(_loop_tex(p["tex"], phase), p["gu"], p["gv"])) * p["fade"]
    shadow = up(_blur(cover, 3.0 * _k())) * p["land"] * (0.44 * o["shadows"])
    # sky: a broad sun glow that shows through the gaps between clouds drifting past it
    bx, by = o["sun"]
    lx, ly = ((pw - W) // 2 + bx * W) / CLOUD_DOWN, ((ph - H) // 2 + by * H) / CLOUD_DOWN
    yy, xx = np.mgrid[0:small[1], 0:small[0]].astype(np.float32)
    r2 = ((xx - lx) ** 2 + (yy - ly) ** 2) * CLOUD_DOWN ** 2
    glow = np.exp(-r2 / (2 * (0.22 * W) ** 2))
    gaps = 1 - _smooth(0.30, 0.75, _sample(_loop_tex(p["sky_tex"], phase), p["su"], p["sv"]))
    light = up(glow * gaps) * (1 - p["land"]) * (0.4 * o["sun_strength"])
    tint = np.array([1.0, 0.93, 0.80], np.float32)
    img = p["img"] * (1 - np.clip(shadow, 0, 0.9))
    img = 1 - (1 - img) * (1 - np.clip(light, 0, 1) * tint)
    return styled(Image.fromarray((np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8)))


# ---------- fog drifting through the trees (--motion fog) ----------
def fog_prepare(src, pad, opt):
    """once per worker: the photo as floats, where fog can show (the hazy middle distance, not the dark trees in
    front or the white sky, which is fog already) and the fog pattern with its sampling positions"""
    pw, ph = pad
    img = np.asarray(src.resize((pw, ph), Image.BICUBIC), np.float32) / 255
    sharp = img @ np.array([0.299, 0.587, 0.114], np.float32)          # brightness, pixel by pixel
    # the same, blurred (in floats, at 1/4 size, so low-contrast photos get no steps)
    small_l = np.asarray(Image.fromarray(sharp, "F").resize((pw // 4, ph // 4), Image.BOX), np.float32)
    lum = np.asarray(Image.fromarray(_blur(small_l, 2.5 * _k()), "F").resize((pw, ph), Image.BICUBIC), np.float32)
    # Hazier means farther: the fog moves most in the hazy distance and little on the dark trees in front. Pure fog
    # is left alone by fog_frame itself (it only moves colors towards or away from the fog's own color).
    lo, hi = np.percentile(lum, 8), np.percentile(lum, 97)
    span = max(hi - lo, 1e-3)
    t = np.clip((lum - lo) / span, 0, 1)
    ts = np.clip((sharp - lo) / span, 0, 1)
    # the blurred map says how far away a place is; the sharp one keeps dark branches and trunks in front of pale
    # fog still, since the blur alone would let the fog wash over them
    # strongest on the mid-distance trees (where fog thickening or thinning changes the most); little on the dark
    # trees in front and on open fog or sky, which are already fog-colored (suggested by ChatGPT gpt-6.2-astra)
    where = _smooth(0.06, 0.30, ts) * _smooth(0.10, 0.35, t) * (1 - 0.85 * _smooth(0.75, 0.97, t))
    if hi - lo < 0.05:              # one flat brightness: no near and far to tell apart, so no fog to move
        where = np.zeros_like(lum)
    sw, sh = pw // CLOUD_DOWN + 1, ph // CLOUD_DOWN + 1
    xs = np.arange(sw, dtype=np.float32)[None, :] * CLOUD_DOWN
    ys = np.arange(sh, dtype=np.float32)[:, None] * CLOUD_DOWN
    s = CLOUD_TILE / (0.9 * W) * opt["scale"]       # banks a bit under a screen wide: their fronts show
    # banks of fog: long and low (squashed 3:1), so they read as lying in the valley rather than as cloud overhead
    # the fog's own color: the median of bright, smooth places (open fog, not sky seen through branches or the
    # bright edge of a trunk); failing that, the brightest single pixel
    haze = (t > 0.8) & (np.abs(sharp - lum) < 0.03)
    color = (np.median(img[haze], axis=0) if haze.sum() > 100
             else img.reshape(-1, 3)[np.argmax(sharp)])
    return dict(img=img, where=np.clip(where, 0, 1)[..., None], color=color.astype(np.float32),
                tex=_loop_spectrum(_tile_noise(23, power=3.0), opt["speed"]),
                wisp=_loop_spectrum(_tile_noise(5, power=2.4), opt["speed"]),
                u=xs * s + 0 * ys, v=ys * s * 3.0 + 0 * xs + 41,
                wu=xs * s * 2.3 + 0 * ys + 113, wv=ys * s * 6.0 + 0 * xs + 7)


def fog_frame(phase):
    p, o = G["fog_prep"], G["fog"]
    pw, ph = G["pad"]
    small = (pw // CLOUD_DOWN + 1, ph // CLOUD_DOWN + 1)
    # the big banks drift one way, finer wisps the other way at a different rate, so the fog changes shape as it
    # moves instead of sliding past like a picture (both still loop: each turns a whole number of times)
    bank = _sample(_loop_tex(p["tex"], phase), p["u"], p["v"])
    wisp = _sample(_loop_tex(p["wisp"], -phase), p["wu"], p["wv"])
    n = 0.75 * bank + 0.25 * wisp
    d = 2 * _smooth(0.32, 0.68, n) - 1                      # -1..1: thicker (+) or thinner (-) than usual
    im = Image.fromarray(d.astype(np.float32), "F").resize((small[0] * CLOUD_DOWN, small[1] * CLOUD_DOWN),
                                                           Image.BICUBIC)
    d = np.asarray(im, np.float32)[:ph, :pw, None] * p["where"] * o["strength"]
    fog = p["color"]
    img = p["img"]
    # thicker fog veils everything towards the fog's color; thinner fog shows what's behind it more clearly (further
    # from the fog's color). Either way a patch of pure fog stays as it is, so the fog never leaves holes in itself.
    thick = np.clip(d, 0, 1) * 0.7
    thin = np.clip(-d, 0, 1) * 0.8
    img = img + (fog - img) * thick
    # stretch away from the fog color only as far as every channel stays in 0..1, so detail and hue survive
    diff = img - fog
    with np.errstate(divide="ignore", invalid="ignore"):
        room = np.where(diff > 0, (1 - fog) / diff, np.where(diff < 0, -fog / diff, np.inf)).min(axis=-1)
    img = fog + diff * np.minimum(1 + thin[..., 0], np.maximum(room, 1))[..., None]
    return styled(Image.fromarray((np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8)))


# ---------- shared by sunbeams, sway and ripple (designed with ChatGPT gpt-6.2-astra) ----------
# Each frame is worked out from the photo alone (never from the frame before), and everything that changes goes round
# a whole number of times per loop (theta = 2 pi i / n), so the last frame leads into the first like any other.
def _screen_xy(fx, fy):
    """a point given as fractions of the visible screen, in padded-frame pixels (the same offset as styled()'s crop)"""
    pw, ph = G["pad"]
    return (pw - W) // 2 + fx * W, (ph - H) // 2 + fy * H


def _mesh_step():
    return max(6, int(round(10 * _k())))


def _warp(img, gx, gy, sx, sy, box=None):
    """Bends a Pillow image: the output pixel at grid point (gx[i], gy[j]) shows the photo at (sx[j, i], sy[j, i]),
    and the pixels between grid points follow bilinearly (Pillow's MESH transform, in C). gx and gy are the grid's
    columns and rows in output pixels; box = (x0, y0) of the grid's output region if it's a part of the image."""
    x0, y0 = box or (0, 0)
    sx = np.clip(sx, 0, img.size[0])       # never fetch from outside the photo (that would be black); these are
    sy = np.clip(sy, 0, img.size[1])       # pixel-edge coordinates, so the photo spans 0..width and 0..height
    bx0, bx1 = (gx[:-1] - x0).astype(int), (gx[1:] - x0).astype(int)
    by0, by1 = (gy[:-1] - y0).astype(int), (gy[1:] - y0).astype(int)
    boxes = np.stack(np.broadcast_arrays(bx0[None, :], by0[:, None], bx1[None, :], by1[:, None]), -1)
    quads = np.stack([sx[:-1, :-1], sy[:-1, :-1], sx[1:, :-1], sy[1:, :-1],
                      sx[1:, 1:], sy[1:, 1:], sx[:-1, 1:], sy[:-1, 1:]], -1)
    data = list(zip(map(tuple, boxes.reshape(-1, 4).tolist()), map(tuple, quads.reshape(-1, 8).tolist())))
    return img.transform((int(gx[-1] - x0), int(gy[-1] - y0)), Image.Transform.MESH, data, Image.Resampling.BILINEAR)


def _grid(x0, y0, x1, y1):
    """grid points every _mesh_step() pixels from (x0, y0), ending exactly at (x1, y1)"""
    s = _mesh_step()
    gx = np.append(np.arange(x0, x1 - s / 2, s), x1).astype(np.float64)
    gy = np.append(np.arange(y0, y1 - s / 2, s), y1).astype(np.float64)
    return gx, gy


def _to_u8(img):
    return Image.fromarray((np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8))


# ---------- sunlight shafts through a window, with dust (--motion sunbeams) ----------
def sunbeams_prepare(src, pad, opt):
    """once per worker: where each shaft of light is (a soft band from the window to where it lands, widening as it
    goes), how much of it is lit (the bright pixels in it: dark things standing in the shaft don't pulse), and the
    dust motes' paths"""
    pw, ph = pad
    img = np.asarray(src.resize((pw, ph), Image.BICUBIC), np.float32) / 255
    q = 4
    sw, sh = pw // q + 1, ph // q + 1
    yy, xx = np.mgrid[0:sh, 0:sw].astype(np.float32) * q
    band = np.zeros((sh, sw), np.float32)
    acrosses, weights = [], []     # each shaft's own across-coordinate (1080p pixels) and soft mask, for the rays
    for x0, y0, x1, y1 in opt["shafts"]:
        ax, ay = _screen_xy(x0, y0)
        bx, by = _screen_xy(x1, y1)
        length = math.hypot(bx - ax, by - ay)
        ux, uy = (bx - ax) / length, (by - ay) / length
        s = ((xx - ax) * ux + (yy - ay) * uy) / length               # 0 at the window, 1 where it lands
        t = (xx - ax) * -uy + (yy - ay) * ux                         # across the shaft, in pixels
        half = opt["width"] * W / 2 * (0.6 + 0.4 * np.clip(s, 0, 1))  # wider as it goes
        across = 1 - _smooth(0.55, 1.0, np.abs(t) / half)
        along = _smooth(-0.02, 0.06, s) * (1 - _smooth(1.0, 1.12, s))   # past the end: the patch on the floor
        here = across * along
        acrosses.append(t / _k())
        weights.append(here)
        band = np.maximum(band, here)
    def up(a, how=Image.BICUBIC):
        return np.asarray(Image.fromarray(a.astype(np.float32), "F").resize((sw * q, sh * q), how), np.float32)[:ph, :pw]
    band = up(band)
    # where shafts overlap, each keeps its own rays and they're mixed by how much of each shaft is there (mixing the
    # coordinates themselves would leave a crease)
    total = np.maximum(sum(weights), 1e-6)
    shares = [up(w / total, Image.BILINEAR) for w in weights]
    acrosses = [up(a, Image.BILINEAR) for a in acrosses]
    lum = _blur(img @ np.array([0.299, 0.587, 0.114], np.float32), 4 * _k())
    lo, hi = np.percentile(lum[band > 0.5], (20, 90)) if (band > 0.5).sum() > 100 else (0.3, 0.8)
    lit = band * _smooth(lo, max(hi, lo + 0.05), lum)
    # where dust starts: in the light, but not its brightest middle, which is already as bright as it goes (a speck
    # there wouldn't show)
    inside = band > 0.3
    soft = inside & (lum < np.percentile(lum[inside], 60)) if inside.sum() > 100 else inside
    ys, xs = np.nonzero(soft if soft.any() else inside)
    ya, xa = np.nonzero(band > 0.002)           # all of the light, so it never stops at a straight edge
    m = int(30 * _k())                          # room for the glow (dust is drawn only where the light is)
    box = ((max(0, xa.min() - m), max(0, ya.min() - m), min(pw, xa.max() + 1 + m), min(ph, ya.max() + 1 + m))
           if len(xa) else (0, 0, 1, 1))
    # dust: motes scattered in the lit shafts, each sinking slowly through the light along its own slanted path
    # (fading in at the top of it and out at the bottom, so it can start again), turning round a small loop as it goes
    rng = np.random.default_rng(3)
    motes = []
    if len(xs):
        for j in rng.choice(len(xs), size=min(opt["dust"], len(xs)), replace=False):
            motes.append((float(xs[j]), float(ys[j]), float(rng.uniform(0, 2 * math.pi)),
                          int(rng.integers(1, 3)), float(rng.uniform(0.6, 1.0)),
                          int(rng.integers(1, 3)) * opt["speed"],           # trips down its path per loop
                          float(rng.uniform(70, 150)), float(rng.uniform(-0.5, 0.5)),   # path length (1080p px), slant
                          float(rng.random())))                             # where on its path it starts
    x0, y0, x1, y1 = box
    return dict(img=img, lit=lit.astype(np.float32), band=band.astype(np.float32), box=box, motes=motes,
                rays=[((a[y0:y1, x0:x1] * (2 * math.pi)).astype(np.float32), w[y0:y1, x0:x1].copy())
                      for a, w in zip(acrosses, shares)])


def sunbeams_frame(i, n):
    p, o = G["extra_prep"], G["extra"][1]
    th = 2 * math.pi * i / n
    sp = o["speed"]
    # thin cloud passing the sun: the shafts fade a little and come back, never quite gone
    pulse = 0.62 * math.cos(sp * th) + 0.38 * math.cos(2 * sp * th + 0.8)      # about -1..1
    x0, y0, x1, y1 = p["box"]
    img = p["img"].copy()
    part = img[y0:y1, x0:x1]
    # rays: a broad brighter ribbon along each shaft (light through dusty air) drifting slowly sideways, with weaker
    # ones going the other way so it shimmers rather than slides past like stripes; several dots wide, so the print
    # shows them (sizes and weights suggested by ChatGPT gpt-6.2-astra)
    rays = 0
    for k_, (a, share) in enumerate(p["rays"]):
        ph_ = 1.7 * k_                                      # each shaft its own pattern
        rays = rays + share * (0.60 * np.sin(a / 90 + 2 * sp * th + ph_) + 0.30 * np.sin(a / 58 - sp * th + 1.0 + ph_)
                               + 0.10 * np.sin(a / 38 + 3 * sp * th + 2.0 + ph_))
    g = np.clip(p["lit"][y0:y1, x0:x1] * (o["strength"] * (0.26 * pulse + 0.42 * rays)), -0.9, 0.9)
    tint = np.array([1.0, 0.95, 0.84], np.float32)
    part = part + (1 - part) * np.clip(g, 0, None)[..., None] * tint           # brighter: screened, so no clipping
    part = part * (1 + np.clip(g, None, 0))[..., None]                         # dimmer
    # dust: soft specks sinking through the light and turning round small loops, glinting as they turn, brighter
    # while the sun is stronger; about as big as a dot, so the dots show them
    k = _k()
    sig = max(3.2 * k, 0.42 * G["cfg"].get("cell", 8))     # (the cell is already in this size's pixels)
    r = int(3 * sig) + 1
    light = np.zeros(part.shape[:2], np.float32)
    for mx, my, ph, m, b, trips, run, slant, start in p["motes"]:
        f = (start + trips * i / n) % 1                                   # how far down its path
        fade = math.sin(math.pi * f) ** 2              # gone, and still, at the moment it starts again
        cx = mx + k * (16 * math.sin(sp * th + ph) + 4 * math.sin(2 * sp * th - ph) + slant * run * (f - 0.5)) - x0
        cy = my + k * (9 * math.cos(sp * th + ph) + run * (f - 0.5)) - y0
        ix, iy = int(cx), int(cy)
        ya, yb, xa, xb = max(iy - r, 0), min(iy + r + 1, light.shape[0]), max(ix - r, 0), min(ix + r + 1, light.shape[1])
        if ya >= yb or xa >= xb:
            continue
        yv = np.arange(ya, yb, dtype=np.float32)[:, None] - cy
        xv = np.arange(xa, xb, dtype=np.float32)[None, :] - cx
        glint = b * fade * (0.55 + 0.45 * math.cos(m * sp * th + 2 * ph))
        light[ya:yb, xa:xb] += glint * np.exp(-(xv * xv + yv * yv) / (2 * sig * sig))
    light *= 0.6 * o["strength"] * (0.7 + 0.3 * pulse) * np.clip(p["band"][y0:y1, x0:x1] * 2, 0, 1)
    part = 1 - (1 - part) * (1 - np.clip(light, 0, 1)[..., None] * tint)
    img[y0:y1, x0:x1] = part
    return styled(_to_u8(img))


# ---------- tall grass swaying in the wind (--motion sway) ----------
def sway_prepare(src, pad, opt):
    """once per worker: the photo, how far up each row is (stems are rooted at --sway-root and bend more towards
    their tips), and, above the horizon, the sky without the stalks (so a stalk can move off the sky behind it)"""
    pw, ph = pad
    img = np.asarray(src.resize((pw, ph), Image.BICUBIC), np.float32) / 255
    lum = img @ np.array([0.299, 0.587, 0.114], np.float32)
    k = _k()
    # the sky behind the stalks: they're darker than it, so the brightest nearby pixel is sky; then smoothed
    q = 4
    small = src.resize((pw, ph), Image.BICUBIC).resize((pw // q, ph // q), Image.BOX)
    size = 2 * int(round(9 * k)) + 1
    sky = small.filter(ImageFilter.MaxFilter(size)).filter(ImageFilter.GaussianBlur(5 * k))
    sky = np.asarray(sky.resize((pw, ph), Image.BICUBIC), np.float32) / 255
    sky_l = sky @ np.array([0.299, 0.587, 0.114], np.float32)
    stalk = _smooth(0.06, 0.28, (sky_l - lum) / np.maximum(sky_l, 0.05)).astype(np.float32)
    _, hy = _screen_xy(0, opt["horizon"])
    _, ry = _screen_xy(0, opt["root"])
    rows = np.arange(ph, dtype=np.float32)[:, None]
    above = (1 - _smooth(hy - 0.02 * H, hy + 0.01 * H, rows)).astype(np.float32)   # 1 in the sky
    gx, gy = _grid(0, 0, pw, ph)
    # 0 at the roots, 1 from the horizon up (where the tips are against the sky): the full --sway-px where it shows
    height = np.clip((ry - gy) / max(ry - hy, 0.10 * H), 0, 1)[:, None] ** 1.4
    X, Y = gx[None, :] / k, gy[:, None] / k                                       # 1080p-sized coordinates
    lam = opt["wavelength"]
    a0 = 2 * math.pi * (X + 0.32 * Y) / lam
    b0 = 2 * math.pi * (X - 0.18 * Y) / (0.62 * lam) + 1.1
    wide = Image.fromarray((stalk * 255).astype(np.uint8)).filter(ImageFilter.MaxFilter(2 * int(round(2 * k)) + 1))
    wide = np.asarray(wide.filter(ImageFilter.GaussianBlur(1.5 * k)), np.float32)[..., None] / 255
    wide = np.maximum(wide, stalk[..., None])
    back = img * (1 - wide) + sky * wide        # the photo with the stalks taken out (a little wider than they are)
    edge = 1.5 * k * opt["px"] + 2
    sides = _smooth(0, edge, np.minimum(gx, pw - gx))[None, :]      # fades out the sway at the left and right edges
    return dict(src=_to_u8(img), stalk=Image.fromarray(stalk, "F"), back=back, above=above[..., None],
                gx=gx, gy=gy, amp=k * opt["px"] * height * sides, a0=a0, b0=b0)


def sway_frame(i, n):
    p = G["extra_prep"]
    th = 2 * math.pi * i / n
    # two broad gusts travelling with the wind; a stem's lean grows towards its tip
    sp = G["extra"][1]["speed"]
    dx = p["amp"] * (0.78 * np.sin(p["a0"] - sp * th) + 0.22 * np.sin(p["b0"] - 2 * sp * th))
    sx = p["gx"][None, :] - dx                      # each pixel shows the photo from upwind of it
    sy = np.broadcast_to(p["gy"][:, None], sx.shape)
    moved = np.asarray(_warp(p["src"], p["gx"], p["gy"], sx, sy), np.float32)[:G["pad"][1], :G["pad"][0]] / 255
    a = np.asarray(_warp(p["stalk"], p["gx"], p["gy"], sx, sy), np.float32)[:G["pad"][1], :G["pad"][0], None]
    # in the sky, the moved stalks go over the sky behind where they were; below the horizon everything sways
    sky = p["back"] * (1 - a) + moved * a
    img = sky * p["above"] + moved * (1 - p["above"])
    return styled(_to_u8(img))


# ---------- ripples bending the view into a pond (--motion ripple) ----------
def ripple_prepare(src, pad, opt):
    """once per worker: the photo, and where the rings spread (a soft ellipse, faded at its middle and its edge, so
    neither shows)"""
    pw, ph = pad
    k = _k()
    cx, cy = _screen_xy(*opt["center"])
    R = opt["radius"] * W
    q = 0.72                                        # seen at a slant: rings are wider than they are tall
    x0, y0 = max(0, int(cx - R) - 2), max(0, int(cy - q * R) - 2)
    x1, y1 = min(pw, int(cx + R) + 3), min(ph, int(cy + q * R) + 3)
    gx, gy = _grid(x0, y0, x1, y1)
    u = gx[None, :] - cx
    v = (gy[:, None] - cy) / q
    rho = np.hypot(u, v)
    e = rho / R
    env = _smooth(0, 0.14, e) * (1 - _smooth(0.55, 1, e))
    # fade to nothing towards the edges of the picture, so no pixel is fetched from outside it
    edge = max(4 * opt["px"], 2) * k
    env *= _smooth(0, edge, np.minimum(gx[None, :], pw - gx[None, :])) * _smooth(0, edge, np.minimum(gy[:, None], ph - gy[:, None]))
    lam = opt["wavelength"] * k
    rr = np.maximum(rho, 1)
    return dict(img=src.resize((pw, ph), Image.BICUBIC), gx=gx, gy=gy, box=(x0, y0),
                ux=u / rr, uy=q * v / rr, amp=k * opt["px"] * env, r1=2 * math.pi * rho / lam,
                r2=2 * math.pi * rho / (1.6 * lam), env=env, shine=min(opt["px"] / 7, 1))


def ripple_frame(i, n):
    p = G["extra_prep"]
    th = 2 * math.pi * i / n
    sp = G["extra"][1]["speed"]
    wave = 0.80 * np.sin(p["r1"] - 2 * sp * th) + 0.20 * np.sin(p["r2"] - sp * th + 0.9)   # rings spreading outwards
    d = p["amp"] * wave
    sx = p["gx"][None, :] + d * p["ux"]
    sy = p["gy"][:, None] + d * p["uy"]
    img = p["img"].copy()
    part = _warp(p["img"], p["gx"], p["gy"], sx, sy, box=p["box"])
    # each ring catches the light on one side and is in shade on the other, so the rings show on smooth water too,
    # where bending the view changes nothing (suggested by ChatGPT gpt-6.2-astra)
    g = 0.14 * p["shine"] * p["env"] * np.cos(p["r1"] - 2 * sp * th) * (0.65 + 0.35 * p["ux"])
    # from the grid to each pixel's centre, along the same grid lines as the warp, so they line up exactly
    x0, y0 = p["box"]
    px = x0 + 0.5 + np.arange(part.size[0])
    py = y0 + 0.5 + np.arange(part.size[1])
    g = np.stack([np.interp(px, p["gx"], row) for row in g])
    g = np.stack([np.interp(py, p["gy"], col) for col in g.T], 1).astype(np.float32)[..., None]
    a = np.asarray(part, np.float32) / 255
    a = np.where(g > 0, 1 - (1 - a) * (1 - g), a * (1 + g))
    img.paste(_to_u8(a), p["box"])
    return styled(img)


# ---------- falling code that traces the photo (--motion coderain, with an ascii preset) ----------
RAIN_PALETTE = ((0.0, "#05090A"), (0.15, "#193830"), (0.5, "#44846B"), (0.8, "#82C6A0"), (1.0, "#CBE8CC"))


def _oklab(rgb):
    lin = np.where(rgb <= 0.04045, rgb / 12.92, ((rgb + 0.055) / 1.055) ** 2.4)
    m1 = np.array([[0.4122214708, 0.5363325363, 0.0514459929], [0.2119034982, 0.6806995451, 0.1073969566],
                   [0.0883024619, 0.2817188376, 0.6299787005]], np.float32)
    m2 = np.array([[0.2104542553, 0.7936177850, -0.0040720468], [1.9779984951, -2.4285922050, 0.4505937099],
                   [0.0259040371, 0.7827717662, -0.8086757660]], np.float32)
    return np.cbrt(lin @ m1.T) @ m2.T


def _from_oklab(lab):
    m2i = np.array([[1, 0.3963377774, 0.2158037573], [1, -0.1055613458, -0.0638541728],
                    [1, -0.0894841775, -1.2914855480]], np.float32)
    m1i = np.array([[4.0767416621, -3.3077115913, 0.2309699292], [-1.2684380046, 2.6097574011, -0.3413193965],
                    [-0.0041960863, -0.7034186147, 1.7076147010]], np.float32)
    lin = np.clip((lab @ m2i.T) ** 3 @ m1i.T, 0, 1)
    return np.where(lin <= 0.0031308, lin * 12.92, 1.055 * lin ** (1 / 2.4) - 0.055)


def rain_prepare(src, pad, opt):
    """Fixed per loop: each cell's character (picked by the photo's brightness there, so the picture holds still while
    the rain lights it), each cell's dim always-on level, and the streams: per column 0-2, each one lap of its own track
    (screen rows + its tail + a gap) per loop, so the loop has no jump."""
    pw, ph = pad
    cfg, k = G["cfg"], _k()
    cw, ch = cfg["cell"], cfg["cell_h"]
    gw, gh = pw // cw, ph // ch
    rgb = np.asarray(src.resize((pw, ph), Image.BICUBIC), np.float32) / 255
    lin = np.where(rgb <= 0.04045, rgb / 12.92, ((rgb + 0.055) / 1.055) ** 2.4) @ np.array([.2126, .7152, .0722],
                                                                                            np.float32)
    lin = _blur(lin, 2 * k)
    y = lin.reshape(gh, ch, gw, cw).mean((1, 3))
    lo, hi = np.percentile(y, 2), np.percentile(y, 99.5)
    p = np.clip((y - lo) / max(hi - lo, 1e-6), 0, 1) ** 0.7
    font, scale = cfg.get("font", "jetbrains"), cfg.get("glyph_scale", 0.85)
    masks, cover, _ = dotfx.glyph_atlas(cw, ch, font, scale, cfg.get("ramp", "calm"))
    K = len(masks)
    j = 1 + np.round((K - 2) * p ** 0.8).astype(int)                # dots in the dark sky, dense letters on lights
    # where a stream passes, a cell shows a real letter even over dark sky: one fixed letter per cell, from the
    # denser part of the wider ramp, unless the photo already gives a denser one
    more, more_cover, _ = dotfx.glyph_atlas(cw, ch, font, scale, "detailed")
    pool = np.flatnonzero(more_cover >= 0.35 * more_cover.max())
    code = pool[np.random.default_rng([opt["seed"], 99]).integers(0, len(pool), size=(gh, gw))]
    code_masks = np.where((cover[j] > more_cover[code])[..., None, None], masks[j], more[code])

    def picture(m):
        return m.transpose(0, 2, 1, 3).reshape(gh * ch, gw * cw)[..., None].astype(np.float32)
    streams = []                                                      # (column, track length, phase, tail, strength)
    for c in range(gw):
        r = np.random.default_rng([opt["seed"], c])
        count = r.choice(3, p=(0.15, 0.65, 0.20))
        first = r.random()
        for s in range(count):
            tail = int(r.integers(7, 17))
            track = gh + tail + int(r.integers(5, 31))
            phase = first if s == 0 else (first + r.uniform(0.4, 0.6)) % 1
            streams.append((c, track, phase, tail, r.uniform(0.7, 1.0)))
    stops = opt["palette"]
    lab = _oklab(np.array([dotfx.hex_rgb(c) for _, c in stops], np.float32))
    t = np.linspace(0, 1, 256)
    lut = _from_oklab(np.stack([np.interp(t, [s for s, _ in stops], lab[:, q]) for q in range(3)], -1))
    # the same choices as indexes into one atlas (the calm set, then the wider set), for the live renderer's export
    atlas = np.concatenate([masks, more]).astype(np.float32)
    code_idx = np.where(cover[j] > more_cover[code], j, K + code)
    return dict(cw=cw, ch=ch, gw=gw, gh=gh, p=p, alpha=picture(masks[j]), code_alpha=picture(code_masks),
                streams=np.array(streams, np.float64).reshape(-1, 5), lut=lut.astype(np.float32),
                bg=lut[0].astype(np.float32), laps=opt["laps"], strength=opt["strength"],
                atlas=atlas, photo_idx=j.astype(np.uint8), code_idx=code_idx.astype(np.uint8))


def rain_frame(i, n):
    R = G["extra_prep"]
    gw, gh, p, st = R["gw"], R["gh"], R["p"], R["streams"]
    rows = np.arange(gh)[None, :]
    col, track, phase, tail, amp = (st[:, q] for q in range(5))
    track_i = track.astype(np.int64)
    h = track * ((phase + R["laps"] * i / n) % 1)                    # head row, continuous: the light glides between rows
    k0, f = np.floor(h).astype(np.int64), (h - np.floor(h))[:, None]

    def T(d):
        return np.maximum(0, 1 - d / tail[:, None]) ** 2 * (d < tail[:, None])

    d0 = (k0[:, None] - rows) % track_i[:, None]
    d1 = (k0[:, None] + 1 - rows) % track_i[:, None]
    s = amp[:, None] * ((1 - f) * T(d0) + f * T(d1))                  # streams x rows
    head = amp[:, None] * ((1 - f) * (d0 == 0) + f * (d1 == 0))       # the leading cell, gliding to the next
    dark, unlit = np.ones((gw, gh)), np.ones((gw, gh))
    c = col.astype(np.int64)
    np.multiply.at(dark, c, 1 - s)                                    # several streams in a column add like light
    np.multiply.at(unlit, c, 1 - head)
    r = np.clip((1 - dark.T) * R["strength"], 0, 1)                   # rows x columns
    hd = np.clip((1 - unlit.T) * R["strength"], 0, 1)
    floor = 0.06 + 0.62 * p                                           # the picture, always faintly lit
    b = floor + (1 - floor) * r ** 1.3 * (0.75 + 0.25 * p)
    b = b + (1 - b) * 0.85 * hd                                       # the head glows almost white-green
    cell = R["lut"][np.clip(b * 255 + 0.5, 0, 255).astype(np.uint8)]
    ink = np.repeat(np.repeat(cell, R["ch"], 0), R["cw"], 1)
    # the stream's letter fades in over the photo's letter as the light arrives (fully there from r = 0.35)
    w = np.repeat(np.repeat(np.clip(r / 0.35, 0, 1)[..., None], R["ch"], 0), R["cw"], 1).astype(np.float32)
    alpha = R["alpha"] + (R["code_alpha"] - R["alpha"]) * w
    out = R["bg"] + (ink - R["bg"]) * alpha
    pw, ph = G["pad"]
    x, y = (pw - W) // 2, (ph - H) // 2
    img = (out[y:y + H, x:x + W] * 255 + 0.5).astype(np.uint8)
    return np.ascontiguousarray(img).tobytes()


PREPARE = {"sunbeams": sunbeams_prepare, "sway": sway_prepare, "ripple": ripple_prepare, "coderain": rain_prepare}
FRAME = {"sunbeams": sunbeams_frame, "sway": sway_frame, "ripple": ripple_frame, "coderain": rain_frame}


def styled(frame):
    """dotfx on a padded frame (a whole number of dot cells), cropped to the screen"""
    pw, ph = G["pad"]
    out = dotfx.apply(frame, **G["cfg"])
    x, y = (pw - W) // 2, (ph - H) // 2
    return out.crop((x, y, x + W, y + H)).tobytes()


def beam_light(pw, ph, phase, bx, by, turns, strength):
    """Light from a lighthouse lamp at screen fraction (bx, by): two opposite beams turning about a vertical axis,
    `turns` times per loop (phase 0..1), seen from the side. A beam pointing sideways is long and thin, one turned
    towards the viewer is short and wide and the lamp flares; one turned away fades. Returns 0..1 light per pixel."""
    lx, ly = (pw - W) // 2 + bx * W, (ph - H) // 2 + by * H      # same offset as the crop in styled()
    x = np.arange(pw, dtype=np.float32) - lx
    y = (np.arange(ph, dtype=np.float32) - ly)[:, None]
    light = np.zeros((ph, pw), np.float32)
    for k in (0, 1):
        a = 2 * math.pi * (turns * phase + 0.5 * k)
        s, c = math.sin(a), math.cos(a)
        along = x * (1 if s >= 0 else -1)                       # distance out along the beam's side
        side = max(abs(s), 0.12)
        halfw = 7 * _k() + np.maximum(along, 0) * 0.11 / side           # a cone; foreshortened beams look wider
        length = 0.15 * W + 1.6 * W * abs(s)
        towards = 0.35 + 0.65 * max(c, 0) ** 0.7 if c >= 0 else 0.35 * (1 + c)
        # facing the viewer (or straight away) the beam has no side to be drawn on: it fades out and the lamp's
        # flare takes over, so it never jumps from one side of the lamp to the other
        towards *= min(1.0, abs(s) / 0.35) ** 1.5
        b = np.exp(-(y / halfw) ** 2) * np.exp(-np.maximum(along, 0) / length) * (along > 0)
        light += towards * b
    r2 = x * x + y * y
    flare = 0.25 + 0.75 * max(math.cos(2 * math.pi * turns * phase), math.cos(2 * math.pi * (turns * phase + 0.5))) ** 8
    k = _k()
    light += flare * np.exp(-r2 / (2 * (45.0 * k) ** 2)) + 0.25 * np.exp(-r2 / (2 * (220.0 * k) ** 2)) * flare
    return np.clip(light * strength, 0, 1)


def photo_frame(job):
    i, n, motion = job
    src, (pw, ph) = G["src"], G["pad"]
    a = 2 * math.pi * i / n
    if motion in FRAME:         # the camera stays still: sunbeams pulse, grass sways, or ripples bend a pond
        return FRAME[motion](i, n)
    if motion == "fog":          # the camera stays still; fog banks drift and thin out through the trees
        return fog_frame(i / n)
    if motion == "clouds":       # the camera stays still; cloud shadows cross the land, the sun breaks through
        return clouds_frame(i / n)
    if motion == "beam":         # the camera stays still; a lighthouse beam sweeps round
        bx, by, turns, strength = G["beam"]
        img = np.asarray(src.resize((pw, ph), Image.BICUBIC), np.float32) / 255
        light = beam_light(pw, ph, i / n, bx, by, turns, strength)[..., None]
        tint = np.array([1.0, 0.94, 0.82], np.float32)           # warm lamp light, screened onto the photo
        img = 1 - (1 - img) * (1 - light * tint)
        return styled(Image.fromarray((img * 255 + 0.5).astype(np.uint8)))
    if motion == "drift":       # zoomed in 12%, the view circles slowly
        z, ox, oy = 1.12, math.cos(a), math.sin(a)
    elif motion == "breathe":   # zooms 2% -> 10% -> 2%
        z, ox, oy = 1.06 - 0.04 * math.cos(a), 0.0, 0.0
    else:
        z, ox, oy = 1.0, 0.0, 0.0
    ww, wh = src.width / z, src.height / z
    cx = src.width / 2 + ox * (src.width - ww) / 2 * 0.9
    cy = src.height / 2 + oy * (src.height - wh) / 2 * 0.9
    box = (cx - ww / 2, cy - wh / 2, cx + ww / 2, cy + wh / 2)
    return styled(src.resize((pw, ph), Image.BICUBIC, box=box))


def video_frame(raw):
    return styled(Image.frombytes("RGB", G["pad"], raw))


def fit_filter(pw, ph):
    """ffmpeg filters: square pixels (some clips have stretched ones), then scale and centre-crop to pw x ph"""
    return ("scale=trunc(iw*sar/2)*2:ih,setsar=1,"
            f"scale={pw}:{ph}:force_original_aspect_ratio=increase:flags=lanczos,crop={pw}:{ph}")


def cover(img, pw, ph):
    """scale and centre-crop to exactly pw x ph"""
    return ImageOps.fit(img, (pw, ph), Image.LANCZOS)


def video_source(path, ff, pw, ph, seconds, fade):
    """Frames of the clip at 24 fps and pw x ph, made to loop: the last `fade` seconds blend into the first ones.
    Plays frames fade..end-fade, then the end crossfading into frame fade-1, which leads back to the start."""
    size = pw * ph * 3
    dec = subprocess.Popen([ff, "-v", "error", "-i", path, "-t", str(seconds), "-an",
                            "-vf", f"fps={FPS}," + fit_filter(pw, ph),
                            "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], stdout=subprocess.PIPE)
    nf = max(1, int(round(fade * FPS)))
    head, tail = [], []
    try:
        while True:
            raw = dec.stdout.read(size)
            if len(raw) < size:
                break
            if len(head) < nf:
                head.append(raw)
                continue
            tail.append(raw)
            if len(tail) > nf:
                yield tail.pop(0)
        if dec.wait() != 0:
            fail("ffmpeg couldn't read the whole video (the message above says why)")
    finally:
        if dec.poll() is None:      # stopped early (an error or Ctrl+C): don't leave ffmpeg running
            dec.kill()
            dec.wait()
        dec.stdout.close()
    if len(head) < nf or len(tail) < nf:
        fail(f"the clip is too short to loop; it needs to be longer than {2 * fade:g} seconds (or use a smaller --fade)")
    for i in range(nf):
        k = (i + 1) / (nf + 1)    # mostly the end at first, mostly the start at the last frame
        a = np.frombuffer(tail[i], np.uint8).astype(np.float32)
        b = np.frombuffer(head[i], np.uint8).astype(np.float32)
        yield (a * (1 - k) + b * k + 0.5).astype(np.uint8).tobytes()


def batched(it, n):
    batch = []
    for x in it:
        batch.append(x)
        if len(batch) == n:
            yield batch
            batch = []
    if batch:
        yield batch


def save_credit(styles_dir, name, text):
    """Keeps styles/credits.txt, one "name<TAB>credit" line per style, which the settings window's Credits tab lists.
    An empty text removes the style's line."""
    path = os.path.join(styles_dir, "credits.txt")
    lines = []
    if os.path.exists(path):
        with open(path, encoding="utf-8-sig") as f:
            lines = [ln.rstrip("\r\n") for ln in f if ln.strip() and ln.split("\t", 1)[0] != name]
    text = " ".join(text.split())       # one line, no tabs
    if text:
        lines.append(f"{name}\t{text}")
    # a temporary file of its own (two makes finishing together don't share one), swapped in whole; the settings window
    # may be reading the old file just then, so try again for a moment
    fd, tmp = tempfile.mkstemp(prefix="credits-", suffix=".tmp", dir=styles_dir)
    with open(fd, "w", encoding="utf-8", newline="\r\n") as f:
        f.write("".join(ln + "\n" for ln in sorted(lines)))
    for _ in range(20):
        try:
            os.replace(tmp, path)
            return
        except PermissionError:
            time.sleep(0.1)
    os.remove(tmp)
    print(f"couldn't save the credit in {path}: it's in use", file=sys.stderr)


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("input", help="a photo (jpg, png, ...) or a video (mp4, mov, webm, gif, ...)")
    a.add_argument("--name", required=True, help="style name shown in Loopscape, e.g. harbour (lowercase, dashes)")
    a.add_argument("--preset", default="led", choices=list(dotfx.PRESETS), help="dotfx look (default led)")
    a.add_argument("--motion", default="drift",
                   choices=["drift", "breathe", "beam", "clouds", "fog", "sunbeams", "sway", "ripple", "coderain", "none"],
                   help="photos only")
    a.add_argument("--shaft", nargs=4, type=float, action="append", metavar=("X0", "Y0", "X1", "Y1"),
                   help="--motion sunbeams: a shaft of light from the window (X0 Y0) to where it lands (X1 Y1), as "
                        "fractions of the screen; give one --shaft for each shaft")
    a.add_argument("--shaft-width", type=float, default=0.08, help="--motion sunbeams: shaft width, a fraction of the "
                                                                    "screen width, 0.01-0.4 (default 0.08)")
    a.add_argument("--shaft-strength", type=float, default=1.0, help="--motion sunbeams: how much the light changes, "
                                                                      "0-2 (default 1)")
    a.add_argument("--dust", type=int, default=30, help="--motion sunbeams: dust specks in the light, 0-80 (default 30)")
    a.add_argument("--speed", type=int, default=3,
                   help="--motion fog, clouds, sunbeams, sway and ripple: how fast the effect moves, 1-8 (default 3; "
                        "1 is very calm, easy to miss). Pulses, gusts and ripples go round that many times per loop; "
                        "fog and clouds drift that much faster")
    a.add_argument("--horizon", type=float, default=0.6, help="--motion sway: where the sky ends, a fraction of the "
                                                               "screen height (default 0.6)")
    a.add_argument("--sway-root", type=float, default=1.0, help="--motion sway: where the stems are rooted, a fraction "
                                                                 "of the screen height (default 1, the bottom)")
    a.add_argument("--sway-px", type=float, default=18.0, help="--motion sway: how far the tips sway, in 1080p pixels, "
                                                                "0-28 (default 18)")
    a.add_argument("--sway-wavelength", type=float, default=520, help="--motion sway: gust size in 1080p pixels, "
                                                                       "320-900 (default 520)")
    a.add_argument("--ripple-center", nargs=2, type=float, default=(0.55, 0.55), metavar=("X", "Y"),
                   help="--motion ripple: where the rings start, as fractions of the screen (default 0.55 0.55)")
    a.add_argument("--ripple-radius", type=float, default=0.24, help="--motion ripple: how far the rings spread, a "
                                                                      "fraction of the screen width, 0.12-0.4 (default 0.24)")
    a.add_argument("--ripple-px", type=float, default=8.0, help="--motion ripple: how much they bend the view, in 1080p "
                                                                 "pixels, 0-8 (default 8)")
    a.add_argument("--rain-laps", type=int, default=1, help="--motion coderain: how many times each stream falls "
                   "per loop, 1-3 (default 1; more = faster)")
    a.add_argument("--rain-strength", type=float, default=1.0, help="--motion coderain: how bright the streams are, "
                   "0-2 (default 1)")
    a.add_argument("--rain-seed", type=int, default=7, help="--motion coderain: a different number gives different "
                   "streams (default 7)")
    a.add_argument("--ripple-wavelength", type=float, default=125, help="--motion ripple: ring spacing in 1080p "
                                                                         "pixels, 80-220 (default 125)")
    a.add_argument("--sun", nargs=2, type=float, default=(0.7, 0.25), metavar=("X", "Y"),
                   help="--motion clouds: where the sun glow is, as fractions of the screen (default 0.7 0.25)")
    a.add_argument("--shadows", type=float, default=1.0, help="--motion clouds: cloud shadow strength (0 = none)")
    a.add_argument("--sun-strength", type=float, default=1.0, help="--motion clouds: sun glow strength (0 = none)")
    a.add_argument("--cloud-scale", type=float, default=1.0, help="--motion clouds: above 1 = smaller, slower clouds")
    a.add_argument("--fog-strength", type=float, default=1.0, help="--motion fog: how much the fog changes, 0-3 (default 1, 0 = none)")
    a.add_argument("--fog-scale", type=float, default=1.0, help="--motion fog: 0.1-10, above 1 = smaller, slower fog banks")
    a.add_argument("--beam", nargs=2, type=float, metavar=("X", "Y"),
                   help="--motion beam: where the lamp is, as fractions of the screen (0 0 top left, 1 1 bottom right)")
    a.add_argument("--beam-turns", type=int, default=4, help="--motion beam: turns per loop (default 4)")
    a.add_argument("--beam-strength", type=float, default=1.0, help="--motion beam: brightness (default 1)")
    a.add_argument("--preview-at", type=float, default=0.0, metavar="0-1",
                   help="photos: which point of the loop --preview shows (0 start, 0.5 halfway)")
    a.add_argument("--seconds", type=float, help="loop length (photo default 40; video: the first 60 s by default, minus --fade)")
    a.add_argument("--fade", type=float, default=1.0, help="video only: seconds of crossfade at the loop point (0.1-5)")
    a.add_argument("--format", default="h264", choices=list(ENCODERS), help="h264 plays everywhere (default)")
    a.add_argument("--sizes", default="auto",
                   help="1080 plus larger copies, e.g. 1080,1440 (default auto: one for each larger monitor here)")
    a.add_argument("--preview", metavar="PNG", help="only render the first frame to this file, to check the look")
    a.add_argument("--force", action="store_true", help="replace an existing style with the same name")
    a.add_argument("--credit", help='who took the photo and its licence, e.g. "Photo: Jo Bloggs, CC BY-SA 4.0 '
                                    '(Wikimedia Commons)"; shown on the settings window\'s Credits tab ("" removes it)')
    a.add_argument("--styles-dir", default=os.path.join(loopscape_dir(), "styles"))
    a.add_argument("--ffmpeg")
    a.add_argument("--workers", type=int, default=max(1, (os.cpu_count() or 2) - 1))
    # dotfx overrides (see SKILL.md)
    for k in ("cell", "levels", "bayer"):
        a.add_argument("--" + k, type=int)
    for k in ("dot", "blur", "sat", "bright", "contrast", "glow", "mix"):
        a.add_argument("--" + k, type=float)
    a.add_argument("--shape", choices=["circle", "square", "line", "ascii"])
    a.add_argument("--font", help="ascii: jetbrains (default), grotesk, pixel, or a .ttf/.otf file")
    a.add_argument("--ramp", choices=list(dotfx.RAMPS), help="ascii: calm (10 characters, default) or detailed (16)")
    a.add_argument("--ink", choices=["light", "dark"], help="ascii: light (on dark, default) or dark (on paper)")
    a.add_argument("--glyph-aspect", type=float, help="ascii: character width / height, 0.55-1 (default 0.64)")
    a.add_argument("--glyph-scale", type=float, help="ascii: how much of the height a character fills, 0.7-1 (default 0.85)")
    a.add_argument("--bg", help="black, white, soft or #hex")
    a.add_argument("--duo", nargs=2, metavar=("DARK", "LIGHT"))
    a.add_argument("--grad", nargs="+", metavar="HEX", help="screenprint: gradient map colors, dark to light")
    o = a.parse_args()
    if o.grad is not None and len(o.grad) < 2:
        a.error("--grad needs at least two colors")

    if not os.path.isfile(o.input):
        fail(f"can't find {o.input}")
    if not 0.1 <= o.fade <= 5:      # each second of fade keeps 48 full frames in memory
        fail("--fade must be between 0.1 and 5 seconds")
    if o.workers < 1:
        fail("--workers must be 1 or more")
    if o.seconds is not None and not (math.isfinite(o.seconds) and o.seconds > 0):
        fail("--seconds must be more than 0")
    is_video = o.input.lower().endswith(VIDEO_EXT)
    beam = None
    if o.motion == "beam":
        if is_video:
            fail("--motion beam is for photos")
        if o.beam is None or not all(0 <= v <= 1 for v in o.beam):
            fail("--motion beam needs --beam X Y: where the lamp is, as fractions of the screen (e.g. 0.92 0.5)")
        if o.beam_turns < 1:
            fail("--beam-turns must be 1 or more")
        beam = (o.beam[0], o.beam[1], o.beam_turns, max(0.0, o.beam_strength))
    clouds = None
    if o.motion == "clouds":
        if is_video:
            fail("--motion clouds is for photos")
        if not (math.isfinite(o.cloud_scale) and o.cloud_scale > 0):
            fail("--cloud-scale must be more than 0")
        if not all(math.isfinite(v) for v in (*o.sun, o.shadows, o.sun_strength)):
            fail("--sun, --shadows and --sun-strength need ordinary numbers")
        clouds = dict(sun=tuple(o.sun), shadows=max(0.0, o.shadows), sun_strength=max(0.0, o.sun_strength),
                      scale=o.cloud_scale, speed=o.speed)
    if not 1 <= o.speed <= 8:
        fail("--speed must be a whole number from 1 to 8")
    fog = None
    if o.motion == "fog":
        if is_video:
            fail("--motion fog is for photos")
        if not 0.1 <= o.fog_scale <= 10 or not 0 <= o.fog_strength <= 3:   # also rejects nan
            fail("--fog-scale must be from 0.1 to 10 and --fog-strength from 0 to 3")
        fog = dict(strength=o.fog_strength, scale=o.fog_scale, speed=o.speed)
    extra = None
    if o.motion in ("sunbeams", "sway", "ripple"):
        if is_video:
            fail(f"--motion {o.motion} is for photos")
        inside = lambda v, lo, hi: lo <= v <= hi        # also rejects nan
        if o.motion == "sunbeams":
            if not o.shaft or not all(inside(v, -0.5, 1.5) for s in o.shaft for v in s):
                fail("--motion sunbeams needs --shaft X0 Y0 X1 Y1 for each shaft: from the window to where the light "
                     "lands, as fractions of the screen (e.g. --shaft 0.62 0.1 0.3 0.85)")
            if any(math.hypot(s[2] - s[0], s[3] - s[1]) < 0.02 for s in o.shaft):
                fail("each --shaft must go somewhere: its two ends are too close together")
            if not (inside(o.shaft_width, 0.01, 0.4) and inside(o.shaft_strength, 0, 2) and inside(o.dust, 0, 80)):
                fail("--shaft-width must be 0.01-0.4, --shaft-strength 0-2 and --dust 0-80")
            extra = ("sunbeams", dict(shafts=[tuple(s) for s in o.shaft], width=o.shaft_width,
                                      strength=o.shaft_strength, dust=o.dust, speed=o.speed))
        elif o.motion == "sway":
            if not (inside(o.horizon, 0, 1) and inside(o.sway_root, 0.05, 1.5) and inside(o.sway_px, 0, 28)
                    and inside(o.sway_wavelength, 320, 900)):
                fail("--horizon must be 0-1, --sway-root 0.05-1.5, --sway-px 0-28 and --sway-wavelength 320-900")
            extra = ("sway", dict(horizon=o.horizon, root=o.sway_root, px=o.sway_px, wavelength=o.sway_wavelength,
                                  speed=o.speed))
        else:
            if not (all(inside(v, 0, 1) for v in o.ripple_center) and inside(o.ripple_radius, 0.12, 0.4)
                    and inside(o.ripple_px, 0, 8) and inside(o.ripple_wavelength, 80, 220)):
                fail("--ripple-center must be 0-1, --ripple-radius 0.12-0.4, --ripple-px 0-8 and "
                     "--ripple-wavelength 80-220")
            extra = ("ripple", dict(center=tuple(o.ripple_center), radius=o.ripple_radius, px=o.ripple_px,
                                    wavelength=o.ripple_wavelength, speed=o.speed))
    if o.motion == "coderain":
        if is_video:
            fail("--motion coderain is for photos")
        if (o.shape or dotfx.PRESETS.get(o.preset, {}).get("shape")) != "ascii":
            fail("--motion coderain needs an ascii look, e.g. --preset ascii-terminal")
        if not (1 <= o.rain_laps <= 3 and 0 <= o.rain_strength <= 2 and o.rain_seed >= 0):
            fail("--rain-laps must be 1-3, --rain-strength 0-2 and --rain-seed 0 or more")
        if o.grad and len(o.grad) < 2:
            fail("--grad needs at least two colors, darkest first")
        palette = (RAIN_PALETTE if not o.grad else
                   tuple((q / (len(o.grad) - 1), c) for q, c in enumerate(o.grad)))
        extra = ("coderain", dict(laps=o.rain_laps, strength=o.rain_strength, seed=o.rain_seed, palette=palette))
    if not 0 <= o.preview_at < 1:
        fail("--preview-at must be from 0 to just under 1")
    if not o.preview:
        check_name(o.name, o.styles_dir, o.force)
    ff = find_tool("ffmpeg", o.ffmpeg)

    cfg = {**dotfx.PRESETS[o.preset],
           **{k: getattr(o, k) for k in ("cell", "levels", "bayer", "dot", "blur", "sat", "bright", "contrast", "glow",
                                         "mix", "shape", "bg", "duo", "grad", "font", "ramp", "ink", "glyph_aspect", "glyph_scale")
              if getattr(o, k) is not None}}
    # Rendered once, at the largest size wanted; the smaller copies are scaled down from it while encoding. Dots and
    # blur are sized for 1080p, so they grow with it and every copy looks the same.
    sizes = pick_sizes(o.sizes)     # the preview too, so it shows exactly the dots the style will have
    rh = sizes[-1]
    rw, k = rh * 16 // 9, rh / 1080
    base = int(cfg.get("cell", dotfx.DEFAULTS["cell"]))
    if not 1 <= base <= 120:
        fail("--cell must be 1-120")
    cell = max(1, int(round(base * k)))
    cfg["cell"] = cell
    cell_h = cell
    if cfg.get("shape") == "ascii":     # characters are taller than wide: rows sized from the 1080p design too
        aspect = cfg.get("glyph_aspect", dotfx.DEFAULTS["glyph_aspect"])
        if not (0.55 <= aspect <= 1 and 0.7 <= cfg.get("glyph_scale", 0.85) <= 1 and base >= 6):
            fail("ascii needs --glyph-aspect 0.55-1, --glyph-scale 0.7-1 and --cell 6 or more")
        cell_h = cfg["cell_h"] = max(2, int(round(base / aspect * k)))
        try:
            dotfx.font_path(cfg.get("font", "jetbrains"))
        except ValueError as e:
            fail(str(e))
    if cfg.get("blur"):
        cfg["blur"] = cfg["blur"] * k
    pw, ph = math.ceil(rw / cell) * cell, math.ceil(rh / cell_h) * cell_h   # whole cells, cropped to rw x rh after
    cfg["width"] = pw

    tmp = tempfile.mkdtemp(prefix="loopscape-style-")
    enc = None
    try:
        if is_video and o.preview:
            # the loop starts --fade seconds into the clip
            r = subprocess.run([ff, "-v", "error", "-ss", str(o.fade), "-i", o.input, "-frames:v", "1", "-an",
                                "-vf", fit_filter(pw, ph), "-f", "rawvideo", "-pix_fmt", "rgb24", "-"],
                               capture_output=True)
            raw = r.stdout
            if len(raw) < pw * ph * 3:
                fail("couldn't read a frame from the video: " + r.stderr.decode(errors="replace").strip())
            frames, work, init_src = iter([raw]), video_frame, None
        elif is_video:
            # the fade keeps 2 x --fade seconds of frames in memory: about 0.6 GB a second at 1440p, 1.1 GB at 4K
            if 2 * o.fade * FPS * pw * ph * 3 > 3e9:
                fail(f"at {rh}p a {o.fade:g} s --fade needs too much memory; use a shorter --fade or --sizes 1080,1440")
            seconds = min(o.seconds or 60.0, 600.0)
            frames = video_source(o.input, ff, pw, ph, seconds, o.fade)
            work, init_src = video_frame, None
        else:
            src = ImageOps.exif_transpose(Image.open(o.input)).convert("RGB")
            src = cover(src, pw, ph)
            init_src = os.path.join(tmp, "source.png")
            src.save(init_src)
            n = max(1, int(round((o.seconds or 40.0) * FPS)))
            first = min(n - 1, int(round(o.preview_at * n))) if o.preview else 0
            frames = ((i, n, o.motion) for i in range(first, n))
            work = photo_frame

        if o.preview:       # one frame: no worker processes needed
            _init(cfg, (pw, ph), init_src, beam, clouds, fog, (rw, rh), extra)
            img = Image.frombytes("RGB", (rw, rh), work(next(iter(frames))))
            (img if rh == 1080 else img.resize((1920, 1080), Image.BOX)).save(o.preview)
            print(f"preview: {o.preview}")
            return

        # one ffmpeg encodes every size from the same frames: split, each branch scaled to its size ("area" averages
        # the dots down without moire) and converted to the video colors
        videos = {h: os.path.join(tmp, f"{o.name}-{h}.mp4") for h in sizes}
        branches = "".join(f"[s{h}]" for h in sizes)
        graph = f"[0:v]split={len(sizes)}{branches}" if len(sizes) > 1 else "[0:v]null[s%d]" % rh
        outs = []
        for h in sizes:
            fit = f"{h * 16 // 9}:{h}:flags=area:" if h != rh else ""
            graph += f";[s{h}]scale={fit}out_color_matrix=bt709:out_range=tv,format=yuv420p[v{h}]"
            outs += ["-map", f"[v{h}]", *encoder(o.format, None if is_video else n),
                     "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                     "-movflags", "+faststart", videos[h]]
        with Pool(o.workers, initializer=_init,
                  initargs=(cfg, (pw, ph), init_src, beam, clouds, fog, (rw, rh), extra)) as pool:
            enc = subprocess.Popen([ff, "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{rw}x{rh}",
                                    "-r", str(FPS), "-i", "-", "-filter_complex", graph, *outs], stdin=subprocess.PIPE)
            count, still = 0, None
            try:
                for batch in batched(frames, o.workers * 2):     # bounded, so long videos don't fill the memory
                    for out in pool.map(work, batch):
                        if still is None:
                            still = out
                        enc.stdin.write(out)
                        count += 1
                    print(f"\r{count} frames", end="", file=sys.stderr, flush=True)
                print(file=sys.stderr)
                enc.stdin.close()
            except OSError:         # the encoder quit early; its own message is above
                pass
            finally:
                if hasattr(frames, "close"):
                    frames.close()  # stops the video decoder if we stopped early
            if enc.wait() != 0:
                fail("ffmpeg failed while encoding" + (" (does this ffmpeg have libx265? try --format h264)"
                                                       if o.format == "hevc" else ""))

        # move into place last, so Loopscape never sees a half-written video: the larger copies first, then the style
        # itself (what Loopscape lists), then its picture. A larger copy left from an earlier version of this style
        # that wasn't made again is removed, so it can't play instead of the new one.
        os.makedirs(o.styles_dir, exist_ok=True)
        dest = variant_path(o.styles_dir, o.name, 1080)
        png = os.path.join(tmp, o.name + ".png")
        img = Image.frombytes("RGB", (rw, rh), still)
        (img if rh == 1080 else img.resize((1920, 1080), Image.BOX)).save(png)
        moves = [(videos[h], variant_path(o.styles_dir, o.name, h)) for h in sizes[::-1]] + [(png, dest[:-4] + ".png")]
        for f, d in moves:
            os.makedirs(os.path.dirname(d), exist_ok=True)
            shutil.move(f, d + ".new")
            try:
                os.replace(d + ".new", d)
            except PermissionError:     # Windows won't replace a video that Loopscape is playing right now
                fail(f"Loopscape is playing '{o.name}', so it can't be replaced. The new version is saved as "
                     f"{d}.new: pick another wallpaper in the tray menu, then run this again with --force "
                     f"(or rename the .new file over the old one).")
        for h in SIZES:
            old = variant_path(o.styles_dir, o.name, h)
            if h not in sizes and os.path.exists(old):
                try:
                    os.remove(old)
                except OSError:
                    print(f"couldn't remove the old {h}p copy {old}; delete it by hand", file=sys.stderr)
        if o.credit is not None:
            save_credit(o.styles_dir, o.name, o.credit)
        for h in sizes[::-1]:
            d = variant_path(o.styles_dir, o.name, h)
            print(f"saved {d} ({count / FPS:.0f} s loop, {os.path.getsize(d) / 1e6:.1f} MB)")
        print(f"Pick '{o.name}' in the Loopscape tray icon's menu > Change wallpaper.")
    finally:
        if enc is not None and enc.poll() is None:     # stopped early: don't leave ffmpeg running
            enc.kill()
            enc.wait()
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
