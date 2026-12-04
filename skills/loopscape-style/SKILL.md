---
name: loopscape-style
description: Turn the user's photo or video into a Loopscape wallpaper style (LED dots, halftone, screen print, dither, duotone or pixel art) that loops seamlessly, and add it to Loopscape. Use when the user wants their own Loopscape wallpaper or style, or a picture or clip made into an animated dot/LED/pixel wallpaper.
---

# Loopscape style

`scripts/make_style.py` styles a photo or video with dotfx (`scripts/dotfx.py`, by Thibaud Francony, MIT license,
https://github.com/thibaud360/dotfx). It makes the result a 1920x1080 video that loops with no jump, and saves it in
Loopscape's styles folder. If the PC has a larger monitor (1440p, 4K), it also saves a copy in that size, which
Loopscape plays on that monitor. Loopscape lists every video in that folder in its tray menu, so the new style can be picked
right away.

The user is usually not technical: explain in plain words, run the commands yourself, and don't ask them to type any.

## Steps

1. **Find the picture or clip** and ask what the style should be called, unless they said. The name is lowercase
   letters, digits and dashes (`harbour`, `city-night`). It can't be one of Loopscape's own styles (riso, shore,
   nebula, …); the script says so if it is.
2. **Check the tools.** Python 3 with Pillow and NumPy, and ffmpeg:
   - `python -c "import PIL, numpy"`; if that fails: `python -m pip install pillow numpy`
   - `ffmpeg -version`; if missing on Windows: `winget install Gyan.FFmpeg` (the script also finds winget's copy when it
     isn't on PATH yet)
3. **Check where Loopscape is.** Its styles folder is `%USERPROFILE%\Loopscape\styles`. If you're not on the user's
   PC (a cloud sandbox) or that folder doesn't exist, add `--styles-dir out` and, at the end, give them the `.mp4` and
   `.png` and tell them to put both in that folder.
4. **Pick the look.** If they didn't name one, render a preview of a few presets and show them side by side:
   `python scripts/make_style.py INPUT --name NAME --preset led --preview led.png` (then `dither`, `pixel`, `soft-led`, …).
   A preview takes a few seconds. Look at each before showing it; if one is washed out or too dark, try `--bright 0.9`
   or `--bright 1.2`.
5. **Make it:** `python scripts/make_style.py INPUT --name NAME --preset PRESET [same tweaks as the preview]`.
   On a laptop a 40-second photo loop takes about 3 minutes; a 60-second video about 4. With a 1440p monitor it takes
   about twice as long (the frames are made at 1440p); with 4K about four times. Say so before you start.
6. **Tell them how to use it:** right-click the Loopscape tray icon > *Change wallpaper* > the new name. Also say:
   - It isn't part of *Rotate day/night*, which only cycles Loopscape's own styles. They pick it from the tray menu.
   - To remove it, delete `NAME.mp4` and `NAME.png` from the styles folder, and `NAME.mp4` from its `1440p` or
     `2160p` subfolder if there is one.
   - Remaking a style that is on screen right now (`--force`) fails on Windows, which won't replace a video that's
     playing. Ask them to pick another wallpaper first; the script leaves the new video as `NAME.mp4.new`.
   - Its size (the script prints it). If it's large (over about 60 MB), offer `--format hevc` (about half the size;
     most graphics chips from the last several years play it without using the CPU) or bigger dots (`--cell 18`).

## Presets

| Preset | Look |
|---|---|
| `led` (default) | Round dots on black, like an LED screen |
| `soft-led` | Blurred first, soft glowing gradients through LED dots |
| `dither` | Small round dots, ordered dithering, grainy |
| `fine-dither` | Tiny square pixels, bright, full colour |
| `duotone` | Two colours only (blue and white unless `--duo`), print-like |
| `pixel` | Square pixels with lit gaps instead of black |
| `screenprint` | Screen-print halftone: the photo at half strength with round dots on top that grow and merge in bright areas, all recoloured through a gradient (dark brown, orange, cream unless `--grad`). Keeps fine detail (fur, leaves, ripples) that the other presets average away; smooth skies become pure halftone. Best for photos with one detailed subject against a large smooth area |

## Options

- Photos move slowly so the wallpaper isn't a still: `--motion drift` (default: the view circles slowly),
  `breathe` (slow zoom in and out) or `none`. `--seconds` sets the loop length (default 40; longer = slower).
- `--motion beam --beam X Y`: the camera stays still and a lighthouse beam sweeps round from the lamp at (X, Y),
  given as fractions of the 1920x1080 screen (`0.92 0.5` = near the right edge, halfway down). Find the lamp by
  looking at the photo cropped to 16:9. Two opposite beams turn `--beam-turns` times per loop (default 4; 2 is
  calmer) and the lamp flares as a beam faces the viewer. `--beam-strength` sets the brightness (default 1). Best
  with `screenprint` on a dusk or night photo, often with `--bright 0.75` so the beam stands out.
- `--motion clouds`: the camera stays still; soft cloud shadows drift across the land and a sun glow shows through
  gaps in clouds drifting past in the sky. Land and sky are told apart by brightness (the sky must be the lighter
  part), so it suits landscapes with a clear skyline and no snow, white rock or dark storm clouds, which can be
  taken for the wrong one. Always look at a `--preview` first: shadows should only fall on the land. `--sun X Y` places the glow (screen fractions, default
  `0.7 0.25`), `--shadows` and `--sun-strength` set how strong each is (default 1, 0 turns it off), and
  `--cloud-scale` above 1 makes the clouds smaller and slower.
- `--motion fog`: the camera stays still; banks of fog drift through the middle distance, thickening and thinning so
  the trees behind come and go, while the near trees stay sharp. Near and far are told apart by brightness (hazier
  is farther), so it suits a misty forest or valley with dark trees in front and pale fog behind. `--fog-strength`
  (0–3, default 1) sets how much the fog changes and `--fog-scale` (0.1–10) above 1 makes the banks smaller and
  slower. Seamless like the clouds, with finer wisps drifting the other way so the fog changes shape as it moves.
- `--preview-at 0–0.99` (photos): which moment of the loop `--preview` shows, e.g. `0.1` to see a beam mid-sweep.
- Videos: the first 60 seconds are used (`--seconds` to change). The last second crossfades into the first, so the
  loop has no jump (`--fade`, 0.1 to 5 seconds); the loop is that much shorter than the clip. Clips need to be longer
  than twice the fade (2 seconds by default). Sound is dropped.
- dotfx tweaks, same as for dotfx itself: `--cell N` (dot size in px: 6 fine, 14 LED, 20+ chunky),
  `--shape circle|square|line`, `--dot 0.2–1.0`, `--bg black|white|soft|#hex`, `--blur PX`, `--levels N`,
  `--bayer 2|4|8`, `--bright`, `--contrast`, `--sat` (1.0 = unchanged), `--glow 0–1`, `--duo DARK LIGHT`
  (two hex colours).
- `screenprint` only: `--grad HEX HEX [HEX …]` (two or more colours, darkest first, e.g.
  `--grad "#0B0B2A" "#3B2FA0" "#F2E9FF"` for purple) and `--mix 0–1` (how strong the dots are; 0.5 default, lower
  keeps more of the photo). It ignores `--shape`, `--dot`, `--bg`, `--levels`, `--glow` and `--duo`. Giving `--grad`
  with another preset switches it to this look.
- `--sizes`: which sizes to make. `auto` (default) makes 1080p plus one for each larger monitor on this PC; or list
  them, e.g. `--sizes 1080,1440` (1080 is always included; 1440 and 2160 are the others). Dots and blur are sized for
  1080p and grow with the size, so every copy looks the same. `--cell` etc. are in 1080p pixels.
- `--format h264` (default, plays everywhere) or `hevc` (smaller). `--force` replaces an existing style with the same
  name. Everything is 16:9 at 24 fps, like Loopscape's own styles.
