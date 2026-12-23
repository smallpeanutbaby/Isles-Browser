# Isles Browser Kernel

Patch series and build scripts for compiling the Isles Browser Chromium kernel.

## Directory Layout

| Path | Description |
|---|---|
| `patches/CHROMIUM_VERSION` | Pinned upstream Chromium tag (`159.0.8154.59`) |
| `patches/series` | Exact patch application order |
| `patches/fury/` | Unmodified BSD-3-Clause patch series from Fury `core/patches/` (v0.10.3, commit `2b6f9c9d`); license in `patches/fury/LICENSE`. `0900-branding.patch` and `0033-client-rects.patch` are intentionally excluded from `series`. |
| `patches/isles/` | Isles Browser branding (`isles-0020-branding.patch`) and hardening patches (fail-closed validation, anonymous pipe config, WebRTC UDP gate, typeface font filter, persona voices, WebGPU consistency, glyph-advance noise, exit code 78, Chromium 159 Z-order fix) |
| `args/windows-x64-oss.gn` | Open-source codecs only (`proprietary_codecs = false`, `ffmpeg_branding = "Chromium"`) |
| `args/windows-x64-full.gn` | Full H.264/AAC compatibility for local/personal builds (`proprietary_codecs = true`, `ffmpeg_branding = "Chrome"`) |
| `scripts/` | Patch application, config key validation, Chromium fetch, build, and local kernel sync scripts |
| `current/` (ignored) | Locally synced kernel binaries (never committed to git) |

## Branding & Licensing Compliance

- **No Fury AGPL code**: Only `core/patches/` (BSD-3-Clause) is used.
- **Independent branding**: `fury/0900-branding.patch` is excluded from `series` and replaced by `isles/isles-0020-branding.patch` (`Isles Browser`) and `isles/isles-0023-app-icon.patch` (original geometric archipelago multi-resolution Windows `.ico`).
- **No Widevine redistribution**: `bundle_widevine_cdm = false` in all GN profiles. Never commit or ship `widevinecdm.dll`.
- **No hardcoded CDM key**: `alternate_cdm_storage_id_key` is generated/injected at build time by `scripts/build.ps1` (or via `$env:ISLES_CDM_STORAGE_ID_KEY`).

## Build Workflow (Windows x64)

Prerequisites: pre-installed `depot_tools` under `<Root>\depot_tools` (providing `gclient.bat`, `gn.bat`, and `autoninja.bat`) and the Visual Studio Windows C++ toolchain + Windows SDK (`-VsInstall` / `$env:vs2026_install`). Always keep the Chromium source checkout in a short ASCII path (for example `D:\chromium\src`) and run all commands below from the **repository root**.

```powershell
# 1. Fetch pinned Chromium source (protects dirty checkouts when switching tags; pass -ForceReset explicitly to reset during a tag switch)
powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 -Root D:\chromium

# 2. Apply patches (validates series manifest, base.txt HEAD, copy SHA256, and isolated reverse-replay of all applied layers) and verify config key rules
powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Src D:\chromium\src
powershell -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 3. Build open-source codec profile (or -Config windows-x64-full for local H.264/AAC)
powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 -Config windows-x64-oss -Src D:\chromium\src

# 4. Sync runtime binaries into kernel\current\ (named mutex, interrupted-rotation recovery, staged validation, and rollback compensation)
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss

# Roll back to kernel\previous\ if needed
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -Rollback
```
