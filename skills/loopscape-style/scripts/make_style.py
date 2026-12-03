#!/usr/bin/env python3
"""Turn a photo or a video into a Loopscape wallpaper style.

The picture gets a dotfx look (LED dots, halftone, dither, pixel art; dotfx.py next to this file, by Thibaud Francony,
MIT), is made into a 1920x1080 video that loops without a jump, and is saved in Loopscape's styles folder. Loopscape
lists it in the tray icon's style menu straight away.

  python make_style.py photo.jpg --name harbour --preset led
  python make_style.py clip.mp4 --name waves --preset dither --preview waves.png   (one frame only, to check the look)

A photo gets slow motion so the wallpaper isn't a still: --motion drift (a slow circle, default), breathe (slow zoom
in and out), beam (a still camera with a lighthouse beam sweeping round, --beam X Y), clouds (a still camera with cloud
shadows crossing the land and the sun breaking through) or none. A video is cut to --seconds and its end is crossfaded into its start (--fade).
Needs Python 3, Pillow, NumPy and ffmpeg.
"""
import argparse, json, math, os, re, shutil, subprocess, sys, tempfile
from multiprocessing import Pool

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np
from PIL import Image, ImageFilter, ImageOps
import dotfx

W, H, FPS = 1920, 1080, 24
VIDEO_EXT = (".mp4", ".mov", ".m4v", ".webm", ".mkv", ".avi", ".gif")
# Loopscape's own styles: a file with one of these names would be taken for the official video
BUILT_IN = {"spectrum", "halftone", "bluesky", "pixelclouds", "sunset", "riso", "dunes", "lake", "pastel", "crt", "shore",
            "nightclouds", "aurora", "nebula", "moon", "embers", "deepsea", "rain", "bounce", "loop", "gradient", "rotate"}
# same settings as Loopscape's own videos (wallpaper/styles/Render.cs)
ENCODERS = {
    "h264": ["-c:v", "libx264", "-preset", "medium", "-crf", "21", "-g", str(FPS * 2)],
    "hevc": ["-c:v", "libx265", "-preset", "slow", "-crf", "23",
             "-x265-params", f"log-level=error:keyint={FPS * 2}:min-keyint={FPS * 2}", "-tag:v", "hvc1"],
}


def fail(msg):
    sys.exit("make_style: " + msg)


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
            taken |= {s["name"] for s in json.load(f)["styles"]}
    except (OSError, ValueError, KeyError):
        pass
    if name in taken:
        fail(f"'{name}' is one of Loopscape's own styles; pick another name")
    if os.path.exists(os.path.join(styles_dir, name + ".mp4")) and not force:
        fail(f"a style called '{name}' already exists; pick another name, or add --force to replace it")


# ---------- frames ----------
# Workers get the settings once (initializer); jobs are frame numbers (photo) or raw RGB frames (video).
G = {}


def _init(cfg, pad, src, beam=None, clouds=None):
    G["cfg"], G["pad"], G["beam"], G["clouds"] = cfg, pad, beam, clouds
    G["src"] = Image.open(src).convert("RGB") if src else None
    if G["src"] is not None:
        G["src"].load()
        if clouds is not None:
            G["cloud_prep"] = clouds_prepare(G["src"], pad, clouds)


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


