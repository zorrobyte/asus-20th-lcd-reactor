# rig/

The author's ROG Edition 20 rig as data, shipped in the MSI (see the main [README](../README.md)).

| Path | What the installer does with it |
|---|---|
| `profiles/*.json` | OpenRGB profiles, copied into the OpenRGB service's `service_config\profiles` if a profile of that name isn't there yet. `rig-green` becomes the service's startup and resume profile unless one is already set. It also holds the motherboard ARGB header LED counts (case 80, PSU 18, fans 24). |
| `config/rog20/settings.json`, `pins.json` | With **Use this rig's settings** ticked: copied into `%AppData%\Rog20Monitor` only if there's no `settings.json` there yet (screens, playlists, fan curves, lighting). Never overwrites anything. |
| `sync-from-system.ps1` | Copies the live profiles and settings back here. Run it after changing lighting, fan curves or screen settings, then commit. |
| `tools/` | Dev helpers, not installed (below). |

```powershell
powershell -ExecutionPolicy Bypass -File rig\sync-from-system.ps1
git add rig; git commit -m "Update rig settings"; git push
```

## Tools

| Script | What it does |
|---|---|
| `orgb_profile.py load\|save <name>` | Loads or saves a profile on the OpenRGB service. Standard library only (SDK protocol 6 plus the local-client flag, which openrgb-python can't send). |
| `headset_flash.py [interval]` | Flashes the Razer Kraken headset red and green (needs `openrgb-python`). |
| `nvprobe.py` | Read-only NvAPI I2C probe that checks for the ENE controller at 0x67 on the GPU. |

## Not covered

- If Razer Synapse is reinstalled, set each device's lighting brightness to **Off**, or it overrides OpenRGB at boot.
- Armoury Crate itself: the installer can disable its services (**Turn off conflicting vendor RGB software**), but to
  remove it use ASUS's [Armoury Crate Uninstall Tool](https://dlcdnets.asus.com/pub/ASUS/mb/14Utilities/Armoury_Crate_Uninstall_Tool.zip).
- If a profile ever loses the ARGB LED counts, re-measure them with OpenRGB's zone resize dialog, one header at a time.
