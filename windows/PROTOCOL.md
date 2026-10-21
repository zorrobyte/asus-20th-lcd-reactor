# ROG Edition 20 screen protocol

Covers the Ryujin 360 Edition 20 AIO (top and bottom screens) and the Astral RTX 5090 Edition 20 panel.
Sources: USB captures of ASUS InfoHub 1.0.2 (USBPcap), a decompile of the on-screen app HomeUI
(`com.baiyi.homeui.hshomeui`, jadx), InfoHub's own log, and testing against the hardware with
[Rog20Monitor](Rog20Monitor).

## Devices

| Device | VID:PID | Notes |
|---|---|---|
| Astral RTX 5090 panel | `0B05:1E5A` | |
| Ryujin AIO top | `0B05:1E2C` | product string `HID Interface USB2` |
| Ryujin AIO bottom | `0B05:1E2C` | product string `HID Interface USB1` |

Each screen is a Rockchip RK3562 running Android 13 with a 2240x1080 60 Hz AMOLED panel (320 dpi). On USB
it's a composite device: HID on interface 0 (vendor usage page `0xFF00`) plus ADB on interface 1. HID
traffic is 1024-byte interrupt transfers on endpoint `0x01`. There is no report-ID byte on the wire; with
hidapi or HidSharp, write a leading `0x00` (1025 bytes per write).

On the device, HomeUI reads `/dev/hidg0` (gadget function `hid.gs0`, `report_length 1024`) and routes each
report by its first byte: `0x5A` is a command, `0x5C` is an image chunk, anything else is dropped.

## Image frames (`0x5C`)

```
off 0      0x5C
off 1-2    big-endian payload_len + 21   (0x03FD = 1021 for a full 1000-byte chunk)
off 3      counter, ignored by the screen (InfoHub's increments slowly)
off 4-5    big-endian chunk count for this image
off 6-7    big-endian chunk index, 0-based
off 8      0x01
off 9-23   0x00
off 24..   JPEG bytes (<= 1000), last chunk zero-padded to 1024
```

- Chunks are appended in arrival order; the image is complete when `index == count - 1` and is decoded with
  `BitmapFactory`, so JPEG, PNG or WebP all work. Maximum image size is 1 MiB.
- No acknowledgement and no checksum. An image whose first chunk arrives while the previous image is still
  decoding is dropped.
- If nothing arrives for 5 s, HomeUI plays `/system/media/video/standby.mp4` (when `waterBlockScreen` and
  `displayInSleep` are both on) or goes black.
- Two writers interleaving chunks corrupt every frame.

### Frame size and on-device decoding

Decoding on the RK3562 is the bottleneck. Frames displayed per second, read from
`dumpsys SurfaceFlinger` on each device while streaming at up to 30 fps:

| Frame size | 5090 panel | AIO top | AIO bottom |
|---|---|---|---|
| 2240x1080 | 8.8 | 7.4 | 7.4 |
| 1680x810 | 13.2 | 11.3 | 11.3 |
| 1344x648 | 23.1 | 15.6 | 15.6 |
| 1120x540 | 22.7 | 22.7 | 23.1 |

InfoHub sends 1120x540 JPEGs of 60-80 KB at about 21 fps per screen. The USB link sustains about 4 MB/s
per screen (a 2240x1080, 218 KB frame went through at about 18 fps), so USB isn't the limit.

## Commands (`0x5A`)

```
5A | len_hi len_lo | escaped(payload) | escaped(checksum) | 5A      (zero-padded to 1024)
len      = payload_len + 5
checksum = (len_hi + len_lo + sum(payload)) & 0xFF      (HomeUI does not verify it)
escaping = 5A -> 5B 01, 5B -> 5B 02, applied to payload and checksum only
payload  = "POST <cmd> 1\r\nSeqNumber=N\r\nDate=<ms>\r\nContentType=json\r\nContentLength=n\r\n\r\n<json>"
reply    = "1 200|400\r\nAckNumber=N+1\r\n[ContentType=json\r\n]ContentLength=n\r\n\r\n<json>"
```

The whole frame must fit in one report. Only `POST` is handled, the parser needs the second space after the
command name, and unknown commands get no reply. There's no authentication or version check.

> **Length bytes are not escaped.** If `len_hi` or `len_lo` is `0x5A`/`0x5B` (a total length of 90 or 91
> bytes, for example), HomeUI treats it as a frame marker, throws `ArrayIndexOutOfBoundsException` in
> `HidDataConvert.getDataByFrame` and dies. On firmware V1.0.6-V1.0.8 its death can trigger a kernel panic
> (`list_del corruption`, `kernel BUG at lib/list_debug.c:61`, in `cd_forget` while `/dev/hidg0` is
> released), rebooting the screen. Senders must avoid those lengths; padding the JSON body with spaces
> works.

| Command | Request body | Effect / reply |
|---|---|---|
| `conn` | none | 200 `{"OS":"Android","space":...,"brightness":0-100,"degree":90,"bootFinish":1,"displayInSleep":0/1,"waterBlockScreen":0/1,"sn":...,"version":{"app":...,"firmware":...,"sdk":...,"hardware":...}}` |
| `brightness` | `{"value":0-100}` | Sets and persists brightness |
| `getBrightness` | none | `{"brightness":n}` |
| `config` | `{"waterBlockScreen":{"displayInSleep":bool,"brightness":int}}` | Both settings at once |
| `power` | `{"event":"suspend\|shutdown\|lock-screen\|resume\|unlock-screen"}` | Sleep: standby video at no more than 50% brightness if `displayInSleep`, else brightness 0; resume restores |
| `waterBlockScreen` | `{"enable":bool}` | Screen on/off, persisted |
| `displayInSleep` | `{"enable":bool}` | Standby video vs. black, persisted |
| `realtimeDisplay` | `{"enable":true}` | 200, no action |
| `transported` | none | Starts an OTA check of `/storage/emulated/0/update.zip`; replies later with `{"state":"success\|failure"}` |
| `upgrade` | `{"enable":true}` | Installs the OTA |

## Firmware updates (as InfoHub does them)

The 1.29 GB "AIO Firmware File" bundle contains `ROG_Edition_20_AIO_S1_Firmware_File.zip` and
`..._S2_...zip`, which are Android block-OTA packages (`system.new.dat.br`, `RKLoader.bin`, `uboot.img`, ...)
for device `cm30`. InfoHub pushes S1 to the bottom screen and S2 to the top one over **ADB** as
`/sdcard/update.zip`, then uses `transported`/`upgrade`; the screens reboot into recovery to install. The only
content difference between S1 and S2 is each screen's half of the standby/boot animation.

## Where InfoHub gets its numbers

All rendering happens on the PC; the screens receive pictures, never values.

- **HWiNFO SDK**, shipped as `lib\BYMonitor64.dll`, polled every 1 s: CPU, GPU, memory, drives, network,
  motherboard voltages and fans, including the AIO pump (`W_PUMP+` on the motherboard header).
- **GPU Tweak III shared memory** (`Global\GT3_ThirdParty_Data_V1`): Astral GPU mode and power-detector state.
- **PresentMon**: FPS.

Its native add-on (`node-by-addons`, Rust) contains the HID transport (hidapi) and a libjpeg-turbo encoder.
