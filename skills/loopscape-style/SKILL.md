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
5. **Make it:** `python scripts/make_style.py INPUT --name NAME --preset PRESET [same tweaks as the preview]`, plus
   `--credit` when the photo is someone else's.
   On a laptop a 40-second photo loop takes about 3 minutes; a 60-second video about 4. With a 1440p monitor it takes
   about twice as long (the frames are made at 1440p); with 4K about four times. Say so before you start.
6. **Tell them how to use it:** right-click the Loopscape tray icon > *Change wallpaper* > the new name. Also say:
   - It isn't part of *Rotate day/night*, which only cycles Loopscape's own styles. They pick it from the tray menu.
   - To remove it, delete `NAME.mp4` and `NAME.png` from the styles folder, and `NAME.mp4` from its `1440p` or
     `2160p` subfolder if there is one, and its line from `credits.txt`.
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
| `ascii-terminal` | ASCII art in real characters: pale green letters on near-black, denser letters where the picture is brighter |
| `ascii-paper` | ASCII art as dark ink on cream paper: bright areas (sky) go blank, dark areas fill with dense letters |
| `ascii-print` | ASCII art in the screenprint colours (or your `--grad`), with a quarter of the photo showing through behind the letters |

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
- `--speed` (1–8, default 3) sets how lively the still-camera effects below are (fog, clouds, sunbeams, sway,
  ripple): pulses, gusts and ripples go round that many times per loop, and fog and clouds drift that much faster.
  Every wallpaper should show something moving within a few seconds; `1` is very calm and easy to miss.
- `--motion sunbeams --shaft X0 Y0 X1 Y1` (one `--shaft` per shaft): the camera stays still; shafts of sunlight
  from a window brighten and dim as if thin cloud passed the sun, brighter ribbons drift slowly across them, and
  specks of dust sink through them. Each
  shaft runs from the window (X0, Y0) to where the light lands (X1, Y1), as screen fractions; only the lit parts of
  it change, so things standing in the shaft stay put. Suits a dim interior with clear shafts already in the photo.
  `--shaft-width` (0.01–0.4 of the screen width, default 0.08), `--shaft-strength` (0–2, default 1), `--dust` (0–80
  specks, default 30).
- `--motion sway`: the camera stays still; tall grass or wheat bends in slow waves of wind, its tips moving most.
  Above `--horizon` (screen fraction, default 0.6) the stems are dark against a lighter sky and move over it; below
  it everything sways. Suits grass or wheat against a sunset sky. `--sway-root` (default 1, the bottom) is where the
  stems grow from, `--sway-px` (0–28, default 18) how far the tips move, `--sway-wavelength` (320–900, default 520)
  how big the gusts are.
- `--motion ripple`: the camera stays still; slow rings spread across a pond from `--ripple-center X Y` (default
  `0.55 0.55`) and bend the view of what's under the water, so fish wobble but stay where they are. Suits fish or
  stones seen from above. `--ripple-radius` (0.12–0.4 of the screen width, default 0.24), `--ripple-px` (0–8, default
  8, how much the view bends), `--ripple-wavelength` (80–220, default 125, ring spacing).
- `--motion coderain` (with an ASCII preset, usually `ascii-terminal`): falling code. Streams of characters fall
  slowly down the columns in pale green, each with a bright leading letter and a fading tail, while the letters
  themselves trace the photo, so the picture holds still and the rain lights it. Suits a night photo with bright
  shapes on a dark sky (city lights, the moon); crop it so the bright parts are in the 16:9 frame. `--rain-laps`
  (1–3, default 1: how many times each stream falls per loop), `--rain-strength` (0–2, default 1), `--rain-seed`
  (another number gives other streams), `--grad` to replace the green (darkest first).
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
  with another preset switches it to this look (except the ASCII ones, where it recolours the letters).
- ASCII (`--shape ascii`, or an `ascii-*` preset): each cell shows a real character from a bundled font, picked by
  how much ink it puts down, so the picture reads as ASCII art. Cells are `--cell` wide (14 default, 10–24 sensible)
  and taller than wide (`--glyph-aspect`, width / height, 0.55–1, default 0.64). `--font jetbrains` (JetBrains
  Mono, default), `grotesk` (Space Grotesk), `pixel` (Geist Pixel) or a .ttf/.otf path; `--ramp calm` (about 10 characters, default) or `detailed`
  (about 16); `--ink light` (letters lighter than the ground, default) or `dark` (ink on paper);
  `--glyph-scale 0.7–1` (how much of the cell's height letters fill, default 0.85). Colours come from `--duo DARK
  LIGHT`, `--grad … --mix`, or otherwise each letter takes its cell's colour on `--bg`. Letters follow a slightly
  smoothed brightness so slow motion doesn't make them flick back and forth; no slanted characters are used, since
  they flash as edges move.
- `--sizes`: which sizes to make. `auto` (default) makes 1080p plus one for each larger monitor on this PC; or list
  them, e.g. `--sizes 1080,1440` (1080 is always included; 1440 and 2160 are the others). Dots and blur are sized for
  1080p and grow with the size, so every copy looks the same. `--cell` etc. are in 1080p pixels.
- `--credit "Photo: NAME, LICENCE (SOURCE)"`: who took the photo, shown on the settings window's *Credits* tab
  (kept in `styles\credits.txt`; remaking the style without `--credit` keeps it, `--credit ""` removes it). Always
  give it for a photo someone else took, e.g. a Wikimedia Commons photo under CC BY or CC BY-SA, which require it.
- `--format h264` (default, plays everywhere) or `hevc` (smaller). `--force` replaces an existing style with the same
  name. Everything is 16:9 at 24 fps, like Loopscape's own styles.
