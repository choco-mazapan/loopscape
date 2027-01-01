# Loopscape

Loopscape is a live wallpaper for Windows 10 and 11. It plays looping animated landscapes (shores, pixel clouds, auroras, nebulas and more) behind your desktop icons and switches to dark styles at night. It comes with a set of desktop widgets, drawn by [Rainmeter](https://www.rainmeter.net/), that show the time, weather, battery, network and more, and can move to a quiet spot on each wallpaper.

Inspired by [this post](https://x.com/morrre_dsgn/status/2123935510276288717).

![The Riso mountains style with the System, Clock and Network widgets](screenshots/desktop.jpg)

- [Install](#install)
- [Wallpaper styles](#wallpaper-styles)
- [Widgets](#widgets)
- [Using Loopscape](#using-loopscape)
- [Make your own style with Claude](#make-your-own-style-with-claude)
- [Privacy and what it changes on your PC](#privacy-and-what-it-changes-on-your-pc)
- [Building from source](#building-from-source)

## Install

Loopscape works on 64-bit Windows 10 and 11.

1. Download `Loopscape-Setup-<version>.exe` from the [newest release](https://github.com/choco-mazapan/loopscape/releases/latest). If you already have Loopscape, the new installer goes over it and keeps your settings and videos.
2. Run it. It installs for your user only, so there's no administrator prompt (except Rainmeter's own installer, if you tick it).
3. Type your city for the weather, and leave **Install Rainmeter** ticked if you don't have it. Rainmeter is the free, open-source program that draws the widgets.

The installer isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Click **More info → Run anyway**. `SHA256SUMS.txt` on the release page has the installers' checksums, and the [release workflow](.github/workflows/release.yml) log shows it was built from the tagged source.

Four styles come with the installer (riso, shore, pixel clouds and aurora). On the **Wallpaper styles** page, choose whether to download the other 27 after setup (about 460 MB in total): all of them, none, or the ones you tick. They download in the background, about 2–50 MB each depending on the video format. Any you skip can be previewed and downloaded later from Settings → Browse, or all at once from the tray icon's menu.

## Wallpaper styles

Each style is a 1080p video that loops without a visible jump.

![The shore style animating](screenshots/shore.gif)

*The shore loop (40 seconds, shown here at 5× speed).*

### Day styles

| | | |
|---|---|---|
| ![Orbit](screenshots/spectrum.jpg) **Orbit** | ![Halftone ripples](screenshots/halftone.jpg) **Halftone ripples** | ![Blue sky](screenshots/bluesky.jpg) **Blue sky** |
| ![Pixel clouds](screenshots/pixelclouds.jpg) **Pixel clouds** | ![Sunset strata](screenshots/sunset.jpg) **Sunset strata** | ![Riso mountains](screenshots/riso.jpg) **Riso mountains** |
| ![Dunes](screenshots/dunes.jpg) **Dunes** | ![Lake](screenshots/lake.jpg) **Lake** | ![Pastel aurora](screenshots/pastel.jpg) **Pastel aurora** |
| ![CRT test card](screenshots/crt.jpg) **CRT test card** | ![Shore](screenshots/shore.jpg) **Shore** | ![Misty hills](screenshots/hills.jpg) **Misty hills** |
| ![Riso city](screenshots/city.jpg) **Riso city** | ![Riso balloons](screenshots/balloons.jpg) **Riso balloons** | ![Riso waves](screenshots/risowaves.jpg) **Riso waves** |
| ![Spectrum](screenshots/spectrumglow.jpg) **Spectrum** | ![Halftone](screenshots/halftoneglow.jpg) **Halftone** | ![Teal pixel clouds](screenshots/tealclouds.jpg) **Teal pixel clouds** |

Gradient is also a day style.

![Code rain](screenshots/code-rain.jpg)

**Code rain** draws a city at night in letters, with code falling through it. It isn't part of the day/night rotation: pick it in **Settings → Wallpaper** or the tray menu, and Loopscape downloads it. It's made from [a photo by Rhododendrites](<https://commons.wikimedia.org/wiki/File:Manhattan_at_night_north_of_Rockefeller_Center_(11226).jpg>) and shared under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/).

### Night styles

Dark styles rotate in at night.

| | | |
|---|---|---|
| ![Night clouds](screenshots/nightclouds.jpg) **Night clouds** | ![Aurora](screenshots/aurora.jpg) **Aurora** | ![Nebula](screenshots/nebula.jpg) **Nebula** |
| ![Halftone moon](screenshots/moon.jpg) **Halftone moon** | ![Embers](screenshots/embers.jpg) **Embers** | ![Deep sea](screenshots/deepsea.jpg) **Deep sea** |
| ![Rainy window](screenshots/rain.jpg) **Rainy window** | ![Rainy street](screenshots/street.jpg) **Rainy street** | ![Pond rain](screenshots/pond.jpg) **Pond rain** |
| ![Ringed planet](screenshots/rings.jpg) **Ringed planet** | ![Eclipse](screenshots/eclipse.jpg) **Eclipse** | ![Radar](screenshots/radar.jpg) **Radar** |

Bouncing logo is also a night style.

### Colors

Halftone ripples, Halftone, Riso mountains, Riso waves and Halftone moon come in other colors too. Pick one in **Settings → Colors**: hover a color tile to preview it, click it to use it. The video is recolored while it plays, so there's nothing extra to download.

To use your own colors, click **Custom**, then click one of the color chips under *Your colors*. The Windows color picker opens: pick a shade and click **OK**. To enter a code such as `#FF8800`, right-click a chip and choose *Type a code*, or click **Type a code...** to enter all of them at once. Loopscape remembers your custom colors when you switch to another option.

**Gradients** fills every chip at once from a ready-made gradient, such as Sunset, Ocean, Viridis or Vaporwave. **Saved colors** keeps the colors you like as a named set: choose *Save these colors...* to save them, click a set to load it again, or use its *Delete* item to remove it.

![The settings window's Colors page: a style picked at the top, and its color options below](screenshots/colors-tab.png)

## Widgets

All widgets live in `Documents\Rainmeter\Skins\Loopscape`. Clock, Network and Now Showing start visible; the others start hidden. Show or hide any of them from the cards in **Settings → Widgets**, which show each widget in the view it's in.

Each widget's picture below shows its **Full** view on the left and its **Simple** view on the right, with the same sample data the settings window uses (12:00 on Thursday 31 December, overcast in Lisbon, "Home Wi‑Fi"). Middle-click or right-click a widget to switch views.

### Clock

The time and date, the current weather and a three-day forecast. On laptops and tablets it also shows the battery level and time left; on desktops the battery line is hidden. Simple drops the weather details and the forecast; Compact and Time only (not shown) go further.

![The Clock widget, Full and Simple views](screenshots/widget-clock.png)

#### Animated weather icons

Turn on **Settings → Look → *Animate weather icon*** and the Clock's large weather icon moves: rain and snow fall, drizzle drips, lightning flashes, fog drifts, the sun's rays pulse and stars twinkle by the moon. It is off by default, takes one small redraw every 0.3 seconds, and pauses whenever the wallpaper pauses for a window covering the desktop, and in the Compact and Time only views, which have no large icon.

![The Clock widget with the rain icon animating](screenshots/clock-animated.gif)

Every weather icon, shown here at 3× size:

![All twelve animated weather icons: clear, hot, cool, clear night, partly cloudy by day and night, overcast, fog, drizzle, rain, snow and thunder](screenshots/weather-icons.gif)

The sun icon also changes color with the temperature: red-orange from 29 °C, amber in between and pale below 13 °C. The overcast icon is the only one that stays still.

#### Weather location and DNS filters

With **Settings → Options → *Weather location*** set to *Windows location*, the weather follows where your PC is. When Windows can't find it, the weather is for the city you typed instead, and a small crossed-out pin appears after the city name.

If you use a DNS filter or ad blocker (NextDNS, Pi-hole, AdGuard, a router's blocklist), it may block what the weather needs. The Options page then lists the blocked addresses, with a button to copy them. Add them to your filter's allowlist:

| Address | What it's for |
|---|---|
| `inference.location.live.net` | Microsoft's location server: Windows uses it to find a PC that has no GPS |
| `api.bigdatacloud.net` | The city name for a Windows location |
| `api.open-meteo.com` | The weather |
| `geocoding-api.open-meteo.com` | Looking up a city you type |

After you allow them, Windows can take a few minutes to stop using the old blocked answer. Then choose *Refresh weather now* in the Clock widget's right-click menu.

### Network

On Wi‑Fi, the network name and signal, band, channel, link speed, Wi‑Fi standard and security. On Ethernet, the adapter, link speed, gateway, DNS server and MAC address. Both show the local IP address, live ping and download and upload speed. Simple keeps just the connection's name and status; a third view, Speeds, shows only the ping and the download and upload speed.

![The Network widget, Full and Simple views](screenshots/widget-wifi.png)

### Now Showing

The name of the wallpaper style on screen, with buttons to go back, pause, skip ahead or keep the current style. Simple shows why it's playing and when rotation will change it instead of the buttons.

![The Now Showing widget, Full and Simple views](screenshots/widget-nowshowing.png)

### Sun & Moon

The sun's path across today's sky, the next sunrise or sunset, and the moon's phase. Simple keeps the next sunrise or sunset.

![The Sun & Moon widget, Full and Simple views](screenshots/widget-sunmoon.png)

### Rain

Rain or snow in the next 3 hours in 15-minute steps, such as "Rain in ~30 min", with a bar chart. Simple leaves out the chart.

![The Rain widget, Full and Simple views](screenshots/widget-rain.png)

### System

Processor and memory use, and free space on drive C:. Simple puts them on one line.

![The System widget, Full and Simple views](screenshots/widget-system.png)

### Calendar

This month with today circled. Scroll over it to see other months. The week starts on the day set in Windows. Simple shows today's date and the week number.

![The Calendar widget, Full and Simple views](screenshots/widget-calendar.png)

### Placement, views and looks

**Placement.** Each wallpaper style suggests a calm spot for the widgets. Turn on Settings → Wallpaper → *Arrange widgets per wallpaper* and they move there when the style changes (it's off by default).

- **Snapping:** drop a widget near a screen spot, or next to another widget's edge or corners, and it snaps there. Anywhere else, it lines up on a grid.
- **Stacks:** widgets stacked on each other move together and share one width. The calendar stacks only in its Simple view; its full month stands on its own.
- **Right side of the screen:** widgets line up with the right edge. Sun & Moon and Rain right-align their text, the calendar right-aligns its heading and details (the grid of days stays as it is), and the Clock and Now Showing mirror their layout.
- **Settings → Options** sets how close a drop has to land to snap, the grid for drops that land elsewhere, matching widths, the height of the bottom snap spots (above the taskbar, over it, at the screen edge, or any number of pixels), and room for a bar at the top of the screen so widgets stay below it.

**Views.** Middle-click a widget, or right-click it, to pick a view. Every widget has Full and Simple; the Clock also has Compact and Time only, and Network has Speeds.

**Readability.** Settings → Look controls how the text stands out from the wallpaper. *Dark box behind widgets* does what it says. With the box off, *Dark pill behind text* puts a pill behind each line, and *Text color follows wallpaper* turns the text light or dark to suit the wallpaper. *Text boost* adds anything from a soft shadow to a bold outline.

**Size.** Settings → Look → *Widget size* makes the widgets bigger. On *Auto* they grow with the screen: 100% up to 1080p, 125% at 1440p, 200% at 4K. You can also pick a fixed size from 100% to 250%.

**Profiles.** Settings → Profiles saves your widget settings, plus each widget's view, to one of three slots. Load a slot to switch back to that setup.

## Using Loopscape

Click the Loopscape tray icon to open the settings window, or right-click it for the menu (its *Settings* item, and each widget's right-click menu, open the same window). Every setting is there, on pages down the left side: Wallpaper, Colors, Playback, Widgets, Options, Look, Profiles and About. Changes apply as you make them; there's no Save button. If Loopscape isn't running, the window still saves your choices, and you see them when it starts. Earlier versions had these settings in a panel drawn by Rainmeter; updating removes it.

To find a setting, type in the **Search settings** box above the pages (or press Ctrl+F). Each page shows how many things on it match, pages with none are dimmed, and every match is marked in yellow; a list with a matching choice inside gets a yellow edge. Enter goes to the next page with a match, and Esc clears the search.

### Pick and rotate styles

- **Pick a style:** Settings → Wallpaper, or the tray menu's *Change wallpaper*. Right-click a style in Settings to leave it out of rotation. *Rotate styles* on the same page switches between rotating and keeping one style.
- **Get more styles:** Settings → Browse lists the styles you haven't downloaded. Point at one to see it move, then *Download* it, or *Download and play*.
- **Rotate day/night:** changes style every hour by default (Settings → Playback → *Change every*). Night styles take over at a set time or from sunset to sunrise. With *Match weather* on, rain brings Rainy window, a clear night brings Halftone moon, and overcast or foggy skies bring clouds.
- **Skip to the next style:** Win+Alt+N, the Now Showing widget, or a widget's right-click menu.

### Battery and performance

- **On battery:** Settings → Playback → *On battery* pauses the animation by default. You can keep it playing or switch to a still image.
- **Pause behind full-screen windows:** the animation pauses while a maximized or fullscreen window covers the desktop.
- **Never pause:** in Settings → Playback and the tray menu; keeps the wallpaper moving on battery and behind maximized or fullscreen windows. It overrides *On battery* and *Pause behind full-screen windows*, and uses more battery. *Pause animation* still works.
- **Video format:** the tray menu's *Video format*. *Automatic* picks the smallest format your graphics chip plays (AV1, then HEVC, then H.264), so the processor stays idle. On a desktop where battery doesn't matter you can pick AV1 for smaller files even if the processor has to decode it. Changing it downloads your styles again in that format. Styles that don't look as good in a format are only published in H.264.
- **Big screens:** the styles are 1080p videos scaled up to fit your screen. On 4K screens the square-pixel styles use sharp 2× scaling, so they look as crisp as on a 1080p screen (`sharpScaling` in Loopscape.ini).

### Other settings

- **Weather location:** Settings → Options → *Weather*. Type a city and press Enter, or use Windows location.
- **Clock format, date format and temperature unit:** Settings → Options.
- **The settings window's font:** Settings → Options → *Window* → *Font*. Choose *Readable (Atkinson)*, the default, or *Retro (Departure Mono)*, with pixel text and dotted Doto headings.
- **The settings window's logo:** Settings → Options → *Window* → *Logo*. When the window opens, the name in the sidebar arrives as falling pixels that settle into the letters, then fades into the look you choose: *Wallpaper ink* (the default) fills it with the playing wallpaper's colors, *Sky window* shows a little sky through it that follows the time of day, and *Still* stays plain. After that, it moves only while the window is in front.
- **Live styles (off by default):** Settings → Playback → *Live-drawn styles* lets styles that support it be drawn live by the graphics chip instead of played from their video: sharp at any size, and the loop never shows a seam. Each live style has a speed slider that changes it as you drag. Its color options work as they do for the video.
- **Start with Windows:** a checkbox in the tray menu (also in Task Manager → Startup apps).
- **Start menu:** *Loopscape* opens the settings window. It also starts the wallpaper again if you quit it from the tray.
- **Advanced settings:** `%USERPROFILE%\Loopscape\Loopscape.ini`. It's commented, and changes apply on their own.

### Update Loopscape

*Update Loopscape* is in the tray menu and in Settings → About.

To hear about new versions without checking yourself, turn on **Settings → About → *Check for updates every week***. Loopscape then tells you from the tray icon when one is out; it installs nothing until you click.

It opens a window that asks GitHub for the newest published release and compares it with your version. If there's a newer one:

1. Press **Update**. Loopscape downloads the release's update installer, `Loopscape-Update-<version>.exe`, which leaves out the videos and is much smaller. Older releases only have the full `Loopscape-Setup-<version>.exe`.
2. Loopscape checks the file against the release's `SHA256SUMS.txt` and the size and version GitHub lists, then runs it. Setup shows only its progress bar.
3. The new Loopscape starts and says it was updated.

The update keeps your settings, where each widget is and which view it shows, your styles and videos (including a `loop.mp4` you replaced) and *Start with Windows*. It adds any settings the new version introduced.

Versions 1.0.0 and older open the [newest release](https://github.com/choco-mazapan/loopscape/releases/latest) instead, so install the next version from there once.

A copy that wasn't installed with the setup program, such as one built from a clone (see [Building from source](#building-from-source)), can't update itself. *Update Loopscape* says so and offers the releases page. If a development build was copied over an installed one, the update window shows its build next to the version.

#### If an update goes wrong

If setup stops partway, it puts the previous program files back and starts the Loopscape that was running again.

Before it changes anything, setup saves a copy of your settings and widget layout in `%LOCALAPPDATA%\Loopscape\upgrade-backup`: `Loopscape.ini`, `Rainmeter.ini`, the widgets' `Settings.inc`, the files in `@Resources\Layout` and each widget's `.ini`. Each upgrade replaces the previous copy.

To repair an installation:

1. Run the newest setup program again, without uninstalling first. It keeps your settings and layout.
2. If a widget's place or settings are still wrong, quit Rainmeter, copy the files back from `upgrade-backup` and start Rainmeter again.

After it has checked once, the tray menu and Settings → About show the result: *Loopscape is up to date* with this PC's version, or what's waiting. The result is from the last time you chose *Update Loopscape*; Loopscape doesn't check by itself.

## Make your own style with Claude

[`skills/loopscape-style`](skills/loopscape-style) is a [Claude skill](https://docs.claude.com/en/docs/agents-and-tools/agent-skills/overview) that turns your own photo or video into a Loopscape style: LED dots, halftone, dither, duotone or pixel art, as a 1920×1080 video that loops without a jump. Ask Claude something like *"make this photo into a Loopscape wallpaper"*. It shows you a few looks, then makes the video and adds it to the tray menu's *Change wallpaper*. I recommend a landscape picture that isn't too detailed, because it makes a better loop.

- **Claude Code** (or the Code tab of the Claude desktop app): copy the `skills\loopscape-style` folder to `%USERPROFILE%\.claude\skills\`. Claude installs what it needs (Python's Pillow and NumPy, and FFmpeg) if they're missing.
- **Claude.ai**: zip the folder and add it under Settings → Capabilities → Skills. It runs in the cloud, so Claude gives you the video and a still image to put in `%USERPROFILE%\Loopscape\styles` yourself.

Your own styles aren't part of *Rotate day/night*; pick them from the tray menu. The dot effects come from [dotfx](https://github.com/thibaud360/dotfx) by Thibaud Francony (MIT license), included in the skill.

## Privacy and what it changes on your PC

Loopscape needs no administrator rights, runs no scripts, and doesn't change your Windows wallpaper settings. It connects to:

- [Open-Meteo](https://open-meteo.com/) for the weather and to look up your city (no account, no API key).
- [BigDataCloud](https://www.bigdatacloud.com/), only if you choose *Windows location*, to name the place.
- GitHub, to download styles you pick, and when you choose *Update Loopscape*.

There's no IP-address location lookup or telemetry. Loopscape looks for a new version only when you choose *Update Loopscape*, unless you turn on **Settings → About → *Check for updates every week***: then it asks GitHub about once a week which version is newest and tells you from the tray icon. It never downloads or installs an update until you choose to.

| What | Where | Removed by uninstall |
|---|---|---|
| The program (Loopscape, its settings window, mpv video player, the live renderer, list of downloadable styles) | `%LOCALAPPDATA%\Programs\Loopscape` | Yes |
| Videos, stills, Loopscape.ini, log | `%USERPROFILE%\Loopscape` | If you choose to |
| Status files Loopscape and the widgets share while they run, weather cache, the last upgrade's backup | `%LOCALAPPDATA%\Loopscape` | Yes |
| The widgets, with your widget settings (`@Resources\Settings.inc`) and where each widget is (`@Resources\Layout`) | `Documents\Rainmeter\Skins\Loopscape` | Yes (your widget settings and layout only if you choose to) |
| Start with Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → `Loopscape` | Yes |
| Start menu item *Loopscape* | Start menu → All apps | Yes |
| Apps list entry | Settings → Apps → Installed apps | Yes |
| Rainmeter (optional) | Installed by its official installer | No, uninstall it separately |

To uninstall, go to Settings → Apps → Loopscape → Uninstall. It asks whether to also delete your videos and settings.

## Building from source

This section is for developers. You don't need any of it to use Loopscape.

### Repository layout

| Path | Contents |
|---|---|
| `wallpaper/` | The Loopscape launcher (`Loopscape/`, one C# file per part: `Program.cs` holds the main loop, `InstallerUpdate.cs` updates an installed copy) and the video and still renderers (`make-loop.ps1`, `styles/`). |
| `rainmeter/Loopscape/` | The Rainmeter skin: Clock, WiFi (the Network widget), NowShowing, SunMoon, Rain, System, Calendar, ViewMenu and SnapGuides, with shared code in `@Resources` (`snap.lua` handles placement and snapping). Versions before 1.1 installed it as `Skins\LaptopInfo`; the installer moves it. Versions before 1.3.1 also installed the old settings panel (`Settings`), which the installer and `sync.ps1` remove. |
| `rainmeter/WeatherFetch.cs`, `rainmeter/WifiInfo.cs` | Helpers the skin calls. |
| `build/` | `build.ps1` compiles everything with the C# compiler built into Windows (.NET Framework 4.x). `stage.ps1` and `make-styles-release.ps1` prepare a release. |
| `installer/` | The [Inno Setup](https://jrsoftware.org/isinfo.php) script (`Loopscape.iss`) and the list of downloadable styles with their checksums. |
| `skills/loopscape-style/` | The Claude skill for making your own styles (`make_style.py`, with dotfx's `dotfx.py`). |
| `sync.ps1` | Installs your working copy on this PC: it rebuilds what changed, copies the skin and restarts Loopscape. See below. |

### Run from a clone

Clone the repository and run `.\sync.ps1`. To update, run `git pull` and then `.\sync.ps1` again. It works on a PC with the setup program's copy too, and then updates that copy. Each run:

- builds Loopscape.exe, WeatherFetch.exe and WifiInfo.exe with `build\build.ps1` when their source is newer than the copy in use (`-RebuildLoopscape` always rebuilds Loopscape.exe)
- copies the skin's tracked files and the helpers it just built to `Documents\Rainmeter\Skins\Loopscape`. It never replaces your `Settings.inc`, the widget layouts in `@Resources\Layout` or the bundled fonts
- restarts this Windows session's Loopscape, which adds the settings the new version introduced to `Loopscape.ini` and `Settings.inc` and creates `Loopscape.ini` if it's missing
- refreshes the open widgets

`.\sync.ps1 -DryRun` lists what it would change and changes nothing.

### Settings and layout files

The skin ships defaults; your choices live in files that installs and `sync.ps1` never replace:

- `@Resources\Settings.inc` holds the widget choices made in the settings window (`wallpaper\Settings`, built as `LoopscapeSettings.exe`). The window sends each change to Loopscape, which writes the file; it writes the file itself only while Loopscape isn't running. `Loopscape.exe` adds the keys a newer version introduced, with their comments, and never changes a value: at every start, and when the installer or `sync.ps1` runs `Loopscape.exe --merge-settings`. The templates it adds them from (`wallpaper\Loopscape.ini` and `rainmeter\Loopscape\@Resources\Settings.inc`) are compiled into it (`DefaultSettings.cs`).
- `@Resources\Layout\<widget>.inc` holds each widget's view and place (`View`, `SnapAttach`, `SnapPlace`, `SnapSize`). Each skin includes its layout file at the end of `[Variables]`, so the saved values override the defaults in its `.ini`, and `snap.lua` writes there. Versions 1.1 and older kept these values in each widget's `.ini`; the installer and `sync.ps1` move them over once.

### Checks

Every pull request and every push to `main` runs the [check workflow](.github/workflows/check.yml). It compiles the programs with `build\build.ps1`, parses every PowerShell script, and parses every Lua script (with Lua 5.1, the version Rainmeter runs) and every Python script in the skill.

### Render the videos

Rendering needs [FFmpeg](https://ffmpeg.org/) with libx265, libsvtav1 and libvmaf (`winget install Gyan.FFmpeg`, the full build). The loop goes to `%USERPROFILE%\Loopscape`; each style is rendered once and encoded as H.264, HEVC and AV1 into `build\videos`:

```powershell
.\wallpaper\make-loop.ps1
.\wallpaper\styles\build-styles.ps1
```

HEVC and AV1 files are kept only if they're at least 15% smaller than H.264 and score within 1 VMAF point of it against a lossless render (`-MinSaving`, `-MaxVmafLoss`; results in `build\videos\quality.txt`). A full render takes about 2 hours of CPU time. `build-styles.ps1 -Styles riso,shore` renders only some styles, and `-Preview` renders one still per style. `wallpaper\styles\make-stills.ps1` renders PNG stills to use as a normal Windows background.

### Make a release

If the styles changed (new or re-rendered videos or stills):

1. Run `build\make-styles-release.ps1 -Tag styles-v<n>` with a new tag.
2. Make a `styles-v<n>` release from `build\styles-release` with **Set as the latest release** turned off (`gh release create styles-v<n> build\styles-release\* --latest=false`), so the README's download link keeps pointing at the installer.
3. Commit `installer\styles.json` and `installer\styles-SHA256SUMS.txt`.

Then push a `v*` tag on `main`, such as `git tag v1.1.0 && git push origin v1.1.0`. The [release workflow](.github/workflows/release.yml) builds both installers, the full `Loopscape-Setup-<version>.exe` and the smaller `Loopscape-Update-<version>.exe` (`iscc /DUpdateOnly`, which only installs over an existing Loopscape), and makes a draft release with them, `SHA256SUMS.txt` and notes listing the pull requests since the previous `v*` release. Look it over, add a `## Highlights` list above What's Changed (Update Loopscape shows it to people; without one it shows the pull requests' titles), and publish it; it then becomes the latest release.

## License

[MIT](LICENSE). The bundled fonts, Space Grotesk, Geist Pixel, Atkinson Hyperlegible Next, Doto and Departure Mono, keep their own licenses (see `rainmeter/Loopscape/@Resources/Fonts`). Third-party components are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
