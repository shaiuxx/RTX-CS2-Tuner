# RTX CS2 Tuner

Standalone Windows utility that applies and restores Counter-Strike 2 NVIDIA driver profile settings for NVIDIA GeForce RTX 20, 30, 40, and 50 Series GPUs.

![RTX CS2 Tuner](assets/screenshot.png)

## What It Does

RTX CS2 Tuner configures Counter-Strike 2 driver-level profile settings directly through NVIDIA's official driver profile database, using the same profile system as the NVIDIA Control Panel and NVIDIA App. Alongside standard profile entries, it applies undocumented, hidden NVIDIA driver settings tailored to each GeForce RTX generation (RTX 20, 30, 40, and 50 Series) that are not exposed in normal driver menus or NVIDIA Profile Inspector.

## Anti-Cheat Safety

- **Driver Settings Only**: Only modifies Counter-Strike 2 profile settings inside the official NVIDIA driver settings database.
- **No Game File or Memory Changes**: Does not touch Counter-Strike 2 game files, does not inject DLLs, does not hook DirectX, does not read or write game memory, and does not run in the background while you play.

## How to Use

1. **Close Counter-Strike 2** if it is running (NVIDIA loads driver profile settings when the game starts).
2. **Launch `RTXCS2Tuner.exe`** and accept the Windows Administrator prompt (required by NVIDIA's driver profile service to save changes).
3. **Automatic First-Launch Backup**: On your first launch, the app detects your RTX GPU and automatically saves your current Counter-Strike 2 driver settings to `%AppData%\RTXCS2Tuner\initial_cs2_backup.json` before anything is changed.
4. **Apply Settings (`Tune CS2`)**: Click **Tune CS2**. Once the status confirms the profile has been tuned, **close the app** and launch Counter-Strike 2.
   - *Note:* You do **not** need to run the app every time you play. Only re-run **Tune CS2** after updating or reinstalling your NVIDIA GPU driver.
5. **Revert Anytime (`Restore My Defaults`)**: With Counter-Strike 2 closed, open `RTXCS2Tuner.exe` and click **Restore My Defaults** to restore the exact Counter-Strike 2 driver settings backed up on your first launch.

## Activity log

**Tune CS2** and **Restore My Defaults** show progress and reload the profile after saving. The log lists changes to CS2 overrides, with the previous and saved values. A verification warning shows any difference between the requested and saved values.

**Compare backup** shows differences between the initial backup and the current profile without writing settings. This includes changes made outside the app. **Copy log** copies the current session to the clipboard. The log clears when the app closes.

NVIDIA provides names for some settings. Others appear by hexadecimal ID only. `no override` means CS2 has no custom value for that setting. A saved value alone cannot confirm its effect in the game.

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