def _loop_spectrum(tex):
    """For a slow drift that still loops: every horizontal wave of the pattern turns a whole number of times per
    loop, as close as it can to the slow drift's speed. Fine detail drifts at about that speed; the broadest shapes
    change outline slowly instead of sliding (suggested by ChatGPT gpt-6.2-astra)."""
    f = np.fft.rfft2(tex)
    f[:, -1] = 0                                            # the Nyquist column can't turn and stay real
    turns = np.rint(np.arange(f.shape[1]) / CLOUD_DRIFT)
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
    lum = np.asarray(src.resize((pw, ph), Image.BICUBIC).convert("L").filter(ImageFilter.GaussianBlur(6)),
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
    rate = CLOUD_TILE / (2.5 * W) * opt["scale"]            # at the bottom, one tile is 2.5 screens wide
    z_b = 60.0 * opt["scale"]                               # ground depth (texels) at the bottom of the screen
    z = z_b * d_b / d                                       # depth grows towards the horizon
    gu = (xs - pw / 2) * z * rate / z_b
    fade = np.exp(-(z - z_b) / (25 * z_b))                  # the farthest shadows fade a little (haze)
    sscale = CLOUD_TILE / (1.3 * W) * opt["scale"]
    return dict(img=img, land=land[..., None], tex=_loop_spectrum(_tile_noise(11, power=3.4)),
                sky_tex=_loop_spectrum(_tile_noise(7)),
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
    cover = _smooth(0.45, 0.80, _sample(_loop_tex(p["tex"], phase), p["gu"], p["gv"])) * p["fade"]
    shadow = up(_blur(cover, 3.0)) * p["land"] * (0.26 * o["shadows"])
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
        halfw = 7 + np.maximum(along, 0) * 0.11 / side           # a cone; foreshortened beams look wider
        length = 0.15 * W + 1.6 * W * abs(s)
        towards = 0.35 + 0.65 * max(c, 0) ** 0.7 if c >= 0 else 0.35 * (1 + c)
        # facing the viewer (or straight away) the beam has no side to be drawn on: it fades out and the lamp's
        # flare takes over, so it never jumps from one side of the lamp to the other
        towards *= min(1.0, abs(s) / 0.35) ** 1.5
        b = np.exp(-(y / halfw) ** 2) * np.exp(-np.maximum(along, 0) / length) * (along > 0)
        light += towards * b
    r2 = x * x + y * y
    flare = 0.25 + 0.75 * max(math.cos(2 * math.pi * turns * phase), math.cos(2 * math.pi * (turns * phase + 0.5))) ** 8
    light += flare * np.exp(-r2 / (2 * 45.0 ** 2)) + 0.25 * np.exp(-r2 / (2 * 220.0 ** 2)) * flare
    return np.clip(light * strength, 0, 1)


def photo_frame(job):
    i, n, motion = job
    src, (pw, ph) = G["src"], G["pad"]
    a = 2 * math.pi * i / n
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


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("input", help="a photo (jpg, png, ...) or a video (mp4, mov, webm, gif, ...)")
    a.add_argument("--name", required=True, help="style name shown in Loopscape, e.g. harbour (lowercase, dashes)")
    a.add_argument("--preset", default="led", choices=list(dotfx.PRESETS), help="dotfx look (default led)")
    a.add_argument("--motion", default="drift", choices=["drift", "breathe", "beam", "clouds", "none"],
                   help="photos only")
    a.add_argument("--sun", nargs=2, type=float, default=(0.7, 0.25), metavar=("X", "Y"),
                   help="--motion clouds: where the sun glow is, as fractions of the screen (default 0.7 0.25)")
    a.add_argument("--shadows", type=float, default=1.0, help="--motion clouds: cloud shadow strength (0 = none)")
    a.add_argument("--sun-strength", type=float, default=1.0, help="--motion clouds: sun glow strength (0 = none)")
    a.add_argument("--cloud-scale", type=float, default=1.0, help="--motion clouds: above 1 = smaller, slower clouds")
    a.add_argument("--beam", nargs=2, type=float, metavar=("X", "Y"),
                   help="--motion beam: where the lamp is, as fractions of the screen (0 0 top left, 1 1 bottom right)")
    a.add_argument("--beam-turns", type=int, default=4, help="--motion beam: turns per loop (default 4)")
    a.add_argument("--beam-strength", type=float, default=1.0, help="--motion beam: brightness (default 1)")
    a.add_argument("--preview-at", type=float, default=0.0, metavar="0-1",
                   help="photos: which point of the loop --preview shows (0 start, 0.5 halfway)")
    a.add_argument("--seconds", type=float, help="loop length (photo default 40; video: the first 60 s by default, minus --fade)")
    a.add_argument("--fade", type=float, default=1.0, help="video only: seconds of crossfade at the loop point (0.1-5)")
    a.add_argument("--format", default="h264", choices=list(ENCODERS), help="h264 plays everywhere (default)")
    a.add_argument("--preview", metavar="PNG", help="only render the first frame to this file, to check the look")
    a.add_argument("--force", action="store_true", help="replace an existing style with the same name")
    a.add_argument("--styles-dir", default=os.path.join(loopscape_dir(), "styles"))
    a.add_argument("--ffmpeg")
    a.add_argument("--workers", type=int, default=max(1, (os.cpu_count() or 2) - 1))
    # dotfx overrides (see SKILL.md)
    for k in ("cell", "levels", "bayer"):
        a.add_argument("--" + k, type=int)
    for k in ("dot", "blur", "sat", "bright", "contrast", "glow", "mix"):
        a.add_argument("--" + k, type=float)
    a.add_argument("--shape", choices=["circle", "square", "line"])
    a.add_argument("--bg", help="black, white, soft or #hex")
    a.add_argument("--duo", nargs=2, metavar=("DARK", "LIGHT"))
    a.add_argument("--grad", nargs="+", metavar="HEX", help="screenprint: gradient map colours, dark to light")
    o = a.parse_args()
    if o.grad is not None and len(o.grad) < 2:
        a.error("--grad needs at least two colours")

    if not os.path.isfile(o.input):
        fail(f"can't find {o.input}")
    if not 0.1 <= o.fade <= 5:      # each second of fade keeps 48 full frames in memory
        fail("--fade must be between 0.1 and 5 seconds")
    if o.seconds is not None and o.seconds <= 0:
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
                      scale=o.cloud_scale)
    if not 0 <= o.preview_at < 1:
        fail("--preview-at must be from 0 to just under 1")
    if not o.preview:
        check_name(o.name, o.styles_dir, o.force)
    ff = find_tool("ffmpeg", o.ffmpeg)

    cfg = {**dotfx.PRESETS[o.preset],
           **{k: getattr(o, k) for k in ("cell", "levels", "bayer", "dot", "blur", "sat", "bright", "contrast", "glow",
                                         "mix", "shape", "bg", "duo", "grad") if getattr(o, k) is not None}}
    cell = max(1, int(cfg.get("cell", dotfx.DEFAULTS["cell"])))
    pw, ph = math.ceil(W / cell) * cell, math.ceil(H / cell) * cell    # whole cells, cropped to 1920x1080 after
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
            _init(cfg, (pw, ph), init_src, beam, clouds)
            Image.frombytes("RGB", (W, H), work(next(iter(frames)))).save(o.preview)
            print(f"preview: {o.preview}")
            return

        video = os.path.join(tmp, o.name + ".mp4")
        with Pool(o.workers, initializer=_init, initargs=(cfg, (pw, ph), init_src, beam, clouds)) as pool:
            enc = subprocess.Popen([ff, "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}",
                                    "-r", str(FPS), "-i", "-",
                                    "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p",
                                    *ENCODERS[o.format],
                                    "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                                    "-movflags", "+faststart", video], stdin=subprocess.PIPE)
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

        # move into place last, so Loopscape never sees a half-written video
        os.makedirs(o.styles_dir, exist_ok=True)
        dest = os.path.join(o.styles_dir, o.name + ".mp4")
        png = os.path.join(tmp, o.name + ".png")
        Image.frombytes("RGB", (W, H), still).save(png)
        for f, d in ((video, dest), (png, dest[:-4] + ".png")):     # the video first, then its picture
            shutil.move(f, d + ".new")
            try:
                os.replace(d + ".new", d)
            except PermissionError:     # Windows won't replace a video that Loopscape is playing right now
                fail(f"Loopscape is playing '{o.name}', so it can't be replaced. The new version is saved as "
                     f"{d}.new: pick another wallpaper in the tray menu, then run this again with --force "
                     f"(or rename the .new file over the old one).")
        mb = os.path.getsize(dest) / 1e6
        print(f"saved {dest} ({count / FPS:.0f} s loop, {mb:.1f} MB). "
              f"Pick '{o.name}' in the Loopscape tray icon's menu > Change wallpaper.")
    finally:
        if enc is not None and enc.poll() is None:     # stopped early: don't leave ffmpeg running
            enc.kill()
            enc.wait()
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
