# On-screen rendering (experimental, shelved)

> **Status (2026-10-21): shelved. The screens are back to stock and the engine streams JPEGs over HID,
> which is the default and has been reliable for hours at a time.** Everything below is kept so the work
> can be picked up again. The open problem is at the bottom.

Each ROG Edition 20 screen is an Android 13 computer (Rockchip RK3562, quad Cortex-A53, Mali-G52 MP1,
2 GB RAM). Drawing the dashboards on the screen itself gives the full 2240x1080 at 60 fps instead of
JPEGs at 1120x540 and about 22 fps, with the PC only sending readings (an ADB-forwarded socket).

| Path | Resolution | Displayed fps | Notes |
|---|---|---|---|
| JPEG over HID (default) | 1120x540, upscaled | ~22 | Stable; uses only the image link ASUS's software uses |
| `Rog20Native` (plain Java, Android view drawing) | 2240x1080 | **60** | Monitor scene ported; see open problem |
| `Rog20Screen` (.NET for Android + SkiaSharp GL) | 2240x1080 | 60 | Superseded by Rog20Native |

## Getting an app onto the screens

The firmware refuses app installs:

- A vendor check in `services.jar` drops every install once boot has finished
  (`if (Build.IS_USER && getApkInstallFinish()) return;`), so `adb install` and `pm install` hang forever.
- At boot, `/data/app` is scanned in "known packages only" mode, so copied-in apps are deleted.

What it does allow: apps on the system partitions are always registered at boot. And these screens ship
with an unlocked bootloader (`ro.boot.verifiedbootstate=orange`), no dm-verity (plain `linear`
device-mapper targets), permissive SELinux and root ADB.

`/product` can be remounted read-write, but it is full (no free inodes, and its remaining blocks are
ext4's reserve: a new directory fails with ENOSPC), so an unused stock app's slot is reused, the photo
screensaver **PhotoTable**:

```
/product/app/PhotoTable/Rog20Screen.apk -> /data/rog20/Rog20Screen.apk
/product/app/PhotoTable/lib             -> /data/rog20/lib
```

After one reboot PackageManager registers `com.zorrobyte.rog20screen` as a system app. Code-only updates
are a push to `/data/rog20` plus an app restart. **Manifest changes** need
`rm -rf /data/system/package_cache/*` and a reboot: Android caches parsed packages per directory, and
`/product/app/PhotoTable`'s timestamp never changes, so it otherwise keeps the old manifest.

Rules: back up a screen's `product` partition before modding it (`dd if=/dev/block/mapper/product`, pull,
compare SHA-256); never touch `uboot`, `boot`, `recovery`, `vbmeta` or the `super` metadata; leave
`/product` read-only. For the AIO screens ASUS's V1.0.8 firmware (S1/S2 OTA zips) restores everything
through the untouched recovery. No firmware file exists for the Astral 5090 panel, so it was never modded.

## Back to stock

`restore-stock.sh` writes a screen's original `product` image back, verifies it by reading the partition
back (SHA-256), deletes `/data/rog20` and the package cache, and reboots. Both AIO screens were restored
this way on 2026-10-21 and verified (`PhotoTable` and `Gallery2` back, our package gone):

```powershell
adb -s <serial> push F:\ROG-Edition-20\05-Device-Backups\<serial>\product.img /data/local/tmp/product.img
adb -s <serial> push android\restore-stock.sh /data/local/tmp/   # LF line endings
adb -s <serial> shell sh /data/local/tmp/restore-stock.sh <sha256 of product.img>
```

## Rog20Native (plain Java)

`android/Rog20Native`: Java, no Gradle (`build.ps1` uses the SDK's aapt2, javac, d8, zipalign, apksigner),
signed with the Xamarin debug key so it takes over the .NET app's registration. It draws through Android's
own hardware-accelerated view drawing, so there is no OpenGL of our own. `Monitor.java` is a line-for-line
port of `Panels.cs` (GPU panel and both AIO halves) with the same Barlow fonts; `State.java` parses the
engine's `ScreenUpdate` JSON lines and smooths them like `DashboardState`. Run the engine with `--native`
(it then sends nothing over HID at all).

`watchdog/` is an on-screen ADB watchdog: an init rule in `/product/etc/init` (room made by removing the
unused stock gallery, `Gallery2`, which `install-watchdog.ps1` backs up first) runs `/data/rog20/watchdog.sh`
as root. If the app's heartbeat goes stale while USB is still configured, ADB has wedged; it saves logcat
and dmesg to `/data/rog20/wedge-logs` and reboots the screen cleanly. It worked (`sys.boot.reason` was
`reboot,rog20-adb-watchdog` and ADB came back without a power cycle). Restarting only `adbd` is not safe:
the firmware's init rules unbind the whole USB gadget when adbd stops, including the HID function HomeUI
holds open, which is the kernel-panic path in `PROTOCOL.md`.

## What went wrong along the way (and what was fixed)

- **Black screens with SkiaSharp.** Relaunching the running app (`am start`) paused and resumed it,
  GLSurfaceView made a new EGL context, and SkiaSharp's `SKGLSurfaceView` kept its `GRContext`, so Skia
  used dead GL objects: only plain fills drew, with no GL error. Fixed in `Rog20Screen/GlView.cs`; moot now
  that the native app has no GL of its own.
- **Windows USB selective suspend** put the idle AIO USB device to sleep once nothing went over HID, and
  the screens' adbd never recovered (`DeviceSelectiveSuspended=1` on the AIO). Disabled on AC with
  `powercfg /setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0`.
- **ADB 37.0.1 on Windows** switched to a brand-new USB backend (`libadbusb`). Set `ADB_USB_LEGACY=1`
  (user environment) to use the old backend; not yet tested with both AIO screens streaming.

## Open problem: ADB dies when both AIO screens stream

With the native app on **one** AIO screen, the ADB data link ran for minutes at 50-60 fps. With **both**
streaming at once, both screens lost ADB within 2-4 seconds, every time: Android kept running (the app
drew, then showed "waiting for PC"), nothing was logged on the screens, and the screens' ADB never came back
without a reboot. Sometimes a screen dropped off USB entirely and needed a power cycle. Short ADB jobs
(pushes, shell commands, even 270 MB image pushes) were fine; long-lived forwarded streams to two screens
at once were not. The two AIO screens sit behind one USB hub inside the AIO.

Next steps if this is picked up again: test with `ADB_USB_LEGACY=1` (the old Windows USB backend), and
with the watchdog's saved logs from a wedge (`/data/rog20/wedge-logs`); stagger or batch the two screens'
writes; try the screens on separate USB ports (they share the AIO's internal hub, so this may need the
AIO's USB cable on a different controller).
