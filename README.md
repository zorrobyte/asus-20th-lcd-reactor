# ASUS 20th LCD Reactor

Your own software for ASUS's **ROG Edition 20** hardware, in one Windows app:

- **Screens.** Live dashboards on the curved panel of the **ROG Astral RTX 5090 Edition 20** and the two
  AMOLED screens of the **ROG Ryujin 360 Edition 20** AIO, streamed over USB.
- **Fans.** Temperature curves for the motherboard fan headers, the AIO pump, the Memory Q-Fan (on the board's
  embedded controller) and the RTX 5090's three fans.
- **RGB.** Effects, per-LED colours and per-device hardware modes for every device the OpenRGB service sees.

It replaces ASUS InfoHub and Armoury Crate (screens and lighting), FanControl (fan curves) and the OpenRGB GUI
with its Effects plugin. OpenRGB stays only as the background service that talks to the RGB hardware, and this
repository ships its own build of it (with ROG Astral RTX 5090 Edition 20 support) in the same installer: one MSI
sets up the whole rig, and uninstalling it puts the PC back.

<p align="center">
  <img src="docs/rog-edition-20/monitor-gpu.jpg" width="880" alt="System monitor on the Astral RTX 5090 panel">
</p>
<p align="center">
  <img src="docs/rog-edition-20/monitor-aio.jpg" width="880" alt="System monitor on the two Ryujin 360 AIO screens">
</p>
<p align="center"><sub>The system monitor with live readings. Top: the Astral RTX 5090 panel. Bottom: the Ryujin AIO's two screens, top above bottom.</sub></p>

Two programs make up the app:

