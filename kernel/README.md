<a id="top"></a>

<div align="center">

# Isles Browser Kernel

**Hardened Chromium 159 Patch Series, Dual GN Profiles & Automated Build Pipeline**

<p>
  <a href="patches/CHROMIUM_VERSION"><img src="https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4?style=flat-square&logo=googlechrome&logoColor=white" alt="Chromium 159.0.8154.59" /></a>
  <a href="patches/series"><img src="https://img.shields.io/badge/Patches-57%20Total%20(41%20BSD--3%20%2B%2016%20Isles)-0F766E?style=flat-square&logo=git&logoColor=white" alt="57 Patches" /></a>
  <img src="https://img.shields.io/badge/Widevine-Never%20Bundled-18181B?style=flat-square" alt="No Widevine" />
  <img src="https://img.shields.io/badge/FFmpeg-Dynamic%20(ffmpeg.dll)-16A34A?style=flat-square" alt="Dynamic FFmpeg" />
</p>

[← Back to README](../README.en.md) · [简体中文主页](../README.md) · [Security Policy](../SECURITY.md)

</div>

---

## Directory Layout

| Path | Description |
|---|---|
| `patches/CHROMIUM_VERSION` | Pinned upstream Chromium tag (`159.0.8154.59`) |
| `patches/series` | Exact patch application order |
| `patches/fury/` | Unmodified BSD-3-Clause patch series from Fury `core/patches/` (v0.10.3, commit `2b6f9c9d`); license in `patches/fury/LICENSE`. `0900-branding.patch` and `0033-client-rects.patch` are intentionally excluded from `series`. |
| `patches/isles/` | Isles Browser branding (`isles-0020-branding.patch`, `isles-0023-app-icon.patch`) and hardening patches (fail-closed validation, anonymous pipe config, WebRTC UDP gate, typeface font filter, persona voices, WebGPU consistency, glyph-advance noise, exit code 78, Chromium 159 Z-order fix, and Windows renderer CIG `ffmpeg.dll` `AllowExtraDll` patch `isles-0024`) |
| `args/windows-x64-oss.gn` | Open-source codecs only (`proprietary_codecs = false`, `ffmpeg_branding = "Chromium"`) |
| `args/windows-x64-full.gn` | Full H.264/AAC compatibility for local/personal builds (`proprietary_codecs = true`, `ffmpeg_branding = "Chrome"`) |
| `scripts/` | Patch application, config key validation, Chromium fetch, build, and local kernel sync scripts |
| `current/` (ignored) | Locally synced kernel binaries (never committed to git) |

---

## Branding & Licensing Compliance

> [!IMPORTANT]
> - **No Fury AGPL code**: Only `core/patches/` (BSD-3-Clause) is used.
> - **Independent branding**: `fury/0900-branding.patch` is excluded from `series` and replaced by `isles/isles-0020-branding.patch` (`Isles Browser`) and `isles/isles-0023-app-icon.patch` (original geometric archipelago multi-resolution Windows `.ico`).
> - **No Widevine redistribution**: `bundle_widevine_cdm = false` in all GN profiles. Never commit or ship `widevinecdm.dll`.
> - **No hardcoded CDM key**: `alternate_cdm_storage_id_key` is generated/injected at build time by `scripts/build.ps1` (or via `$env:ISLES_CDM_STORAGE_ID_KEY`).

---

## Build Pipeline Overview

```mermaid
flowchart LR
    FETCH["1. fetch-chromium.ps1<br/>Pin 159.0.8154.59"] --> APPLY["2. apply-patches.ps1<br/>57 Patches + Ledger SHA256"]
    APPLY --> CHECK["3. check-config-keys.ps1<br/>75 Rules / 67 Keys Parity"]
    CHECK --> BUILD["4. build.ps1<br/>windows-x64-oss / full"]
    BUILD --> SYNC["5. sync-kernel.ps1<br/>Staged Validation → kernel/current"]
    SYNC <-->|"Instant Recovery"| ROLLBACK["sync-kernel.ps1 -Rollback<br/>Restore kernel/previous"]
```

---

## Build Workflow (Windows x64)

### Prerequisites

- Pre-installed `depot_tools` under `<Root>\depot_tools` (providing `gclient.bat`, `gn.bat`, and `autoninja.bat`)
- Visual Studio Windows C++ desktop toolchain + Windows SDK (`-VsInstall` / `$env:vs2026_install`)
- Short ASCII checkout path (e.g. `D:\chromium\src`) with **≥ 120 GB** free disk space

> [!TIP]
> Always run the commands below from the **repository root**, and tune `-Jobs` to your available RAM (`-Jobs 8` for 32 GB, `-Jobs 14` for 64 GB, `-Jobs 0` for 128 GB+) to prevent `clang-cl` OOM crashes.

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

<div align="center">

---

<sub>[← Back to README](../README.en.md) · [简体中文主页](../README.md) · <a href="#top">↑ Back to top</a></sub>

</div>
