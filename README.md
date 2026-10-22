# ASUS 20th LCD Reactor

Your own software for the screens on ASUS's **ROG Edition 20** hardware: the two AMOLED panels on the
**ROG Ryujin 360 Edition 20** AIO and the curved panel on the **ROG Astral RTX 5090 Edition 20**.
No ASUS InfoHub, no Armoury Crate. A small Windows app reads your sensors, draws live dashboards on the
GPU you're not using, and streams them to all three screens over USB.

<p align="center">
  <img src="docs/rog-edition-20/monitor-gpu.jpg" width="880" alt="System monitor on the Astral RTX 5090 panel">
</p>
<p align="center">
  <img src="docs/rog-edition-20/monitor-aio.jpg" width="880" alt="System monitor on the two Ryujin 360 AIO screens">
</p>
<p align="center"><sub>The system monitor with live readings. Top: the Astral RTX 5090 panel. Bottom: the Ryujin AIO's two screens, top above bottom.</sub></p>

- **A gallery of scenes.** A practical system monitor (above), a **game mode** that switches in
  automatically when a game is in the foreground, and a [dozen more](#scene-gallery): thermals, power flow,
  network, a CPU-thread heat map, a living cooling loop, a GT instrument cluster, an oscilloscope, an aurora,
  a radar, and 3D scenes rendered in Godot on the integrated GPU. Playlists rotate them per screen.
- **Driven by your hardware.** CPU, GPU, fans, pump, memory, drives and network through
  [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (via the
  [PawnIO](https://github.com/namazso/PawnIO) driver), plus frame timing from Intel's
  [PresentMon](https://github.com/GameTechDev/PresentMon).
- **Kind to OLEDs.** Slow pixel shifting, black screens when the PC is locked, asleep or idle, and brightness
  that follows daylight.
- **Cheap to run.** Drawing runs on the Ryzen's integrated Radeon GPU (Direct3D 12) and JPEG encoding on
  libjpeg-turbo, about a third of one CPU core for all three screens. The RTX 5090 is never touched.

> This grew out of [icue-link-lcd-reactor](README-icue-link.md), the Linux displays for Corsair's
> iCUE LINK LCD, which live in `c/` and `python/`. The ASUS app is in [`windows/Rog20Monitor`](windows/Rog20Monitor).

---

## Screenshots

All three scenes, captured from the app's own renderer. The AIO pair is shown stacked, top screen
first, the way it sits on the pump.

| | Astral RTX 5090 panel | Ryujin 360 AIO (top + bottom) |
|---|---|---|
| **Monitor** | <img src="docs/rog-edition-20/monitor-gpu.jpg" width="380"> | <img src="docs/rog-edition-20/monitor-aio.jpg" width="380"> |
| **Game** | <img src="docs/rog-edition-20/game-gpu.jpg" width="380"> | <img src="docs/rog-edition-20/game-aio.jpg" width="380"> |
| **Theme** | <img src="docs/rog-edition-20/theme-gpu.jpg" width="380"> | <img src="docs/rog-edition-20/theme-aio.jpg" width="380"> |

- **Monitor** shows GPU temperature, memory junction, power, load, clocks, VRAM and fans on the 5090
  panel. The AIO shows the CPU (per-CCD temperatures, power, load, clock, all 32 threads), pump and
  radiator fans, memory with DIMM temperatures, NVMe temperatures, network and the time.
- **Game** shows FPS, 1% low, frame-time graph, GPU busy, CPU- vs GPU-bound, busiest thread, FPS
  history, latency and frame pacing.
- **Theme** is a gold instrument dial centred on the seam between the two AIO screens: a rotating tick
  bezel, one fine radial bar per CPU thread that grows with its load, and a temperature arc that turns red
  when the CPU runs hot. The gap between the screens becomes the dial's divider, with CPU temperature above
  it and package power below it. The 5090 gets gold warp streaks whose speed follows GPU load.

## Scene gallery

Scenes are made for the hardware they sit on: the **ROG Astral RTX 5090** panel gets GPU scenes, the
**Ryujin 360 AIO** (the CPU cooler, two stacked screens with a gap between them) gets CPU and cooler scenes,
and system-wide scenes draw both. Animated at the half resolution the screens are fed, rendered with
synthetic sensor data by [`docs/make-scene-gifs.ps1`](docs/make-scene-gifs.ps1). Pick them in the control
app's gallery or playlists.

### RTX 5090 panel

| Scene | |
|---|---|
| **Blackwell**: a live GB202 die diagram: SM array lit by 3D load, GDDR7 PHYs, L2, NVENC/NVDEC, copy engines and PCIe 5.0 | <img src="docs/scenes/blackwell-gpu.gif" width="420"> |
| **VRAM**: 16 GDDR7 packages around the die filling with use, tinted by junction temperature, traffic on the traces | <img src="docs/scenes/vram-gpu.gif" width="420"> |
| **Boost**: the live voltage/frequency curve building up over time, power limit and temperature, and a best guess at what's holding the clocks back | <img src="docs/scenes/boost-gpu.gif" width="420"> |
| **Engines**: 3D, memory controller, NVENC, NVDEC, copy and bus load, and a PCIe 5.0 x16 link panel, for streamers and creators | <img src="docs/scenes/engines-gpu.gif" width="420"> |
| **Astral Cooling**: the card's three fans at real relative speeds (the middle one counter-rotating), duty, 0 dB mode, and a GPU "keeping up?" verdict | <img src="docs/scenes/astral-cooling-gpu.gif" width="420"> |

### Ryujin 360 AIO (top screen above bottom)

| Scene | | Scene | |
|---|---|---|---|
| **Ryzen**: the 9950X3D2 package, CCD1 on top and CCD2 below with V-Cache, per-core load and power, the I/O die | <img src="docs/scenes/ryzen-aio.gif" width="230"> | **Core Power**: per-core power and voltage for all 16 cores | <img src="docs/scenes/core-power-aio.gif" width="230"> |
| **Threads**: all 32 threads as a scrolling heat map, grouped by core | <img src="docs/scenes/threads-aio.gif" width="230"> | **Cooling**: the Ryujin's pump and fans at real relative speeds with duty, and a "keeping up?" verdict with heat vs fan-effort history | <img src="docs/scenes/cooling-aio.gif" width="230"> |
| **Memory**: the four DIMMs in their slots, each tinted by its own temperature, filling with use | <img src="docs/scenes/memory-aio.gif" width="230"> | **Hourglass**: CPU above, GPU below, the gap between the screens is the neck; GPU-bound, CPU-bound or balanced at a glance | <img src="docs/scenes/hourglass-aio.gif" width="230"> |

### Both screens

| Scene | Astral RTX 5090 panel | Ryujin 360 AIO |
|---|---|---|
| **Thermals**: every temperature as a thermometer, the one closest to its limit highlighted, 2-minute peaks | <img src="docs/scenes/thermals-gpu.gif" width="360"> | <img src="docs/scenes/thermals-aio.gif" width="230"> |
| **Power**: watts flowing from the PSU into CPU and GPU, total draw, session energy | <img src="docs/scenes/power-gpu.gif" width="360"> | <img src="docs/scenes/power-aio.gif" width="230"> |
| **Network**: download above, upload below the seam, 2 minutes, auto-scaled | <img src="docs/scenes/network-gpu.gif" width="360"> | <img src="docs/scenes/network-aio.gif" width="230"> |
| **Cluster**: a GT instrument cluster with eased needles and an ignition sweep | <img src="docs/scenes/cluster-gpu.gif" width="360"> | <img src="docs/scenes/cluster-aio.gif" width="230"> |
| **Scope**: a four-channel oscilloscope with a sweeping beam and a CPU-vs-GPU XY plot | <img src="docs/scenes/scope-gpu.gif" width="360"> | <img src="docs/scenes/scope-aio.gif" width="230"> |
| **Glance**: just the numbers that matter, readable across the room, almost no lit pixels | <img src="docs/scenes/glance-gpu.gif" width="360"> | <img src="docs/scenes/glance-aio.gif" width="230"> |
| **Aurora**: curtains of light whose motion follows load and colour follows temperature | <img src="docs/scenes/aurora-gpu.gif" width="360"> | <img src="docs/scenes/aurora-aio.gif" width="230"> |
| **Radar**: every component as a contact; distance from the centre is how stressed it is | <img src="docs/scenes/radar-gpu.gif" width="360"> | <img src="docs/scenes/radar-aio.gif" width="230"> |

### 3D, rendered in Godot on the Radeon iGPU

| Scene | |
|---|---|
| **Reactor** (both): a gold energy core in spinning containment rings; power drives the glow, load the lightning, heat tints it red | <img src="docs/scenes/reactor3d-gpu.gif" width="420"><br><img src="docs/scenes/reactor3d-aio.gif" width="230"> |
| **Astral** (5090): the card itself in a slow hero drift, fans at their real speeds, fin glow and heat shimmer with temperature | <img src="docs/scenes/astral3d-gpu.gif" width="420"> |
| **Galaxy** (5090): a spiral of 52,000 particles turning with GPU load, star colour by temperature, jets while a game runs | <img src="docs/scenes/galaxy-gpu.gif" width="420"> |
| **Silicon City** (AIO): one tower per thread, two districts for the two CCDs, traffic with total load | <img src="docs/scenes/city-aio.gif" width="230"> |
| **Coolant Loop** (AIO): a 3D cutaway of the Ryujin loop, coolant colour by CPU temperature, fans and pump at real speeds | <img src="docs/scenes/coolant3d-aio.gif" width="230"> |

### Memes (still driven by real sensors)

Original art drawn in code; the catchphrases are the internet's. The numbers are always the real ones.

| 5090 panel | |
|---|---|
| **Over 9000**: a power-level scanner (board watts × 20, calibrated against absolutely nothing) that cracks when it passes 9000 | <img src="docs/scenes/meme-9000-gpu.gif" width="420"> |
| **Can It Run Crysis?**: an answer engine scans load, clock, VRAM, temperature and headroom and stamps a verdict; in game, "it's running *that* at 139 fps. So… yes." | <img src="docs/scenes/meme-crysis-gpu.gif" width="420"> |
| **Spicy Connector**: a nervous 12V-2x6 plug glowing with board power, a spice-o-meter and a pre-flight checklist (board power only, not a connector sensor) | <img src="docs/scenes/meme-connector-gpu.gif" width="420"> |
| **Unlimited Power**: lightning that grows with % of the power limit until "UNLIMITED POWER!!!" (it is, in fact, limited) | <img src="docs/scenes/meme-power-gpu.gif" width="420"> |
| **RGB = More FPS**: the rainbow speeds up with load and adds a scientifically verified bonus to your frame rate | <img src="docs/scenes/meme-rgb-gpu.gif" width="420"> |

| Ryujin AIO | | | |
|---|---|---|---|
| **This Is Fine**: a mug in a bowler hat, sipping coffee while the room burns with CPU temperature | <img src="docs/scenes/meme-fine-aio.gif" width="230"> | **Download More RAM**: a retro download dialog fetching RAM from the cloud, urged on by real memory use | <img src="docs/scenes/meme-ram-aio.gif" width="230"> |
| **Stonks**: $CPU as a candlestick chart, analyst ratings and a STONKS / NOT STONKS verdict | <img src="docs/scenes/meme-stonks-aio.gif" width="230"> | **Task Failed Successfully**: absurd error dialogs built from live readings, clicked away one by one | <img src="docs/scenes/meme-errors-aio.gif" width="230"> |
| **Fans Go Brrr**: the pump and radiator fans as cartoon machines; the BRRR is the gauge | <img src="docs/scenes/meme-brrr-aio.gif" width="230"> | | |

## Hardware

Each screen is a small Android 13 computer (Rockchip RK3562, 2240x1080 at 60 Hz, 320 dpi) that shows up
on USB as a HID + ADB composite device.

| Screen | USB ID | How the app finds it |
|---|---|---|
| ROG Astral RTX 5090 Edition 20 | `0B05:1E5A` | product ID |
| Ryujin 360 Edition 20, top | `0B05:1E2C` | product string `HID Interface USB2` |
| Ryujin 360 Edition 20, bottom | `0B05:1E2C` | product string `HID Interface USB1` |

The panels are AMOLED: the Astral's spec sheet says so, and every screen's kernel loads an
`oled_backlight` driver.

## Setup (Windows 11)

1. **Uninstall ASUS InfoHub** (or at least quit it). Two programs streaming to the same screen garble
   every frame, and InfoHub can leave an orphaned PresentMon trace session behind (see Troubleshooting).
2. **Install the prerequisites:**
   ```powershell
   winget install --id Microsoft.DotNet.SDK.10
   winget install --id namazso.PawnIO
   winget install --id Intel.PresentMon.Console
   ```
3. **Build and run as administrator.** PawnIO and PresentMon need admin rights, and the app's manifest asks for them.
   ```powershell
   cd windows\Rog20Monitor
   dotnet build -c Release
   .\bin\Release\net10.0\Rog20Monitor.exe
   ```
   It finds the screens by itself and logs what it's doing:
   ```
   renderer: GPU (Direct3D 12 on AMD Radeon(TM) Graphics, vendor 0x1002, ...)
   jpeg encoder: libjpeg-turbo (TurboJPEG)
   brightness: day 100, night 30; sunrise 07:59, sunset 18:59
   [gpu] connected (TC26051100103730)
   [aio-top] connected (TC26051100102975)
   [aio-bottom] connected (TC26051100107886)
   21:41:15 game mode: Crimson Desert
   ```

Only one instance can drive the screens at a time; a second one exits with a message rather than
corrupting the picture.

### Options

| Option | Default | |
|---|---|---|
| `--idle monitor\|theme\|cycle` | `cycle` | What to show when no game runs; `cycle` alternates every 30 s (overrides the playlists) |
| `--scale S` | `0.5` | Frame size relative to 2240x1080 (see [Why half resolution](#why-half-resolution)) |
| `--fps N` | `24` | Frames per second per screen |
| `--poll MS` | `250` | Sensor poll interval |
| `--brightness-day N` / `--brightness-night N` | `100` / `30` | Brightness 0-100, faded around sunrise and sunset |
| `--off-after MIN` | `0` | Screens also go dark after this long without keyboard/mouse input; `0` = off. They always go dark while Windows has the monitor off, and while the PC is locked or asleep |
| `--render gpu\|cpu` | `gpu` | Draw on the AMD iGPU (falls back to CPU if it's unavailable) |
| `--jpeg turbo\|skia` | `turbo` | JPEG encoder |
| `--native` | off | Let screens running the Rog20Screen app draw for themselves (shelved, see below; `--apk PATH` overrides the bundled APK) |
| `--preview DIR` | | Render every screen once to `DIR` as JPEG and exit |
| `--preview-scene ID DIR` | | Render one scene to `DIR` as full-resolution PNGs and exit; `--preview-anim SECS` adds a frame sequence (see [Adding a scene](#adding-a-scene)) |
| `--bench SECS` | | Run everything except the screens and report CPU time per component |
| `--frames-debug` | | Print what PresentMon sees (frames per second, present mode and "looks like a game" per process) and which window is in the foreground; use it when game mode doesn't trigger |
| `--list-sensors` | | Print every sensor LibreHardwareMonitor finds and exit |
| `--send SCREEN CMD JSON` | | Send one command to one screen (`gpu`, `aio-top`, `aio-bottom`) and exit |
| `--settings PATH` | `%AppData%\Rog20Monitor\settings.json` | Settings written by the control app; flags above that you pass explicitly win over it |
| `--background` | | No console window; log to `%LocalAppData%\Rog20Monitor\engine.log` (what the scheduled task uses) |
| `--quit` | | Ask the running engine to exit cleanly and wait for it. Use this instead of killing it: a kill mid-frame can wedge an AIO screen until its USB cable is replugged |

For tests, `ROG20_NO_HID=1` hides every screen and `ROG20_DEMO=1` (or `game`) replaces the sensors and
PresentMon with synthetic readings; `--bench SECS` with both runs the whole engine, control channel included,
without touching any hardware. `ROG20_SETTINGS=PATH` points the engine (and the control app) at another
settings file; a test instance should always set it so it can't read or write the real one.

### What decides the scene

Each target (`gpu`, `aio`) picks its scene in this order, first match wins:

1. **Screens dark**: the PC is locked or asleep, Windows turned the monitor off, or `offAfterMinutes` of idle has passed. Black.
2. **A timed "show now"** from the control app. Ends by itself, never survives a restart.
3. **A pin**: a "show now" with no end ("pin one scene" in the Playlists page). Kept across engine restarts and
   reboots in `pins.json` next to `settings.json` (the engine owns that file; "resume" clears it). Skipped when
   the screen's `gameBeatsPin` is on and a game is in front.
4. **Game mode**: a game is in the foreground and the screen's `gameAuto` is on.
5. **The playlist**, by the wall clock.

A pin beats game mode unless `gameBeatsPin` is on, which is why "game mode doesn't trigger" on a pinned screen
is expected (see Troubleshooting).

### settings.json

The control app writes `%AppData%\Rog20Monitor\settings.json`; the engine reloads it within a second, and
a missing file means the defaults below. Hand edits work too (comments and trailing commas are fine, bad
values are clamped, a file that doesn't parse is ignored and the error shows in the app).

| Field | Default | |
|---|---|---|
| `gpu`, `aio` | | Per screen (the AIO's two halves share one): see below |
| `gpu.playlist`, `aio.playlist` | monitor 30 s, then `warp` (GPU) or `dial` (AIO) 30 s | List of `{ "scene": id, "seconds": 3-86400, "enabled": true }`, played by the wall clock |
| `gpu.gameAuto`, `aio.gameAuto` | `true` | Switch to the game scene while a game is in front |
| `gpu.gameBeatsPin`, `aio.gameBeatsPin` | `false` | Let game mode replace a pinned scene (needs `gameAuto`) |
| `brightnessDay`, `brightnessNight` | `100`, `30` | 0-100, faded around sunrise and sunset |
| `offAfterMinutes` | `0` | Idle minutes before the screens go dark; `0` = only with the monitor, lock or sleep |
| `fps` | `24` | 1-30, per screen |
| `scale` | `0.5` | 0.25-1, frame size relative to 2240x1080. Applies after an engine restart |
| `native` | `false` | Screens draw for themselves. Applies after an engine restart |
| `pixelShift` | `true` | The slow ±14 px OLED shift |

Command-line flags that you pass explicitly win over the file (the app lists them as overrides).

The daylight schedule is a static sunrise/sunset table for **Kokomo, Indiana**
([`Daylight.cs`](windows/Rog20Monitor/Daylight.cs)), in Eastern Standard Time with DST applied at
lookup. Swap in your own city's numbers if you live elsewhere.

## Control app

`windows/Rog20Control` is a Windows app for the engine: live previews of all three screens, a gallery of
every scene, a playlist per screen, settings, and the engine's status and log. It runs without admin and lives
in the notification area.

<p align="center">
  <img src="docs/rog-edition-20/control-live.png" width="880" alt="Rog20 Control: live previews">
</p>

| | |
|---|---|
| <img src="docs/rog-edition-20/control-scenes.png" width="430"> | <img src="docs/rog-edition-20/control-playlists.png" width="430"> |

```powershell
cd windows\Rog20Control
dotnet build -c Release
.\bin\Release\net10.0-windows\Rog20Control.exe
```

- **Live** draws each screen in-process with the same Rog20.Core scenes, from the very `ScreenUpdate` lines the
  engine streams, so the previews match the hardware. "Show now" puts any scene on a screen for a while.
- **Scenes** lists every registered scene with live thumbnails; **Playlists** rotates scenes per screen (the
  AIO halves always share one), each with its own game-mode switch. Clicking a row switches to it now; pinning
  a scene turns the playlist off for that screen.
- **Settings** are saved to `%AppData%\Rog20Monitor\settings.json`; the engine reloads the file within a second.
  Scale and native rendering apply when the engine restarts. Without a settings file the engine behaves as
  before: monitor and theme alternating every 30 s, game mode on.
- **Start with Windows** registers the engine as the scheduled task `Rog20Monitor` (at logon, highest
  privileges, `--background`), which takes one UAC prompt; the app itself starts from the Run key.

On the author's PC the engine runs from that scheduled task (streaming, the default), the control app has a
desktop shortcut, Windows never sleeps on AC power, and the monitor keeps its own sleep timeout: the screens
go dark whenever Windows turns the monitor off and come back with it.

Rendering on the screens themselves (full resolution, 60 fps, `--native`) was built and is shelved for now;
see [`android/README.md`](android/README.md) for what works, how the screens were put back to stock, and the
open ADB problem.

The app talks to the engine over the named pipe `\\.\pipe\Rog20Monitor.Control`, one JSON line per message
(`Control.cs`). The pipe only admits the same user, so the elevated engine can take commands from the
unelevated app without opening anything to other accounts or the network.

| Direction | `type` | |
|---|---|---|
| Engine to app | `hello` | Once on connect: engine status plus the recent log |
| | `log` | One line of engine output |
| | `status` | Every second: version, screens found, CPU use, the game, brightness, and per target the scene, its source (`playlist`, `game`, `override`, `off`) and seconds left |
| | `update` | Per target at every sensor read: the exact `ScreenUpdate` line the previews draw from |
| App to engine | `show` | `target`, `scene`, `seconds`: that scene for a while; `seconds` 0 pins it |
| | `goto` | `target`, `index`: jump to a playlist entry (clears any override) |
| | `resume` | `target` (or all): drop the override or pin, back to the playlist |
| | `reload` | Re-read `settings.json` now |
| | `quit` | Exit cleanly (what `--quit` sends) |

The app's own checks run with `ROG20_DEMO=1 Rog20Control --selftest OUT.txt [--task NAME]`: scene registry and
drawing, playlists, settings (including `gameBeatsPin`), the scene-priority rule, duration parsing and the
scheduled-task XML, written as PASS/FAIL lines to `OUT.txt` with the failure count as the exit code. It needs
no screens and no engine; `--task` also registers and deletes a throwaway scheduled task of that name.

### Adding a scene

A scene is one class in `shared/Rog20.Core` (see [`Scenes/ClockScene.cs`](shared/Rog20.Core/Scenes/ClockScene.cs)):

1. Implement `IScene`: a stable `Id`, a `Name`, a one-line `Description`, the `Targets` it supports
   (`Gpu`, `Aio` or `Both`), and `DrawGpu` (2240x1080) and/or `DrawAio` (2240x2160, top screen above bottom).
   Use the `Gfx` palette and helpers and keep text at 44 px or larger.
2. Build. `SceneRegistry` finds the class by reflection: the engine can play it (`settings.json`, "Show now"),
   the screen app can draw it, and the control app lists it in the gallery and the playlist editor.
3. Preview it without any screens (synthetic sensors, no admin):
   `ROG20_DEMO=1 ROG20_NO_HID=1 Rog20Monitor --preview-scene <id> <dir>` writes full-resolution PNGs of both
   targets at 0, 1 and 2.5 s; add `--preview-anim 5` for a frame sequence, or run
   `docs\make-scene-gifs.ps1 <id>` for the README's PNG and GIF.

#### Godot scenes (3D on the iGPU)

A scene can also be a [Godot](https://godotengine.org) 4 project: copy `godot/_template` to `godot/<name>`,
write `build(size)` and `update(delta, readings)` in its `scene.gd`, and add a three-line `GodotScene`
subclass naming the folder. The engine (`GodotHost.cs`) runs the project only while its scene is on screen,
on the Radeon iGPU only (the template refuses any other adapter), at the streamed resolution; it sends the
readings as JSON lines and gets JPEG frames back over a localhost socket. `--preview-scene` works for Godot
scenes too (set `ROG20_GODOT_PROJECTS` to the `godot` folder when the engine is built elsewhere), and the
template has an offline mode: `-- --size=1120x1080 --png=<dir> --frames=4`.

## How it works

```mermaid
flowchart LR
    subgraph PC[Windows PC]
        LHM[LibreHardwareMonitor<br/>via PawnIO] --> State
        PM[PresentMon<br/>ETW frame times] --> State
        State[smoothed state<br/>+ 2 min history] --> Draw[Skia scenes<br/>on Radeon iGPU]
        Draw --> JPEG[libjpeg-turbo<br/>1120x540 JPEG]
    end
    JPEG -- "1024-byte HID reports<br/>(0x5C image chunks)" --> S1[5090 panel]
    JPEG --> S2[AIO top]
    JPEG --> S3[AIO bottom]
    PC -- "0x5A commands<br/>(brightness)" --> S1
```

The screens don't know about sensors at all. Like InfoHub, the app draws the whole dashboard on the PC and
sends it as a picture; the screen decodes the JPEG and shows it full screen. The two AIO screens are drawn
as one 2240x2160 canvas and split, so artwork can cross the seam.

| Path | What happens |
|---|---|
| Sensors | 4 reads/s for CPU, GPU, fans and memory; drive temperatures every 5 s; values smoothed so numbers don't jitter |
| Game detection | The foreground process becomes "the game" once it presents at least 20 fps **and** looks like a game: Windows already lists it as one (Game Bar's `HKCU\System\GameConfigStore`), it's installed in a game store's library (Steam, Epic, GOG, Xbox, EA, Ubisoft, ...), or it owns the display (PresentMon `Hardware: Independent/Legacy Flip`, i.e. fullscreen or borderless). That keeps continuously animating desktop apps such as Fan Control (and a short list of browsers, Discord, Explorer and the like) out. Exe paths are read without opening the process, so anti-cheat games count too. It stays the game until it has been unfocused or idle for 3 s. Needs PresentMon and admin rights; a pinned scene still wins unless `gameBeatsPin` is on |
| OLED care | Every frame is offset along a slow ±14 px Lissajous path; locked, asleep or idle means black frames plus brightness 0 |
| Rendering | Skia on Direct3D 12, restricted to the AMD adapter (vendor `0x1002`), with CPU fallback |

### Why half resolution

Each screen decodes JPEGs on its own small ARM chip, and HomeUI drops any frame that arrives while it's
still decoding the previous one. Measured with `dumpsys SurfaceFlinger` on the devices:

| Frame size | 5090 panel | AIO top | AIO bottom |
|---|---|---|---|
| 2240x1080 (1.0) | 8.8 fps | 7.4 | 7.4 |
| 1680x810 (0.75) | 13.2 fps | 11.3 | 11.3 |
| 1344x648 (0.6) | 23.1 fps | 15.6 | 15.6 |
| **1120x540 (0.5)** | **22.7 fps** | **22.7** | **23.1** |

At half size every frame that's sent is displayed, which is also what InfoHub does. The USB link itself
manages about 4 MB/s per screen, so it isn't the bottleneck.

### Performance

At the defaults, the whole app uses about **36% of one core** (roughly 1% of a 16-core Ryzen) for three
screens at 21 fps, animated themes and frame tracking included. The `--bench` profiler showed where it went
before and after moving work off the CPU:

| | CPU raster + Skia JPEG | Radeon iGPU + libjpeg-turbo |
|---|---|---|
| Drawing | 24% | 8% |
| JPEG encoding | 34% | 5% |
| Whole process (monitor scene) | 65% | 23% |

## The protocol

Everything here was worked out by reverse engineering ASUS InfoHub 1.0.2, decompiling the HomeUI app that
runs on the screens, and capturing USB traffic with USBPcap. The full write-up is in
[`windows/PROTOCOL.md`](windows/PROTOCOL.md).

### Image frames (`0x5C`)

A frame is a JPEG split into 1024-byte HID output reports on endpoint `0x01`. There's no report ID on the
wire (with hidapi, write a leading `0x00`), no handshake and no acknowledgement:

| Offset | Field |
|---|---|
| 0 | `0x5C` |
| 1-2 | big-endian payload length + 21 |
| 3 | counter (ignored by the screen) |
| 4-5 | big-endian chunk count |
| 6-7 | big-endian chunk index |
| 8 | `0x01` |
| 9-23 | zero |
| 24.. | up to 1000 bytes of JPEG, last chunk zero-padded |

The screen shows the image when the last chunk arrives. If no frame arrives for 5 seconds, it falls back to
its built-in standby video (or black, depending on its `displayInSleep` setting).

### Commands (`0x5A`)

```
5A | len_hi len_lo | escaped(payload) | escaped(checksum) | 5A        (zero-padded to 1024)
len      = payload length + 5
checksum = (len_hi + len_lo + sum(payload)) & 0xFF
escaping = 5A -> 5B 01, 5B -> 5B 02   (payload and checksum only; the length is NOT escaped)
payload  = "POST <cmd> 1\r\nSeqNumber=N\r\nDate=<ms>\r\nContentType=json\r\nContentLength=n\r\n\r\n<json>"
reply    = "1 200|400\r\nAckNumber=N+1\r\n...\r\n\r\n<json>"
```

| Command | Body | Effect |
|---|---|---|
| `brightness` | `{"value":0-100}` | Panel brightness (used by the app) |
| `conn` | | Device info: versions, serial, brightness, rotation |
| `waterBlockScreen` | `{"enable":bool}` | Screen on/off (persisted) |
| `displayInSleep` | `{"enable":bool}` | Standby video vs. black when frames stop (persisted) |
| `power` | `{"event":"suspend\|resume\|lock-screen\|unlock-screen\|shutdown"}` | PC power state |
| `realtimeDisplay` | `{"enable":true}` | Accepted, does nothing |
| `transported`, `upgrade` | | Firmware install. Not used here; InfoHub's updater handles it. |

> [!WARNING]
> **The length bytes aren't escaped.** If a command's total length is 90 or 91 bytes, one length byte
> equals `0x5A` or `0x5B` and the screen's parser reads it as a frame marker. HomeUI then crashes
> (`ArrayIndexOutOfBoundsException` in `HidDataConvert.getDataByFrame`), and on these firmwares that can
> take the whole screen down with a **kernel panic** in the HID gadget driver (`list_del corruption` in
> `cd_forget`), which reboots it. Whether it happens depends on how long the sequence number and timestamp
> are, so it looks random. The app pads the JSON body with a space until neither length byte is a marker.

## Reverse-engineering notes

- **The screens run Android.** Each one runs a Rockchip Android 13 build (`cm30`, firmware V1.0.6 to V1.0.8)
  with ADB enabled over USB. The display app is `com.baiyi.homeui.hshomeui`; it reads `/dev/hidg0`, shows
  the received image in a full-screen `ImageView`, and plays `/system/media/video/standby.mp4` when frames
  stop.
- **What the AIO firmware zips contain.** ASUS ships one 1.29 GB bundle with an `S1` and an `S2` zip.
  They're full Android OTA images, one for each AIO screen; the only real difference between them is each
  screen's half of the standby/boot animation. InfoHub pushes each zip over ADB to `/sdcard/update.zip`
  and triggers Rockchip's `RKUpdateService`.
- **Where InfoHub's sensor data comes from.** It renders on the PC from HWiNFO's SDK (bundled as
  `BYMonitor64.dll`), GPU Tweak III shared memory (`Global\GT3_ThirdParty_Data_V1`) and PresentMon. Video
  "uploads" are just played on the PC and streamed frame by frame like everything else.
- **The PSU's screen is separate.** The ROG Thor 3000W Edition 20's OLED is fed by the PSU itself; InfoHub
  has no support for it.

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| Garbled or flickering frames | Two programs are streaming (InfoHub, or a second copy of this app). Quit the other one. |
| Game mode does not trigger | Check in order. (1) A scene is **pinned** on that screen (the Live page's source chip says so): a pin beats game mode, so unpin it or turn on `gameBeatsPin`; a timed "show now" always wins while it runs. (2) The screen's `gameAuto` is off. (3) PresentMon isn't installed (`winget install Intel.PresentMon.Console`; the engine log says "PresentMon not found"). (4) The engine isn't elevated: PresentMon's ETW trace needs admin. (5) The game isn't detected as one: run `Rog20Monitor --frames-debug` with the game focused and look for >= 20 frames in the last second and `looks like a game: True` (borderless or fullscreen, or installed in a store library). Windowed games from outside a store may need to be added to Game Bar's list. |
| Game mode never triggers; PresentMon reports thousands of lost ETW events | An orphaned trace session is holding the providers. `logman query -ets` lists them; `logman stop PresentMon -ets` removed the one InfoHub left behind. The app cleans up its own session and restarts PresentMon if it dies. |
| A screen shows `offline` in `adb devices` or stops responding | Unplug the AIO's USB cable for 10 s and plug it back in. |
| Fan or pump RPM shows `--` | LibreHardwareMonitor doesn't name this board's Nuvoton NCT6701D yet. The pump is mapped to `Fan #6` and the radiator fans to `Fan #2`/`#3` in [`Sensors.cs`](windows/Rog20Monitor/Sensors.cs); adjust for your board. |

## License

[MIT](LICENSE).

## Disclaimer

Unofficial and not affiliated with ASUS. It only uses the screens' own USB interface the way InfoHub does,
and it never flashes anything, but you're poking at hardware with reverse-engineered protocols. The OLED
safeguards reduce burn-in risk; they don't remove it.
