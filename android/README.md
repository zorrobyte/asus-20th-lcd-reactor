# Rog20Screen: rendering on the screens themselves

Each ROG Edition 20 screen is an Android 13 computer (Rockchip RK3562, Mali-G52). Rog20Screen is a .NET for
Android app that draws the dashboards on the screen's own GPU at the full 2240x1080 and 60 fps, fed sensor
readings by the PC over an ADB-forwarded socket, instead of decoding streamed JPEGs at half resolution
and about 23 fps.

| Path | Resolution | Displayed fps | Draw time |
|---|---|---|---|
| JPEG over HID (default) | 1120x540, upscaled | ~23 | PC side |
| Rog20Screen, Skia GL view | 2240x1080 | **60** | 8.7 ms with blur glows |

## Why installing it takes a firmware tweak

The screen firmware refuses app installs:

- A vendor check in `services.jar` drops every install once boot has finished
  (`if (Build.IS_USER && getApkInstallFinish()) return;`), so `adb install` and `pm install` hang forever.
- At boot, `/data/app` is scanned in "known packages only" mode, so copied-in apps are deleted.

What the firmware does allow: apps found on the system partitions are always registered at boot. And these
screens ship with an unlocked bootloader (`ro.boot.verifiedbootstate=orange`), no dm-verity (plain `linear`
device-mapper targets), permissive SELinux and root ADB.

## The method

`/product` can be remounted read-write, but its ext4 image has no free inodes, so an unused stock app's
slot is reused: the photo screensaver **PhotoTable**.

```
/product/app/PhotoTable/Rog20Screen.apk -> /data/rog20/Rog20Screen.apk
/product/app/PhotoTable/lib             -> /data/rog20/lib            (arm64/*.so unpacked from the APK)
```

After one plain reboot, PackageManager registers `com.zorrobyte.rog20screen` as a system app. All .NET code
lives in `lib/arm64/libassembly-store.so`, so code updates are a push to `/data/rog20` plus an app restart.
Changes to the manifest or Java side need another reboot.

**Before modding a screen, back up its `product` partition** (`dd if=/dev/block/mapper/product ...`, then
pull it and compare SHA-256 hashes). To undo: remount `/product` read-write, delete the two symlinks, and
reboot, or write the backup image back. For the AIO screens, ASUS's official V1.0.8 firmware (S1/S2 OTA
zips) restores everything through the untouched recovery partition. No firmware file exists for the Astral
5090 panel, so mod it last and most carefully.

Never touch `uboot`, `boot`, `recovery`, `vbmeta` or the `super` partition metadata.

## Build

```powershell
dotnet workload install android
cd android\Rog20Screen
dotnet build -c Release -f net10.0-android -p:AndroidSdkDirectory=$env:USERPROFILE\Android\sdk "-p:JavaSdkDirectory=C:\Program Files\Eclipse Adoptium\jdk-21.0.12.101-hotspot"
```
