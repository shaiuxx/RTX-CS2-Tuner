# RTX CS2 Tuner

Standalone Windows utility that applies, customizes, and restores Counter-Strike 2 NVIDIA driver profile settings for NVIDIA GeForce RTX 20, 30, 40, and 50 Series GPUs.

![RTX CS2 Tuner](assets/screenshot.png)

## What It Does

RTX CS2 Tuner configures Counter-Strike 2 driver-level profile settings directly through NVIDIA's official driver profile database, using the same profile system as the NVIDIA Control Panel and NVIDIA App. Alongside standard profile entries, it applies undocumented, hidden NVIDIA driver settings tailored to each GeForce RTX generation (RTX 20, 30, 40, and 50 Series) that are not exposed in normal driver menus or NVIDIA Profile Inspector, and scales the fast CPU-to-GPU upload ring ceiling (`0x00DB3858`) automatically based on your GPU's detected memory bus width.

## Features

- **Live CS2 Profile Detection & Comparison (`View Profile` / `Use Defaults`)**: Automatically inspects your active Counter-Strike 2 NVIDIA driver profile on startup, highlights whether it matches or differs from tuner defaults, displays a side-by-side comparison (`Your Live Value -> Tuner Default`), and lets you either preserve your custom live overrides or stage tuner defaults in one click.
- **9 Grouped Optimization Modules + Select All**: Toggle individual functional categories (`RTX Architecture`, `Reflex & Pacing`, `G-SYNC & VRR`, `V-Sync & Display`, `DX11 Threading`, `VRAM & rBAR`, `Power & Clocks`, `Shaders & Textures`, `Overlays & Filters`) or switch all modules at once.
- **Advanced Mode (Preset Picker & Inline `0x` Hex Editor)**: Unlock per-module customization to toggle individual settings, choose from curated preset hex options via the dropdown, or double-click any value to type a custom `0x` hex value directly.
- **Non-Destructive Backup & Restore Preview**: Automatically saves your original Counter-Strike 2 driver profile on first launch (`%AppData%\RTXCS2Tuner\initial_cs2_backup.json`) and captures a pre-tune snapshot (`last_before_tune_backup.json`) before every apply. Clicking **Restore Defaults** opens a diff preview (**Original First-Boot Backup** or **Before Last Tune**) and reverts only settings managed by RTX CS2 Tuner so unrelated custom overrides stay untouched.
- **Session Activity Log**: Read-only audit log of hardware detection, applied settings, post-save readback verification, and live **Compare Backup** diffs.
- **Linked Settings Reference Window (`Reference ↗`)**: Searchable in-app reference covering all 103 active settings, including **Undocumented (28)**, **Driver 621+ (9)**, and per-generation tabs.
- **Driver Compatibility (`570.00+` / `617.xx+`, `621.40+` Recommended)**: Runs cleanly on older drivers while clearly marking the 9 settings that require newer Driver 621 builds (`621.24+` / `621+`).
- **GitHub Update Check + Toggleable Auto-Check**: Top-right **Check for Updates** button checks GitHub Releases and opens the release page only when clicked, with an **Auto-check updates** toggle persisted to `%AppData%\RTXCS2Tuner\settings.json`.

## Settings & Hex Options Reference

For the full list of every driver setting applied per GeForce RTX generation, including the **Settings Requiring NVIDIA Driver 621+ (9 Settings)** table and the **28 non-public undocumented settings** (not present in public setting lists or community `Reference.xml` packs) with hex IDs, applied values, stock defaults, available options, and descriptions, see [**Reference.md**](Reference.md).

## Anti-Cheat Safety

- **Driver Settings Only**: Only modifies Counter-Strike 2 profile settings inside the official NVIDIA driver settings database.
- **No Game File or Memory Changes**: Does not touch Counter-Strike 2 game files, does not inject DLLs, does not hook DirectX, does not read or write game memory, and does not run in the background while you play.

## How to Use

1. **Close Counter-Strike 2** if it is running (NVIDIA loads driver profile settings when the game starts).
2. **Launch `RTXCS2Tuner-Portable.exe`** (standalone, no runtime required) or **`RTXCS2Tuner-Lite.exe`** (requires .NET 8 Desktop Runtime) and accept the Windows Administrator prompt (required by NVIDIA's driver profile service to save changes).
3. **Automatic First-Launch Backup**: On your first launch, the app detects your RTX GPU, memory bus width, VRAM, and driver version, and automatically saves your current Counter-Strike 2 driver settings to `%AppData%\RTXCS2Tuner\initial_cs2_backup.json` before anything is changed.
4. **Apply Settings (`Tune CS2`)**: Leave all 9 modules enabled for the full preset, or turn on **Advanced Mode** to customize individual settings and hex values, then click **Tune CS2**. Once verified, **close the app** and launch Counter-Strike 2.
   - *Note:* You do **not** need to run the app every time you play. Only re-run **Tune CS2** after updating or reinstalling your NVIDIA GPU driver.
5. **Revert Anytime (`Restore Defaults`)**: With Counter-Strike 2 closed, open the app and click **Restore Defaults** to preview changes and revert either to your **Original First-Boot Backup** or **Before Last Tune**.

## Requirements

- Windows 10 or Windows 11 (64-bit)
- NVIDIA GeForce RTX 20, 30, 40, or 50 Series GPU
- NVIDIA Driver 570.00+ / 617.xx+ (**Driver 621.40+ recommended** so all 9 Driver 621+ settings are active)
- Administrator privileges
- .NET 8 Desktop Runtime (only required for `RTXCS2Tuner-Lite.exe`; not required for `RTXCS2Tuner-Portable.exe`)

## Building from Source

Requires the .NET 8 SDK on Windows:

```powershell
.\build-releases.ps1
```

This outputs both `publish/releases/RTXCS2Tuner-Portable.exe` (self-contained) and `publish/releases/RTXCS2Tuner-Lite.exe` (framework-dependent).
