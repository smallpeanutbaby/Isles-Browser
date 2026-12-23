<div align="center">

# Isles Browser

**An independent, local-first, MIT-licensed open-source anti-detect browser**

Built with **.NET 10**, **AwAUI + AwA.Arc**, **SQLite**, and a hardened **Chromium 159** patch series  
MIT Licensed · Zero Telemetry · Zero AGPL Code · Real-Time Multi-Language UI

[![License: MIT](https://img.shields.io/badge/License-MIT-black.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Chromium](https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4.svg)](kernel/patches/CHROMIUM_VERSION)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6.svg)](#quick-start)

[简体中文](README.md) · **English**

</div>

---

> **Disclaimer**: Isles Browser is an independent open-source project. It is not affiliated with, endorsed by, or sponsored by Google LLC or The Fury Authors. See [NOTICE](NOTICE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Key Features

- **Decoupled Shell & Hardened Chromium 159 Kernel**: 56 ordered patches ([series](kernel/patches/series)) with independent Isles Browser branding (`isles-0020-branding.patch`), original multi-resolution icon (`isles-0023-app-icon.patch`), and strict anti-leak hardening.
- **Fail-Closed Security Boundary**: The kernel refuses to start (exit code `78`) when fingerprint config or keys are missing or invalid—never silently falling back to the host's real fingerprint. Dual WebRTC gates (renderer + network service) block non-proxied UDP traffic.
- **Zero-Disk, Zero-Argv Anonymous-Pipe Injection**: Fingerprint JSON and per-profile 32-byte `os_crypt` cookie encryption keys are delivered strictly over Windows anonymous pipes using `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` explicit handle allowlisting—never written to temp files or exposed in process command lines.
- **Deterministic Fingerprint Persona Engine**: Generates stable per-profile hardware seeds (Canvas, glyph-advance ClientRects via `isles-0018`, WebAudio), consistent WebGL/WebGPU descriptors (`isles-0017`), desktop screen metrics, and egress-aligned timezone, locale, geolocation, speech voices (`isles-0016`), and font hiding rules.
- **Built-In Anti-DNS-Leak Local SOCKS5 Relay**: Launches a loopback (`127.0.0.1`) RFC 1928 SOCKS5 relay per proxied profile paired with `--host-resolver-rules` to keep DNS off the local machine. Supports upstream SOCKS5, HTTP, and HTTPS proxies with Windows DPAPI (`CurrentUser`) encrypted credentials.
- **Frameless Modern Desktop UI & 4-Language i18n**: Clean frameless light/dark UI built on [AwAUI](https://github.com/AwAUI/AwAUI) + [AwA.Arc](https://github.com/AwAUI/AwA.Arc) with live zero-restart switching between **简体中文**, **繁體中文**, **English**, and **日本語** (plus Follow System).
- **Strict Engineering Quality Gates**: `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, StyleCop documentation & one-type-per-file enforcement, 69 automated unit/integration/compliance tests, and CI workflows.

## Architecture

```mermaid
flowchart LR
    UI["IslesBrowser.Desktop<br/>Frameless AwAUI + AwA.Arc Shell<br/>i18n / Themes / Profile & Proxy UI"]
    CORE["IslesBrowser.Core<br/>Domain Models / Persona Generator<br/>Proxy Parser / Pre-Flight Validator"]
    INFRA["IslesBrowser.Infrastructure<br/>SQLite / DPAPI Key Store<br/>Local SOCKS5 Relay / Win32 Pipe Launcher"]
    KERNEL["Isles Chromium 159 Kernel<br/>56 Hardened Patches + Dynamic ffmpeg.dll<br/>Fail-Closed Exit Code 78"]

    UI --> CORE
    UI --> INFRA
    INFRA --> CORE
    INFRA -->|"Anonymous Pipes: Persona JSON + 32B os_crypt Key<br/>Loopback SOCKS5 Relay + Isolated user-data"| KERNEL
```

## Quick Start

### Prerequisites

- Windows 10 / 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned via [global.json](global.json))
- Git & PowerShell 5.1+

### Build & Run Desktop Client

```powershell
git clone https://github.com/smallpeanutbaby/Isles-Browser.git
cd Isles-Browser

dotnet build IslesBrowser.sln --configuration Release
dotnet test IslesBrowser.sln --configuration Release --no-build
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

dotnet run --project src/IslesBrowser.Desktop --configuration Release
```

> **Portable mode**: Pass `--data-dir <path>` to store SQLite data, settings, and profile directories in a custom folder instead of `%LOCALAPPDATA%\IslesBrowser`.

## Building the Browser Kernel

Compiled kernel binaries are not committed to Git. Keep the Chromium checkout in a short ASCII path (e.g. `D:\chromium`):

```powershell
# 1. Fetch pinned Chromium 159.0.8154.59 source
powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 -Root D:\chromium

# 2. Apply all 56 patches and validate config-key coverage
powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Src D:\chromium\src
powershell -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 3. Compile (choose profile; use -Jobs to cap RAM usage, e.g. -Jobs 14 on 64 GB RAM)
#    - windows-x64-oss : Open-source codecs only (no H.264/AAC; ideal for public distribution)
#    - windows-x64-full: Includes H.264/AAC for local personal self-builds
powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 -Config windows-x64-oss -Src D:\chromium\src -Jobs 14

# 4. Validate and sync runtime files (including standalone ffmpeg.dll) to kernel\current\
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss
```

See [kernel/README.md](kernel/README.md) for full details.

## Licensing & Compliance

- **Desktop Client (`src/`, `tests/`)**: MIT License ([LICENSE](LICENSE)); zero GPL/LGPL/AGPL dependencies; `LICENSE`, `NOTICE`, and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) are copied automatically into every desktop output.
- **Browser Kernel (`kernel/`)**: Upstream Chromium (BSD-3-Clause + `chrome://credits`), dynamically linked LGPL-2.1+ FFmpeg (`is_component_ffmpeg = true` -> `ffmpeg.dll`), unmodified BSD-3-Clause Fury `core/patches/` v0.10.3 ([fury/LICENSE](kernel/patches/fury/LICENSE); zero AGPL modules; `0900-branding.patch` excluded), plus Isles Browser patches.
- **Widevine CDM**: Never bundled or redistributed (`bundle_widevine_cdm = false`).

## Roadmap

- [x] **Step 1**: Solution scaffold, MIT/NOTICE/LGPL-FFmpeg compliance gates, rebranded kernel patches + original icon, SQLite & DPAPI storage, frameless AwAUI + AwA.Arc shell with 4-language i18n.
- [x] **Step 2**: Deterministic fingerprint persona engine & validator, per-profile DPAPI 32-byte `os_crypt` key store, anti-DNS-leak local SOCKS5 relay, egress IP geo-lookup, Win32 anonymous-pipe launcher, and live session lifecycle controls.
- [ ] **Step 3**: Built-in offline fingerprint checkup page (Worker / iframe / WebGL / WebGPU / fonts / WebRTC / Canvas) + batch profile/proxy import & export.
- [ ] **Step 4**: Optional local CDP automation API & packaged release automation.

## Contributing

Contributions, translations, and bug reports are welcome! Please review [CONTRIBUTING.md](CONTRIBUTING.md) and ensure zero build warnings and all tests pass before opening a PR.