| | |
|---|---|
| **Rog20Monitor** (the engine) | Runs in the background as administrator, started at sign-in by the scheduled task `Rog20Monitor`. Reads the sensors ([LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) through the [PawnIO](https://github.com/namazso/PawnIO) driver, frame times from Intel's [PresentMon](https://github.com/GameTechDev/PresentMon)), draws the scenes on the Ryzen's integrated Radeon GPU, streams them to the screens, runs the fan curves and drives the lights. |
| **Rog20 Control** (the app) | A normal, unelevated window and tray icon: live previews of the three screens, the scenes and their playlists, settings, a fan curve editor and an LED painter. It talks to the engine over a local named pipe and edits `settings.json`, which the engine picks up within a second. |
| **OpenRGB** (the service) | Our OpenRGB fork ([`openrgb/`](openrgb)), running headless as the Windows service `OpenRGB`. It owns the RGB devices; the engine sends it colours over its SDK server on `127.0.0.1:6742`. |

**Contents:** [Quick start](#quick-start) · [The control app](#the-control-app) · [Scene gallery](#scene-gallery) ·
[Configuration](#configuration) · [Fan control](#fan-control) · [RGB](#rgb) · [Hardware](#hardware) ·
[How it works](#how-it-works) · [The protocol](#the-protocol) · [Reverse-engineering notes](#reverse-engineering-notes) ·
[Troubleshooting](#troubleshooting) · [Building from source](#building-from-source)

---

## Quick start

1. **Quit ASUS InfoHub** (better: uninstall it) and any other fan tool. Two programs streaming to the same screen
   garble every frame, and two fan controllers fight over the same headers. Vendor lighting software (Armoury
   Crate / Aura, Razer Chroma) can be switched off by the installer (step 3).
2. **Run `Rog20Setup-<version>-x64.msi`.** It comes from this repository's Releases page when one is published, or
   build it yourself with one script (see [Building from source](#building-from-source)). Everything is in it: the
   engine, the control app and OpenRGB. The apps are self-contained (no .NET runtime needed) and OpenRGB brings its
   own Qt and Visual C++ runtime.
3. **Pick the options.** The setup wizard's options page shows what it found on this PC:

   | Option | Default | |
   |---|---|---|
   | Start the engine when I sign in | on | Registers the scheduled task `Rog20Monitor` (at your sign-in, highest privileges, no time limit, `--background`), so the engine runs elevated without a UAC prompt |
   | Start Rog20 Control in the notification area | off | The same HKCU Run entry as the app's own "start with Windows" switch |
   | **Turn off conflicting vendor RGB software** | on if ASUS or Razer lighting services are found | Stops and disables the Armoury Crate / Aura / ROG Live and Razer Chroma SDK services and turns off Windows Dynamic Lighting. What it changed is recorded, and uninstalling (or unticking this later) puts back exactly that. It doesn't uninstall Armoury Crate; the page links ASUS's uninstall tool for that |
   | **Use this rig's settings** | off | The author's screens, playlists, fan curves and lighting ([`rig/config/rog20`](rig/config/rog20)) as your starting `settings.json`, only if you have none yet. Never overwrites settings |
   | **PawnIO** driver (winget `namazso.PawnIO`) | ticked if missing | **Required** for sensors and fan control, and for OpenRGB's RAM and motherboard (SMBus) lights. Without it the screens still work, but most readings are empty and fans can't be controlled |
   | **Intel PresentMon** (winget `Intel.PresentMon.Console`) | ticked if missing | Optional. Game mode (FPS, frame times, frame pacing) needs it |

   Ticked prerequisites are installed with winget after you click Finish, in a PowerShell window that shows what
   it does (each installer that needs admin asks through UAC); after PawnIO it restarts the OpenRGB service (one
   more UAC prompt) so it finds the SMBus devices, then it starts the engine and opens Rog20 Control. The same
   script is on the Start menu as **Rog20 prerequisites** for later.
4. **Open Rog20 Control.** The screens start showing the system monitor and the theme scenes right away. Fan
   control and RGB are **off** until you switch them on in the **FANS** and **RGB** pages (unless you took this
   rig's settings), and their defaults are the author's rig: check the curves, sensors and channels against your own
   hardware first.

What the installer does, exactly:

| | |
|---|---|
| Files | `C:\Program Files\Rog20\` (Rog20 Control), `Engine\` (Rog20Monitor), `OpenRGB\` (OpenRGB.exe with its Qt and VC++ runtime) and `Rig\` (the rig's profiles and settings, as seeds); Start menu folder **Rog20** |
| OpenRGB service | Creates the Windows service `OpenRGB` (automatic start, LocalSystem, restarted after a crash) for `Program Files\Rog20\OpenRGB\OpenRGB.exe` and starts it. Its settings live in `OpenRGB\service_config` next to the exe; the rig's profiles ([`rig/profiles`](rig/profiles)) are copied in if a profile of that name isn't there, and `rig-green` becomes the startup and resume profile unless one is already set |
| An existing OpenRGB | A service already called `OpenRGB` (upstream, or a hand-made install like `C:\Program Files\OpenRGB`) is **taken over**: its command line, start type and account are recorded, its `service_config` (settings and profiles) is copied over, and it is pointed at our build. Any other service running an `OpenRGB.exe` is stopped and disabled, so two never fight over the devices or port 6742. Uninstall points the taken-over service back at its own exe (or deletes it if that exe is gone) and re-enables the others. An OpenRGB *app* that is running gets a warning in the log, not a kill: close it |
| Install | Asks any engine that is already running (an older build, say) to quit, registers the task for the installing user, and starts it, unless the prerequisites script will start it after installing PawnIO/PresentMon |
| Upgrade | Run a newer MSI over the old one. The engine is asked to exit cleanly with its quit command (it finishes the frame, closes the screens and hands the fans back to the BIOS), never killed: a kill mid-frame can wedge an AIO screen until its USB cable is replugged. The installed control app is asked to quit and the OpenRGB service is stopped while files are replaced, then started again. The install folder, your task/tray/vendor choices, the service and its takeover record are kept; `settings.json`, OpenRGB's settings and profiles are never touched |
| Repair | Apps & features, or `msiexec /fa Rog20Setup-<version>-x64.msi`: restores the files, re-registers the task and the service (a profile you edited is kept) |
| Uninstall | Apps & features, or `msiexec /x Rog20Setup-<version>-x64.msi`. Quits the control app and the engine (fans back to the BIOS), removes the task, the tray Run entry and the OpenRGB service (or hands a taken-over one back), puts back the vendor services and Dynamic Lighting it turned off, and leaves your settings, logs, fan state and OpenRGB's `service_config`. `msiexec /x <msi> REMOVEUSERDATA=1` deletes those too |
| Silent | `msiexec /i Rog20Setup-<version>-x64.msi /qn` installs with the defaults; add `ENGINETASK=0` to skip the task, `UITRAY=1` for the tray entry, `VENDORRGB=1`/`VENDORRGB=0` to force the vendor option, `RIGSETTINGS=1` for the rig's settings. Prerequisites are not installed silently |

Everything the installer changes outside its own files is recorded under `HKLM\SOFTWARE\Rog20` (`OpenRGB`,
`VendorRgb`) and its log (`msiexec /i <msi> /l*v install.log`) lists each change. Windows Installer's Restart
Manager is switched off in this package, so it never shuts processes down on its own; if a file is still in use,
the standard "files in use" dialog asks you to close the program. Dynamic Lighting is a per-user setting: it is
put back for the user who installed, if that user is signed in when you uninstall.

## The control app

`Rog20 Control` is in the Start menu and the notification area. Closing the window hides it to the tray; **Quit**
in the tray menu ends it. It runs without admin.

<p align="center">
  <img src="docs/rog-edition-20/control-live.png" width="880" alt="Rog20 Control: live previews">
</p>

| Page | |
|---|---|
| **LIVE** | All three screens, drawn in the app with the same scene code from the exact data the engine streams, so the previews match the hardware. What each screen shows and why (playlist, game, pin, timed "show now", off), and "show now" for any scene |
| **SCENES** | One screen at a time (the AIO's two halves always share one playlist): its playlist on the left, where you set durations, reorder, skip, pin a scene or click a row to jump to it, plus the game-mode switches; on the right, the library of every scene that screen can show, with live thumbnails, "add" and "show now" |
| **FANS** | Every fan channel with target, sent and reported duty and RPM; a curve editor (drag points, hysteresis and response times) on any LibreHardwareMonitor sensor or the hottest of several |
| **RGB** | The effect, colours, brightness and speed; per-device brightness, on/off and hardware modes; an LED painter for the `custom` effect |
| **SETTINGS** | Startup (engine task, tray entry), how long "show now" holds, fan control and RGB on/off, the OpenRGB server; brightness by day and night, screen care (idle timeout, pixel shift), streaming (fps, frame scale, native rendering); the settings file |
| **ENGINE** | Status, uptime, renderer, CPU use, which exe runs, the screens found, the live log; start, restart or stop the engine |

| | |
|---|---|
| <img src="docs/rog-edition-20/control-scenes.png" width="430"> | <img src="docs/rog-edition-20/control-scenes-aio.png" width="430"> |
| <img src="docs/rog-edition-20/control-fans.png" width="430"> | <img src="docs/rog-edition-20/control-rgb.png" width="430"> |
| <img src="docs/rog-edition-20/control-settings.png" width="430"> | <img src="docs/rog-edition-20/control-engine.png" width="430"> |

<p align="center">
  <img src="docs/rog-edition-20/control-fans-curves.png" width="600" alt="FANS: a channel being edited and the curve editor">
  <img src="docs/rog-edition-20/control-rgb-painter.png" width="600" alt="RGB: the LED painter">
</p>
<p align="center"><sub>The fan curve editor and the LED painter. Screenshots from <code>Rog20Control --screenshot DIR --fake-engine</code> (sample data, no hardware).</sub></p>

"Start engine" runs the scheduled task when it exists (no prompt), else starts the engine through UAC. A task
that is disabled or points at another exe is re-registered for the engine installed next to the app (or, for a
source build, the repository's build output) under a single UAC prompt.

## Scene gallery

Scenes are made for the hardware they sit on: the **Astral RTX 5090** panel gets GPU scenes, the **Ryujin 360 AIO**
(two stacked screens with a gap between them, drawn as one 2240x2160 canvas) gets CPU and cooler scenes, and
system-wide scenes draw both. The animations below are rendered with synthetic sensor data by
[`docs/make-scene-gifs.ps1`](docs/make-scene-gifs.ps1), at the half resolution the screens are fed.

### Built in

| Scene | Astral RTX 5090 panel | Ryujin 360 AIO (top + bottom) |
|---|---|---|
| **System monitor** (`monitor`): GPU temperature, memory junction, power, load, clocks, VRAM and fans on the 5090; CPU (per-CCD temperatures, power, load, clock, all 32 threads), pump and radiator fans, memory with DIMM temperatures, NVMe temperatures, network and the time on the AIO | <img src="docs/rog-edition-20/monitor-gpu.jpg" width="360"> | <img src="docs/rog-edition-20/monitor-aio.jpg" width="230"> |
| **Game mode** (`game`): FPS, 1% low, frame-time graph and GPU busy; CPU- vs GPU-bound, busiest thread, FPS history, latency and frame pacing. Switches in by itself while a game is in front | <img src="docs/rog-edition-20/game-gpu.jpg" width="360"> | <img src="docs/rog-edition-20/game-aio.jpg" width="230"> |
| **Warp** (`warp`, 5090) and **Instrument dial** (`dial`, AIO): gold light streaks whose speed follows GPU load; a rotating gold dial centred on the seam, one radial bar per CPU thread, a temperature arc that turns red when the CPU runs hot, CPU temperature above the divider and package power below | <img src="docs/rog-edition-20/theme-gpu.jpg" width="360"> | <img src="docs/rog-edition-20/theme-aio.jpg" width="230"> |

Also built in: **Clock** (`clock`: the time in large type, the date, a track of sixty ticks) and **Black**
(`black`: every pixel off, a rest period for the OLEDs in a playlist). The default playlists are the system
monitor for 30 s, then Warp (5090) or the dial (AIO) for 30 s.

### RTX 5090 panel

| Scene | |
|---|---|
| **Blackwell**: a live GB202 die diagram: SM array lit by 3D load, GDDR7 PHYs, L2, NVENC/NVDEC, copy engines and PCIe 5.0 | <img src="docs/scenes/blackwell-gpu.gif" width="420"> |
| **VRAM**: 16 GDDR7 packages around the die filling with use, tinted by junction temperature, traffic on the traces | <img src="docs/scenes/vram-gpu.gif" width="420"> |
| **Boost**: the live voltage/frequency curve building up over time, power limit and temperature, and a best guess at what's holding the clocks back | <img src="docs/scenes/boost-gpu.gif" width="420"> |
| **Engines**: 3D, memory controller, NVENC, NVDEC, copy and bus load, and a PCIe 5.0 x16 link panel, for streamers and creators | <img src="docs/scenes/engines-gpu.gif" width="420"> |

### Ryujin 360 AIO (top screen above bottom)

| Scene | | Scene | |
|---|---|---|---|
| **Ryzen**: the 9950X3D2 package, CCD1 on top and CCD2 below with V-Cache, per-core load and power, the I/O die | <img src="docs/scenes/ryzen-aio.gif" width="230"> | **Core Power**: per-core power and voltage for all 16 cores | <img src="docs/scenes/core-power-aio.gif" width="230"> |
| **Threads**: all 32 threads as a scrolling heat map, grouped by core | <img src="docs/scenes/threads-aio.gif" width="230"> | **Cooling**: the Ryujin's pump and fans at real relative speeds with duty, and a "keeping up?" verdict with heat vs fan-effort history | <img src="docs/scenes/cooling-aio.gif" width="230"> |
| **Memory**: the four DIMMs in their slots, each tinted by its own temperature, filling with use | <img src="docs/scenes/memory-aio.gif" width="230"> | | |

### Both screens

| Scene | Astral RTX 5090 panel | Ryujin 360 AIO |
|---|---|---|
| **Thermals**: every temperature as a thermometer, the one closest to its limit highlighted, 2-minute peaks | <img src="docs/scenes/thermals-gpu.gif" width="360"> | <img src="docs/scenes/thermals-aio.gif" width="230"> |
| **Power**: watts flowing from the PSU into CPU and GPU, total draw, session energy | <img src="docs/scenes/power-gpu.gif" width="360"> | <img src="docs/scenes/power-aio.gif" width="230"> |
| **Network**: download above, upload below the seam, 2 minutes, auto-scaled | <img src="docs/scenes/network-gpu.gif" width="360"> | <img src="docs/scenes/network-aio.gif" width="230"> |
| **Cluster**: a GT instrument cluster with eased needles and an ignition sweep | <img src="docs/scenes/cluster-gpu.gif" width="360"> | <img src="docs/scenes/cluster-aio.gif" width="230"> |
| **Scope**: a four-channel oscilloscope with a sweeping beam and a CPU-vs-GPU XY plot | <img src="docs/scenes/scope-gpu.gif" width="360"> | <img src="docs/scenes/scope-aio.gif" width="230"> |
| **Glance**: just the numbers that matter, readable across the room, almost no lit pixels | <img src="docs/scenes/glance-gpu.gif" width="360"> | <img src="docs/scenes/glance-aio.gif" width="230"> |

### Memes (still driven by real sensors)

Original art drawn in code; the catchphrases are the internet's. The numbers are always the real ones.

| Ryujin AIO | |
|---|---|
| **Task Failed Successfully**: absurd error dialogs built from live readings, clicked away one by one | <img src="docs/scenes/meme-errors-aio.gif" width="230"> |

Scenes removed from the main line live on in branches: `scene/<id>` (for example `scene/aurora`, `scene/radar`,
`scene/meme-stonks`) and the Godot 3D scenes on `godot`.

## Configuration

### Files

| Path | Written by | |
|---|---|---|
| `%AppData%\Rog20Monitor\settings.json` | the control app (or you) | Everything below. The engine reloads it within a second |
| `%AppData%\Rog20Monitor\pins.json` | the engine | Pinned scenes, kept across restarts |
| `%AppData%\Rog20Monitor\control.json` | the control app | Its own preferences (how long "show now" holds, the engine path it last saw) |
| `%LocalAppData%\Rog20Monitor\engine.log` | the engine (`--background`) | The log of the current run; the ENGINE page shows it live |
| `%LocalAppData%\Rog20Monitor\control-errors.log` | the control app | UI exceptions it carried on from |
| `%ProgramData%\Rog20Monitor\fan-defaults.json` | the engine | Each fan header's BIOS mode, for handing it back (see [Fan control](#fan-control)) |
| `%ProgramData%\Rog20Monitor\fans-owned-<pid>.json`, `fan-watchdog.log` | the engine, the watchdog | Which channels a running engine holds; what the watchdog did |

`settings.json` is plain JSON (camelCase). Hand edits work: comments and trailing commas are fine, out-of-range
values are clamped, missing ones take the defaults, and a file that doesn't parse is ignored with the error shown
in the app. A missing file means all defaults. `ROG20_SETTINGS=PATH` points the engine and the app at another file.

### Screens and general settings

| Field | Default | |
|---|---|---|
| `gpu`, `aio` | | Per screen (the AIO's two halves share one) |
| `gpu.playlist`, `aio.playlist` | monitor 30 s, then `warp` (GPU) or `dial` (AIO) 30 s | List of `{ "scene": id, "seconds": 3-86400, "enabled": true }`, played by the wall clock, so screens with the same playlist stay in step across restarts |
| `gpu.gameAuto`, `aio.gameAuto` | `true` | Switch to the game scene while a game is in front |
| `gpu.gameBeatsPin`, `aio.gameBeatsPin` | `false` | Let game mode replace a pinned scene (needs `gameAuto`) |
| `brightnessDay`, `brightnessNight` | `100`, `30` | 0-100, faded around sunrise and sunset |
| `offAfterMinutes` | `0` | Idle minutes before the screens go dark; `0` = only with the monitor, lock or sleep |
| `fps` | `24` | 1-30, per screen |
| `scale` | `0.5` | 0.25-1, frame size relative to 2240x1080. Applies after an engine restart |
| `native` | `false` | Screens draw for themselves (shelved, see [below](#native-rendering-shelved)). Applies after an engine restart |
| `pixelShift` | `true` | The slow ±14 px OLED shift |
| `fans` | off | [Fan control](#fan-control) |
| `rgb` | off | [RGB](#rgb) |

```jsonc
{
  "gpu": { "playlist": [ { "scene": "monitor", "seconds": 60 }, { "scene": "blackwell", "seconds": 30 } ], "gameAuto": true },
  "aio": { "playlist": [ { "scene": "monitor", "seconds": 60 }, { "scene": "threads", "seconds": 30 } ], "gameBeatsPin": true },
  "brightnessNight": 20,
  "offAfterMinutes": 15
}
```

The daylight schedule is a static sunrise/sunset table for **Kokomo, Indiana**
([`Daylight.cs`](windows/Rog20Monitor/Daylight.cs)), in Eastern Standard Time with DST applied at lookup. Swap in
your own city's numbers if you live elsewhere.

### What decides the scene

Each target (`gpu`, `aio`) picks its scene in this order, first match wins:

1. **Screens dark**: the PC is locked or asleep, Windows turned the monitor off, or `offAfterMinutes` of idle has passed. Black.
2. **A timed "show now"** from the control app. Ends by itself, never survives a restart.
3. **A pin**: a "show now" with no end (the pin button on a playlist row), kept in `pins.json` until "resume".
   Skipped when the screen's `gameBeatsPin` is on and a game is in front.
4. **Game mode**: a game is in the foreground and the screen's `gameAuto` is on.
5. **The playlist**, by the wall clock.

### Command line

The scheduled task runs `Rog20Monitor.exe --background`. Flags you pass explicitly win over `settings.json` (the
app lists them as overrides).

| Option | Default | |
|---|---|---|
| `--background` | | No console window; log to `%LocalAppData%\Rog20Monitor\engine.log` (what the task uses) |
| `--settings PATH` | `%AppData%\Rog20Monitor\settings.json` | Another settings file |
| `--quit` | | Ask the running engine to exit cleanly and wait for it (up to 15 s). Use this instead of killing it |
| `--idle monitor\|theme\|cycle` | `cycle` | What to show when no game runs without a settings file; `cycle` alternates every 30 s |
| `--scale S` | `0.5` | Frame size relative to 2240x1080 (see [Why half resolution](#why-half-resolution)) |
| `--fps N` | `24` | Frames per second per screen |
| `--poll MS` | `250` | Sensor poll interval |
| `--brightness-day N` / `--brightness-night N` | `100` / `30` | Brightness 0-100 |
| `--off-after MIN` | `0` | Screens also go dark after this long without keyboard/mouse input |
| `--render gpu\|cpu` | `gpu` | Draw on the AMD iGPU (falls back to CPU if it's unavailable) |
| `--jpeg turbo\|skia` | `turbo` | JPEG encoder |
| `--native` | off | Let screens running the Rog20Screen app draw for themselves (`--apk PATH` overrides the bundled APK) |
| `--preview DIR` | | Render every screen once to `DIR` as JPEG and exit |
| `--preview-scene ID DIR` | | Render one scene to `DIR` as full-resolution PNGs and exit; `--preview-anim SECS` adds a frame sequence |
| `--bench SECS` | | Run everything except the screens, fans and RGB and report CPU time per component |
| `--frames-debug` | | Print what PresentMon sees and which window is in front; for when game mode doesn't trigger |
| `--list-sensors` | | Print every sensor LibreHardwareMonitor finds (the identifiers fan curves use) and exit |
| `--send SCREEN CMD JSON` | | Send one command to one screen (`gpu`, `aio-top`, `aio-bottom`) and exit |
| `--fans-test SECS` | | Fan control only (settings.json `fans`, forced on) for SECS seconds, printing every second; no screens |
| `--rgb-list` | | Devices, zones, LED counts and modes as the OpenRGB service reports them |
| `--rgb-test EFFECT SECS` | | Only the lighting engine, with `--color`, `--color2`, `--speed`, `--brightness`, `--profile` |
| `--install-task --user SID [--run]` / `--uninstall-task` | | Register or remove the scheduled task for this exe (what the installer runs) |

`--rgb-list`, `--rgb-test` and the task options run without the screens or the control pipe, so they work next to
a running engine. `--fan-watchdog PID` is internal (see below).

For tests, `ROG20_NO_HID=1` hides every screen and `ROG20_DEMO=1` (or `game`) replaces the sensors and PresentMon
with synthetic readings; `--bench SECS` with both runs the whole engine, control channel included, without touching
any hardware. A test instance should always set `ROG20_SETTINGS` so it can't read or write the real file. The
control app takes `ROG20_SETTINGS` and `ROG20_PIPE` (the pipe name) too.

## Fan control

The engine runs fan curves from its own sensor loop, on the same LibreHardwareMonitor instance that feeds the
screens, so there is one owner of the hardware. It replaced FanControl; the defaults (`FanSettings.Rig()` in
[`Cooling.cs`](shared/Rog20.Core/Cooling.cs)) are the author's FanControl tuning ported over, for the Crosshair
X870E Edition 20's Nuvoton NCT6701D, the Ryujin pump, the Memory Q-Fan and the Astral RTX 5090. **It is off until
you switch it on** (FANS page, or `"enabled": true`), and on other hardware the sensor and control identifiers
need changing: `Rog20Monitor --list-sensors` prints them, and the FANS page lists what it finds.

- A **curve** maps one sensor (or the hottest of several, comma-separated) to a duty, linearly between points and
  flat beyond the ends. Hysteresis works like FanControl's: a rise is followed after `responseUp` seconds, a fall
  only once the temperature has stayed `hysteresisDown` °C lower for `responseDown` seconds; a rise that reaches
  100 % is followed at once.
- A **channel** is one controllable header or GPU fan. It runs at the highest of its curves, never below
  `minPercent`; a stopped fan restarts at `startPercent` at least, a target below `stopPercent` stops it, and
  changes are limited to `stepUp`/`stepDown` percent per second.
- An unknown curve name or a sensor that doesn't read counts as **100 %**, never as "off".

```jsonc
"fans": {
  "enabled": true,
  "curves": [
    { "name": "Pump CPU", "sensor": "/amdcpu/0/temperature/2",
      "points": [ { "t": 0, "p": 35 }, { "t": 60, "p": 35 }, { "t": 70, "p": 50 }, { "t": 80, "p": 75 }, { "t": 88, "p": 100 } ] },
    { "name": "Rad GPU", "sensor": "/gpu-nvidia/0/temperature/0", "responseUp": 3, "responseDown": 20,
      "points": [ { "t": 68, "p": 0 }, { "t": 80, "p": 40 }, { "t": 90, "p": 100 } ] },
    { "name": "Q-Fan RAM", "sensor": "/memory/dimm/0/temperature/0, /memory/dimm/1/temperature/0",
      "points": [ { "t": 50, "p": 15 }, { "t": 74, "p": 100 } ] }
  ],
  "channels": [
    { "name": "Pump", "control": "/lpc/nct6701d/0/control/5", "curves": [ "Pump CPU" ], "minPercent": 35, "stepUp": 20, "stepDown": 2 },
    { "name": "Radiator fans", "control": "/lpc/nct6701d/0/control/1", "curves": [ "Rad GPU" ], "stepUp": 25, "stepDown": 4 },
    { "name": "Memory Q-Fan", "control": "/asus-ec/0/control/0", "curves": [ "Q-Fan RAM" ], "stepUp": 10, "stepDown": 2 },
    { "name": "5090 fan 1", "control": "/gpu-nvidia/0/control/1", "curves": [ "Rad GPU" ], "startPercent": 9, "stopPercent": 6 }
  ]
}
```

Curve fields: `name`, `sensor`, `points` (`t` °C, `p` %), `hysteresisDown` (3), `responseUp` (2 s), `responseDown`
(15 s). Channel fields: `name`, `control`, `curves`, `minPercent`, `startPercent`, `stopPercent` (0), `stepUp`,
`stepDown` (100 %/s). "Reset to rig tuning" on the FANS page restores the author's curves without touching the switch.

### Safety design

The Nuvoton chip has no watchdog of its own: a header switched to manual stays at its last duty if the program
controlling it dies (force-killing FanControl once left the radiator fans at 5 % for good). So:

- **Handing back.** Switching fan control off, removing a channel, or a clean engine exit (`--quit`, the control
  app's restart, the installer) puts every channel back: Super I/O headers into the BIOS's own mode, GPU fans into
  the NVIDIA driver's automatic policy, the EC fan back to the curve it had.
- **Remembered BIOS modes.** A header found already in manual mode (after a crash, or taken over from another fan
  tool) can't say what its BIOS mode was, so each header's mode is saved in `%ProgramData%\Rog20Monitor\fan-defaults.json`
  the first time it's seen in BIOS mode. Failing that, the mode of an untouched header on the same chip is used,
  and failing that, full speed.
- **Watchdog.** When the engine takes its first channel it starts a copy of itself, `Rog20Monitor --fan-watchdog PID`,
  through WMI, so it sits outside the scheduled task's job object and survives the task being ended. It waits for
  the engine to exit; if the engine died still holding fans (its `fans-owned-<pid>.json` is still there), it hands
  every listed channel back the same way and logs it to `fan-watchdog.log`. A clean exit stops the watchdog.
- **Writes are checked.** LibreHardwareMonitor skips a write when the ISA bus is busy and can't see another program
  overwriting a header, so whenever a header disagrees with the wanted duty for a few seconds, it's written again.
- **GPU fans at 0 %.** NVIDIA clamps a manual 0 % to its minimum (about 30 %, ~500 rpm here); only the driver's own
  policy stops the fans. So a 0 % target on a GPU fan parks it in the driver's automatic mode (zero RPM at idle)
  and anything above takes manual control again.
- **The Memory Q-Fan** (EF_FAN) isn't on the Nuvoton chip but on the board's embedded controller
  ([`AsusEc.cs`](windows/Rog20Monitor/AsusEc.cs)): the engine writes a flat four-point EC curve at the wanted duty
  through PawnIO's signed `LpcACPIEC` module, serialised with the `Global\Access_EC` mutex, reads every write back,
  and checks every 30 s that the BIOS hasn't loaded its own curve again (after a resume, say). These are EC RAM
  registers, not flash: the BIOS loads its own curve at every boot.

Never end the engine from Task Manager. Use `Rog20Monitor --quit` (or the control app), which hands the fans back
and closes the screens cleanly.

## RGB

The engine drives the lights through the **OpenRGB service's SDK server** (`127.0.0.1:6742`) with its own small
client ([`OpenRgbClient.cs`](windows/Rog20Monitor/OpenRgbClient.cs)); OpenRGB stays only as the headless device
driver, so its GUI and the Effects plugin aren't needed. The installer brings that driver: our fork of OpenRGB in
[`openrgb/`](openrgb) ([zorrobyte/OpenRGB](https://github.com/zorrobyte/OpenRGB), branch
`asus-astral-5090-edition20`: upstream plus ROG Astral RTX 5090 Edition 20 support and a Razer device-guard fix that
upstream lacks), installed as the Windows service `OpenRGB` (see [Quick start](#quick-start)). Any other OpenRGB with
the SDK server running works too (`OpenRGB.exe --server`), but upstream doesn't know that card. **RGB is off until
you switch it on**, and Armoury Crate's lighting and OpenRGB's own effects have to be off, or they repaint over the
engine (the installer's vendor option takes care of the first).

| Effect | |
|---|---|
| `static` | One colour (`color`) on every LED |
| `breathing` | `color` fading in and out |
| `spectrum` | Every LED cycling the hue together |
| `wave` | A rainbow travelling across the rig, front to back |
| `temperature` | `color2` at `tempLow` °C to `color` at `tempHigh` °C on `tempSensor` (a LibreHardwareMonitor identifier) |
| `custom` | Each LED its own colour, painted in the RGB page (`devices[].leds`); unpainted LEDs get `color` |
| `profile` | Load the OpenRGB profile `profile` once and leave the devices in its hardware modes |
| `off` | All dark |

```jsonc
"rgb": {
  "enabled": true,
  "effect": "temperature",          // off, static, breathing, spectrum, wave, temperature, profile, custom
  "color": "#FF2000", "color2": "#0040FF",
  "tempSensor": "/amdcpu/0/temperature/2", "tempLow": 45, "tempHigh": 85,
  "brightness": 80,                 // 0-100, scales the colours
  "speed": 1,                       // 0.1-10; 1 = a cycle in about 10 s
  "host": "127.0.0.1", "port": 6742,
  "devices": [
    { "name": "Kingston Fury DDR5 DRAM", "mode": "Static", "modeColor": "#000000", "modeBrightness": 0 },
    { "name": "Razer Mouse Dock Pro", "mode": "Spectrum Cycle", "modeSpeed": 30 },
    { "name": "ASUS ROG ASTRAL GeForce RTX 5090 OC EDITION 20", "brightness": 60 }
  ]
}
```

`devices` entries are matched by OpenRGB device name (`Rog20Monitor --rgb-list` prints them). Unlisted devices
follow the effect at full brightness. Per device: `enabled`, `brightness` (multiplied with the master brightness),
and optionally `mode`, an onboard hardware mode by its OpenRGB name with `modeColor`, `modeSpeed` and
`modeBrightness` (0-100, mapped onto that mode's own range). A device in a hardware mode is set once (and again
after a reconnect) and then left alone, so it keeps running through sleep with nothing re-sending.

How it runs and what to expect:

- Every other device is put in its per-LED Direct mode and sent frames on the engine's own lighting thread: about
  30 fps while an animated effect runs, and for the still effects whenever the colours change and every 2 s anyway
  (some Razer devices drop volatile colours when they sleep or redock).
- **Some devices are slow per-LED.** Measured here, a frame takes the Fury RAM about 190 ms over SMBus and a
  BlackWidow keyboard about the same, the Crosshair's ARGB headers about 10 ms per zone. Frames are paced by the
  server's acknowledgements so a slow device never queues up, RAM is capped at 3 fps and motherboard controllers
  at 20 fps.
- **RAM defaults to off**, as its onboard Static mode at brightness 0: it can only take a few per-LED frames a second,
  so it can't animate with the rest, it flickers when flooded, and a saturated SMBus would crowd out the DIMM
  temperature readings. A hardware mode is written once and costs the bus nothing afterwards; pick one in the RGB
  page if you want the RAM lit.
- **The Crosshair X870E Edition 20's "Aura Mainboard" channel is never written.** On this board it drives the same
  output as ARGB header 5 (the radiator fans): writing it lit the radiator's first LED and blanked the other 23, so
  every whole-device frame made the radiator strobe. It lights nothing else, so the engine leaves it alone and
  sends that board's other zones separately.

If the service isn't running, the engine retries every few seconds (backing off to 10 s) and the RGB page says
why; the screens and fans carry on regardless.

## Hardware

Each screen is a small Android 13 computer (Rockchip RK3562, 2240x1080 at 60 Hz, 320 dpi) that shows up on USB as
a HID + ADB composite device.

| Screen | USB ID | How the app finds it |
|---|---|---|
| ROG Astral RTX 5090 Edition 20 | `0B05:1E5A` | product ID |
| Ryujin 360 Edition 20, top | `0B05:1E2C` | product string `HID Interface USB2` |
| Ryujin 360 Edition 20, bottom | `0B05:1E2C` | product string `HID Interface USB1` |

The panels are AMOLED: the Astral's spec sheet says so, and every screen's kernel loads an `oled_backlight` driver.
The OLED care is built in: a slow ±14 px pixel shift, black frames and brightness 0 when the PC is locked, asleep,
idle or the monitor is off, brightness that follows daylight, and the `black` scene for playlists.

Built and tested on one rig: Ryzen 9 9950X3D2, ROG Crosshair X870E Edition 20 (Nuvoton NCT6701D Super I/O, EC fan
EF_FAN for the Memory Q-Fan), ROG Ryujin 360 Edition 20, ROG Astral RTX 5090 Edition 20, Kingston Fury DDR5. Sensor
names and fan mappings for other boards may differ ([`Sensors.cs`](windows/Rog20Monitor/Sensors.cs),
[`Cooling.cs`](shared/Rog20.Core/Cooling.cs)). The ROG Thor 3000W Edition 20's OLED is fed by the PSU itself and
isn't supported.

## How it works

```mermaid
flowchart LR
    subgraph Engine[Rog20Monitor, elevated]
        LHM[LibreHardwareMonitor<br/>via PawnIO] --> State
        PM[PresentMon<br/>ETW frame times] --> State
        State[smoothed state<br/>+ 2 min history] --> Draw[Skia scenes<br/>on Radeon iGPU]
        Draw --> JPEG[libjpeg-turbo<br/>1120x540 JPEG]
        LHM --> Fans[fan curves]
        RGB[lighting thread]
    end
    JPEG -- "1024-byte HID reports<br/>(0x5C image chunks)" --> S1[5090 panel]
    JPEG --> S2[AIO top]
    JPEG --> S3[AIO bottom]
    Fans -- "Super I/O, EC, NvAPI" --> FH[fan headers,<br/>pump, GPU fans]
    RGB -- "SDK, 127.0.0.1:6742" --> ORGB[OpenRGB service] --> LEDS[RGB devices]
    UI[Rog20 Control] <-- "named pipe" --> Engine
```

The screens don't know about sensors at all. Like InfoHub, the engine draws the whole dashboard on the PC and sends
it as a picture; the screen decodes the JPEG and shows it full screen. The two AIO screens are drawn as one
2240x2160 canvas and split, so artwork can cross the seam.

| Path | What happens |
|---|---|
| Sensors | 4 reads/s for CPU, GPU, fans and memory; drive temperatures every 5 s; values smoothed so numbers don't jitter |
| Fans | Once a second, on the sensor loop's thread (LibreHardwareMonitor isn't thread-safe), from the same readings |
| RGB | Its own thread and connection to the OpenRGB service; the temperature effect gets its reading from the sensor loop |
| Game detection | The foreground process becomes "the game" once it presents at least 20 fps **and** looks like a game: Windows already lists it as one (Game Bar's `HKCU\System\GameConfigStore`), it's installed in a game store's library (Steam, Epic, GOG, Xbox, EA, Ubisoft, ...), or it owns the display (PresentMon `Hardware: Independent/Legacy Flip`, i.e. fullscreen or borderless). That keeps continuously animating desktop apps (and a short list of browsers, Discord, Explorer and the like) out. Exe paths are read without opening the process, so anti-cheat games count too. It stays the game until it has been unfocused or idle for 3 s. Needs PresentMon and admin rights |
| OLED care | Every frame is offset along a slow ±14 px Lissajous path; locked, asleep or idle means black frames plus brightness 0 |
| Rendering | Skia on Direct3D 12, restricted to the AMD adapter (vendor `0x1002`), with CPU fallback |

Only one engine can drive the screens at a time (the global mutex `Rog20Monitor.Screens`); a second one exits with
a message rather than corrupting the picture.

### The control channel

The app talks to the engine over the named pipe `\\.\pipe\Rog20Monitor.Control`, one JSON line per message
([`Control.cs`](shared/Rog20.Core/Control.cs)). The pipe admits only the engine's own user, SYSTEM and
Administrators, so the elevated engine takes commands from the unelevated app without opening anything to other
accounts or the network.

| Direction | `type` | |
|---|---|---|
| Engine to app | `hello` | Once on connect: engine status plus the recent log |
| | `log` | One line of engine output |
| | `status` | Every second: version, screens found, CPU use, the game, brightness, fan and RGB status, and per target the scene, its source (`playlist`, `game`, `override`, `off`) and seconds left |
| | `update` | Per target at every sensor read: the exact `ScreenUpdate` line the previews draw from |
| App to engine | `show` | `target`, `scene`, `seconds`: that scene for a while; `seconds` 0 pins it |
| | `goto` | `target`, `index`: jump to a playlist entry (clears any override) |
| | `resume` | `target` (or all): drop the override or pin, back to the playlist |
| | `reload` | Re-read `settings.json` now |
| | `quit` | Exit cleanly (what `--quit` sends) |

### Why half resolution

Each screen decodes JPEGs on its own small ARM chip, and HomeUI drops any frame that arrives while it's still
decoding the previous one. Measured with `dumpsys SurfaceFlinger` on the devices:

| Frame size | 5090 panel | AIO top | AIO bottom |
|---|---|---|---|
| 2240x1080 (1.0) | 8.8 fps | 7.4 | 7.4 |
| 1680x810 (0.75) | 13.2 fps | 11.3 | 11.3 |
| 1344x648 (0.6) | 23.1 fps | 15.6 | 15.6 |
| **1120x540 (0.5)** | **22.7 fps** | **22.7** | **23.1** |

At half size every frame that's sent is displayed, which is also what InfoHub does. The USB link itself manages
about 4 MB/s per screen, so it isn't the bottleneck.

### Performance

At the defaults, streaming uses about **36% of one core** (roughly 1% of a 16-core Ryzen) for three screens at
21 fps, animated themes and frame tracking included. The `--bench` profiler showed where it went before and after
moving work off the CPU:

| | CPU raster + Skia JPEG | Radeon iGPU + libjpeg-turbo |
|---|---|---|
| Drawing | 24% | 8% |
| JPEG encoding | 34% | 5% |
| Whole process (monitor scene) | 65% | 23% |

### Native rendering (shelved)

Rendering on the screens themselves (full resolution, 60 fps, `--native`) was built and is shelved for now; see
[`android/README.md`](android/README.md) for what works, how the screens were put back to stock, and the open ADB
problem.

## The protocol

Everything here was worked out by reverse engineering ASUS InfoHub 1.0.2, decompiling the HomeUI app that runs on
the screens, and capturing USB traffic with USBPcap. The full write-up is in [`windows/PROTOCOL.md`](windows/PROTOCOL.md).

### Image frames (`0x5C`)

A frame is a JPEG split into 1024-byte HID output reports on endpoint `0x01`. There's no report ID on the wire
(with hidapi, write a leading `0x00`), no handshake and no acknowledgement:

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

The screen shows the image when the last chunk arrives. If no frame arrives for 5 seconds, it falls back to its
built-in standby video (or black, depending on its `displayInSleep` setting).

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
> **The length bytes aren't escaped.** If a command's total length is 90 or 91 bytes, one length byte equals
> `0x5A` or `0x5B` and the screen's parser reads it as a frame marker. HomeUI then crashes
> (`ArrayIndexOutOfBoundsException` in `HidDataConvert.getDataByFrame`), and on these firmwares that can take the
> whole screen down with a **kernel panic** in the HID gadget driver (`list_del corruption` in `cd_forget`), which
> reboots it. Whether it happens depends on how long the sequence number and timestamp are, so it looks random. The
> app pads the JSON body with a space until neither length byte is a marker.

## Reverse-engineering notes

- **The screens run Android.** Each one runs a Rockchip Android 13 build (`cm30`, firmware V1.0.6 to V1.0.8) with
  ADB enabled over USB. The display app is `com.baiyi.homeui.hshomeui`; it reads `/dev/hidg0`, shows the received
  image in a full-screen `ImageView`, and plays `/system/media/video/standby.mp4` when frames stop.
- **What the AIO firmware zips contain.** ASUS ships one 1.29 GB bundle with an `S1` and an `S2` zip. They're full
  Android OTA images, one for each AIO screen; the only real difference between them is each screen's half of the
  standby/boot animation. InfoHub pushes each zip over ADB to `/sdcard/update.zip` and triggers Rockchip's
  `RKUpdateService`.
- **Where InfoHub's sensor data comes from.** It renders on the PC from HWiNFO's SDK (bundled as `BYMonitor64.dll`),
  GPU Tweak III shared memory (`Global\GT3_ThirdParty_Data_V1`) and PresentMon. Video "uploads" are just played on
  the PC and streamed frame by frame like everything else.
- **The Memory Q-Fan's EC protocol.** ASUS's Fan Xpert sets EF_FAN through ACPI item `0x04060021`, which
  `PEbiosinterface32.dll` turns into plain EC register writes: ports `0x62`/`0x66`, bank register `0xFF`, fan index
  `0x43` (`0x11` for EF_FAN), per curve point `0x4A` = index, `0x4B` = °C, `0x4C` = duty 0-255, `0x5A` bit 0 applies;
  RPM in `0xBE`/`0xBF`. Details in [`AsusEc.cs`](windows/Rog20Monitor/AsusEc.cs).
- **The NCT6701D isn't named by LibreHardwareMonitor yet.** Its fans appear as `Fan #n`; the mapping from ASUS's fan
  table for this board is in [`Sensors.cs`](windows/Rog20Monitor/Sensors.cs).
- **The PSU's screen is separate.** The ROG Thor 3000W Edition 20's OLED is fed by the PSU itself; InfoHub has no
  support for it.

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| Garbled or flickering frames | Two programs are streaming (InfoHub, or a second copy of the engine). Quit the other one. |
| The screens show their standby video | The engine isn't running. Rog20 Control's ENGINE page says why; "Start engine" starts it. The log is `%LocalAppData%\Rog20Monitor\engine.log`. |
| "another Rog20Monitor instance is already driving the screens" | An engine from another folder (an old source build) is running. `Rog20Monitor --quit` stops it; the installer does this too. |
| Most sensors read `--`, fans can't be controlled | PawnIO isn't installed (Start menu, **Rog20 prerequisites**), or the engine isn't elevated. Restart the engine afterwards. |
| Game mode does not trigger | Check in order. (1) A scene is **pinned** on that screen (the Live page's source chip says so): a pin beats game mode, so unpin it or turn on `gameBeatsPin`; a timed "show now" always wins while it runs. (2) The screen's `gameAuto` is off. (3) PresentMon isn't installed (the engine log says "PresentMon not found"). (4) The engine isn't elevated: PresentMon's ETW trace needs admin. (5) The game isn't detected as one: run `Rog20Monitor --frames-debug` with the game focused and look for >= 20 frames in the last second and `looks like a game: True`. Windowed games from outside a store may need to be added to Game Bar's list. |
| Game mode never triggers; PresentMon reports thousands of lost ETW events | An orphaned trace session is holding the providers. `logman query -ets` lists them; `logman stop PresentMon -ets` removed the one InfoHub left behind. The engine cleans up its own session and restarts PresentMon if it dies. |
| A fan channel shows "no control" | The control identifier doesn't exist on this PC. `Rog20Monitor --list-sensors` lists the `.../control/n` identifiers; edit the channel on the FANS page. |
| Fans stuck at one speed after a crash | The watchdog should have handed them back (`%ProgramData%\Rog20Monitor\fan-watchdog.log`). Starting the engine with fan control on, then switching it off, hands every channel back; a reboot resets the Super I/O and EC to the BIOS anyway. |
| Fans fight or jump | Another fan program (FanControl, Armoury Crate's Fan Xpert) is writing the same headers. Close it. |
| RGB page: "OpenRGB service not reachable" | No SDK server on `127.0.0.1:6742`. `Get-Service OpenRGB` should say Running (it takes 20 s or so after boot to detect devices); `Start-Service OpenRGB` from an elevated prompt, or Repair the installation if the service is gone (an upstream OpenRGB uninstaller can delete a service it thinks is its own). Its log is in `C:\Program Files\Rog20\OpenRGB\service_config\logs`. |
| RAM or motherboard lights missing from the RGB page | OpenRGB started before PawnIO was installed. Restart the service (`Restart-Service OpenRGB`, elevated) or the PC. |
| Lights flicker or get repainted | Armoury Crate's lighting, OpenRGB's own effects or another RGB tool is also writing. Turn them off (Repair with **Turn off conflicting vendor RGB software** ticked, or close the OpenRGB app if one is running next to the service). |
| A device animates in steps | It's slow per-LED (RAM, some keyboards). Give it a hardware `mode` instead. |
| Fan or pump RPM shows `--` on the screens | LibreHardwareMonitor doesn't name this board's NCT6701D yet. The pump is mapped to `Fan #6` and the radiator fans to `Fan #2` in [`Sensors.cs`](windows/Rog20Monitor/Sensors.cs); adjust for your board. |
| A screen shows `offline` in `adb devices` or stops responding | Unplug the AIO's USB cable for 10 s and plug it back in. |
| The installer's Finish window opened PowerShell | That's the prerequisites script installing what you ticked. It ends with "Press Enter to close". |

## Building from source

One script builds everything and produces the one MSI:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.2.0
# -> artifacts\Rog20Setup-1.2.0-x64.msi
```

It needs:

- the **.NET 10 SDK** (`winget install Microsoft.DotNet.SDK.10`); the WiX Toolset comes from NuGet;
- **Visual Studio 2022 or newer with the C++ x64 tools**, for OpenRGB. The free Build Tools are enough:
  `winget install Microsoft.VisualStudio.2022.BuildTools --override "--wait --quiet --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"`.
  The script finds it with vswhere and stops with that command if it's missing;
- **Qt 6.8.3** (msvc2022_64 with qt5compat) and **jom**, which it fetches into `.tools\` the first time (Qt through
  [aqtinstall](https://github.com/miurahr/aqtinstall), run by `aqt`, `uv` or Python, whichever it finds). Point
  `-ToolsDir` (or `ROG20_TOOLS`) at an existing folder with `Qt\6.8.3\msvc2022_64` and `jom` to reuse one.

What it does:

1. **OpenRGB** ([`installer/Build-OpenRGB.ps1`](installer/Build-OpenRGB.ps1)): loads the Visual Studio x64
   environment, shadow-builds `openrgb\OpenRGB.pro` with qmake and jom in `installer\obj\openrgb-build` (incremental,
   so later builds only recompile what changed; the first takes a while), then stages `OpenRGB.exe`, windeployqt's Qt
   runtime, the Qt5Compat and OpenGL DLLs windeployqt misses and the Visual C++ runtime DLLs in
   `installer\obj\openrgb-dist`. `-SkipOpenRGB` reuses that folder for installer-only changes.
2. **The apps and the MSI**: `dotnet build installer\Rog20.Installer.wixproj -c Release -p:ProductVersion=1.2.0`
   publishes both apps self-contained for win-x64 into `installer\obj\publish`, checks that the native pieces the
   engine loads by name are there (`turbojpeg.dll`, `libSkiaSharp.dll`, LibreHardwareMonitor with its embedded PawnIO
   modules) and that OpenRGB is staged, and links the MSI with the WiX Toolset v6 SDK (output in
   `installer\bin\x64\Release`, copied to `artifacts\`).

| File | |
|---|---|
| [`installer/build.ps1`](installer/build.ps1) | The one build: OpenRGB, then the apps and the MSI |
| [`installer/Build-OpenRGB.ps1`](installer/Build-OpenRGB.ps1) | Visual Studio, Qt and jom, the OpenRGB build and its staging |
| [`installer/Rog20.Installer.wixproj`](installer/Rog20.Installer.wixproj) | Publishing, version, WiX extensions, where OpenRGB and `rig\` come from |
| [`installer/Package.wxs`](installer/Package.wxs) | Layout, shortcuts, detection, the custom actions (quit, task, tray entry, OpenRGB service, vendor RGB, rig settings), upgrade rules |
| [`installer/Ui.wxs`](installer/Ui.wxs) | The wizard and its options page |
| [`installer/Install-Prerequisites.ps1`](installer/Install-Prerequisites.ps1) | The winget step after Finish, and the Start menu entry |
| [`windows/Rog20Monitor/RigSetup.cs`](windows/Rog20Monitor/RigSetup.cs) | The engine's installer commands the custom actions run: `--openrgb-service install\|remove`, `--vendor-rgb disable\|restore`, `--seed-settings` (each records what it changes in `HKLM\SOFTWARE\Rog20` and undoes exactly that) |

Pushing a tag `v1.2.0` runs [`.github/workflows/installer.yml`](.github/workflows/installer.yml), which installs Qt
with aqtinstall (cached between runs), runs the same script on a Windows runner (its Visual Studio has the C++
tools), keeps the MSI as a workflow artifact and attaches it to the GitHub release for that tag if one exists. It
can also be run by hand from the Actions tab.

### Updating OpenRGB

`openrgb/` is a squashed [git subtree](https://github.com/git/git/blob/master/contrib/subtree/git-subtree.adoc) of
the fork's `asus-astral-5090-edition20` branch. Make OpenRGB changes in the fork (where upstream's history is), then
pull them in as one commit:

```powershell
git subtree pull --prefix=openrgb https://github.com/zorrobyte/OpenRGB.git asus-astral-5090-edition20 --squash
```

To take a newer upstream OpenRGB, merge upstream (`https://gitlab.com/CalcProgrammer1/OpenRGB.git`, `master`) into
the fork's branch first, then run the same pull. Small fixes made here can go back with
`git subtree push --prefix=openrgb https://github.com/zorrobyte/OpenRGB.git <new-branch>`.

### The rig

[`rig/`](rig) is the author's rig as data: the OpenRGB profiles and the Rog20 settings the installer seeds (see
[`rig/README.md`](rig/README.md)). After changing lighting, fan curves or screen settings, run
`powershell -File rig\sync-from-system.ps1`, then commit; the next MSI carries them.

### Running from a source build

```powershell
dotnet build windows\Rog20Monitor -c Release
dotnet build windows\Rog20Control -c Release
.\windows\Rog20Control\bin\Release\net10.0-windows\Rog20Control.exe
```

The control app finds the engine next to itself (`Engine\Rog20Monitor.exe`, the installed layout) or in the
repository's build output, and "Start engine" / the startup switch register the task for whichever it found. A
source build also needs PawnIO and PresentMon (`winget install namazso.PawnIO Intel.PresentMon.Console`), and for RGB
an OpenRGB SDK server (the installed service, or `installer\obj\openrgb-dist\OpenRGB.exe --server` after
`installer\Build-OpenRGB.ps1`). The engine
runs as administrator (its manifest asks for it); run it from a console to see its log, and stop it with `--quit`.

### Tests

- `ROG20_DEMO=1 Rog20Control --selftest OUT.txt [--task NAME]`: scene registry and drawing, playlists, settings,
  the scene-priority rule, the fan and RGB editors and their settings, duration parsing and the scheduled-task XML, as PASS/FAIL lines with
  the failure count as the exit code. No screens, no engine; `--task` also registers and deletes a throwaway task.
- `ROG20_DEMO=1 ROG20_NO_HID=1 Rog20Monitor --bench 10`: the whole engine without any hardware.
- `Rog20Control --screenshot DIR [--fake-engine]`: every page as PNG (with `--fake-engine` and `ROG20_PIPE`, against
  a stand-in engine with sample fan and RGB status). The screenshots in this README come from it.

### Adding a scene

A scene is one class in `shared/Rog20.Core` (see [`Scenes/ClockScene.cs`](shared/Rog20.Core/Scenes/ClockScene.cs)):

1. Implement `IScene`: a stable `Id`, a `Name`, a one-line `Description`, the `Targets` it supports (`Gpu`, `Aio`
   or `Both`), and `DrawGpu` (2240x1080) and/or `DrawAio` (2240x2160, top screen above bottom). Use the `Gfx`
   palette and helpers and keep text at 44 px or larger.
2. Build. `SceneRegistry` finds the class by reflection: the engine can play it, and the control app lists it in
   the gallery and the playlist editor.
3. Preview it without any screens (synthetic sensors, no admin):
   `ROG20_DEMO=1 ROG20_NO_HID=1 Rog20Monitor --preview-scene <id> <dir>` writes full-resolution PNGs of both
   targets at 0, 1 and 2.5 s; add `--preview-anim 5` for a frame sequence, or run
   `docs\make-scene-gifs.ps1 <id>` for the README's PNG and GIF.

## Repository layout

| Path | |
|---|---|
| `windows/Rog20Monitor` | The engine |
| `windows/Rog20Control` | The control app |
| `shared/Rog20.Core` | Scenes, drawing, settings, fan math, the control protocol (shared by the engine, the app and the Android renderer) |
| `openrgb` | Our OpenRGB fork (GPL-2.0), a squashed git subtree of [zorrobyte/OpenRGB](https://github.com/zorrobyte/OpenRGB) `asus-astral-5090-edition20`; built by the installer and run as the `OpenRGB` service |
| `rig` | The author's rig as data: OpenRGB profiles and Rog20 settings the installer seeds, `sync-from-system.ps1`, small dev tools |
| `installer` | The one build (`build.ps1`, `Build-OpenRGB.ps1`) and the MSI |
| `android` | The shelved on-screen renderer (Rog20Screen) and tools |
| `windows/PROTOCOL.md` | The screen protocol write-up |
| `docs` | README media; `docs/rog-edition-20` and `docs/scenes` are this app's |

## License

Everything in this repository is [MIT](LICENSE), **except [`openrgb/`](openrgb)**, which is OpenRGB and stays under
its own licence, the [GNU GPL v2](openrgb/LICENSE) (with the third-party licences of its `dependencies/`). The two
are separate programs that only talk over OpenRGB's network SDK protocol. The MSI ships them side by side as an
aggregate, and the complete corresponding source of the OpenRGB build in it is this repository's `openrgb/` at the
commit the MSI was built from. The Qt and Visual C++ runtime DLLs next to OpenRGB.exe are redistributed under their
own terms (Qt under the LGPL v3, unmodified and loaded as DLLs; Microsoft's Visual C++ redistributable licence).

## Disclaimer

Unofficial and not affiliated with ASUS. It only uses the screens' own USB interface the way InfoHub does and never
flashes anything, but you're poking at hardware with reverse-engineered protocols. Fan control can overheat
components if the curves are wrong: check them against your hardware before switching it on. The OLED safeguards
reduce burn-in risk; they don't remove it.
