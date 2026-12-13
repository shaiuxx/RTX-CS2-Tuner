# RTX CS2 Tuner

Standalone Windows utility that applies and restores Counter-Strike 2 NVIDIA driver profile settings for NVIDIA GeForce RTX 20, 30, 40, and 50 Series GPUs.

![RTX CS2 Tuner](assets/screenshot.png)

## What It Does

RTX CS2 Tuner configures Counter-Strike 2 driver-level profile settings directly through NVIDIA's official driver profile database, using the same profile system as the NVIDIA Control Panel and NVIDIA App. Alongside standard profile entries, it applies undocumented, hidden NVIDIA driver settings tailored to each GeForce RTX generation (RTX 20, 30, 40, and 50 Series) that are not exposed in normal driver menus or NVIDIA Profile Inspector.

## Anti-Cheat Safety

- **Driver Settings Only**: Only modifies Counter-Strike 2 profile settings inside the official NVIDIA driver settings database.
- **No Game File or Memory Changes**: Does not touch Counter-Strike 2 game files, does not inject DLLs, does not hook DirectX, does not read or write game memory, and does not run in the background while you play.

## Choose a version

Both versions have the same features and run on 64-bit Windows.

| Download | .NET requirement |
| --- | --- |
| `RTXCS2Tuner-Portable.exe` | Includes the .NET runtime. No separate installation is needed. |
| `RTXCS2Tuner-Lite.exe` | Requires **.NET 8 Desktop Runtime (Windows x64)**. [Download it from Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/8.0). |

For **Lite**, select **.NET Desktop Runtime 8.0** → **Windows** → **x64**. If the app prompts you to install or update .NET, run the installer and reopen Lite. The classic .NET Framework included with Windows does not satisfy this requirement. You do not need Visual Studio or the .NET SDK to run either version.

## How to Use

1. **Close Counter-Strike 2** if it is running (NVIDIA loads driver profile settings when the game starts).
2. **Launch the Portable or Lite executable** and accept the Windows Administrator prompt (required by NVIDIA's driver profile service to save changes).
3. **Automatic First-Launch Backup**: On your first launch, the app detects your RTX GPU and automatically saves your current Counter-Strike 2 driver settings to `%AppData%\RTXCS2Tuner\initial_cs2_backup.json` before anything is changed.
4. **Apply Settings (`Tune CS2`)**: Click **Tune CS2**. Once the status confirms the profile has been tuned, **close the app** and launch Counter-Strike 2.
   - *Note:* You do **not** need to run the app every time you play. Only re-run **Tune CS2** after updating or reinstalling your NVIDIA GPU driver.
5. **Restore My Defaults** opens a preview. Choose the initial settings or undo the last tune, review the changes, then confirm. Cancel to leave the driver untouched.

## Tune options and preview

Both Keep checkboxes start unchecked on every launch. The pending count reflects changes to CS2 overrides. An override can have the same value as an inherited setting. **Tune CS2** checks the live profile again before writing. The checkboxes apply only to tuning.

- **Keep Reflex config** preserves the driver's low latency mode, experimental low latency flags, ultra low latency and pre-render limit. The [in-game NVIDIA Reflex option](https://www.nvidia.com/en-us/geforce/news/gfecnt/20239/counter-strike-2-released-featuring-nvidia-reflex/) is managed by CS2 and is never edited by this tool.
- **Keep Gsync** skips all seven G-SYNC and variable refresh rate entries in the preset, including inherited values. The separate vertical sync setting remains part of the preset.

**Advanced** opens a side panel listing the current value, source, preset value and proposed action for each setting. All entries start enabled. Uncheck an entry to preserve it, including entries that would otherwise be cleared. **All** and **None** apply to visible, unlocked rows. The Keep options temporarily lock their respective groups. Selections survive closing the panel and reset on the next launch.

The app uses NVIDIA driver names when available. Additional labels were adapted from the [NVIDIA Profile Inspector settings reference](https://nvprofileinspector.com/settings/) by nvprofileinspector.com, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Settings without a verified name are labeled as undocumented and identified by hexadecimal ID.

## Two backups

The app maintains two files in `%AppData%\RTXCS2Tuner\`.

- `initial_cs2_backup.json` captures the original CS2 overrides, the driver values and their sources. Older files containing only overrides can be expanded once if the live overrides still match and no applied backup exists. The original values and date are retained. The additional values have their own capture time.
- `applied_cs2_backup.json` saves the pre-tune values and affected IDs before driver writes. Until verification succeeds, it is marked pending and can be used for recovery. A successful tune adds the verified state and selected options. A tune with zero changes leaves both files intact.

On startup, the app compares the current values and sources with both snapshots. The pending count uses the currently selected options, so it can be nonzero even if the last tune still matches.

**Original backup** restores settings covered by this tool. **Before last tune** covers only the IDs in the last tuning operation. Both leave unrelated profile entries alone. The app restores inherited values by removing CS2 overrides. If a known inherited value has changed, the app uses a CS2-specific override to reproduce the saved value. No global settings are changed. Where NVAPI reports no value or default, the backup records the absence of a value. The tool cannot recover a historical value the driver never exposed.

Older installations may have a recovery copy of the original in `%LocalAppData%\RTXCS2Tuner\initial_cs2_backup.original.json`. This file remains a read-only fallback. New installations do not create it. If only the applied snapshot survives, the app blocks tuning until the original is recovered. When no files exist, a match on at least 90% of shared, non-optional preset values is treated as evidence of previous tuning. This detection is a heuristic.

## Activity log

**Show log** expands the session log, which starts hidden. **Tune CS2** and **Restore My Defaults** show progress and reload the profile after saving. The log lists changes to CS2 overrides, with the previous and saved values. A verification warning shows any difference between the requested and saved values.

**Compare backup** shows differences from the original and the last applied profile without writing settings. This includes changes made outside the app. **Copy log** copies the current session to the clipboard. The log clears when the app closes.

`no override` means CS2 has no custom value for that setting. A saved value alone cannot confirm its effect in the game.

## Requirements

- Windows 10 or Windows 11 (64-bit)
- NVIDIA GeForce RTX 20, 30, 40, or 50 Series GPU
- NVIDIA driver with profile support through NVAPI. The app does not enforce a minimum version. Older drivers such as 617.xx may reject some undocumented settings.
- Administrator privileges

## Building from Source

Requires the .NET 8 SDK on Windows:

```powershell
dotnet publish src/RTXCS2Tuner/RTXCS2Tuner.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```
