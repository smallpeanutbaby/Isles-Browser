<div align="center">

# Isles Browser

**An independent, local-first, MIT-licensed open-source anti-detect browser**

Built with **.NET 10**, **AwAUI + AwA.Arc**, **SQLite**, and a hardened **Chromium 159** patch series  
MIT Licensed · Zero Telemetry · Zero AGPL Code · Fail-Closed Security · Bilingual (ZH / EN)

[![License: MIT](https://img.shields.io/badge/License-MIT-black.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![UI](https://img.shields.io/badge/UI-AwAUI%20%2B%20AwA.Arc-18181B.svg)](https://github.com/AwAUI/AwAUI)
[![Chromium](https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4.svg)](kernel/patches/CHROMIUM_VERSION)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6.svg)](#quick-start)
[![Tests](https://img.shields.io/badge/Tests-188%20Tests-16A34A.svg)](#engineering-standards--tests)

[简体中文](README.md) · **English**

[Screenshots](#screenshots) · [Why Isles Browser](#why-isles-browser) · [Core Capabilities](#core-capabilities) · [Architecture](#architecture--launch-flow) · [Quick Start](#quick-start) · [Local CDP, CLI, HTTP API & MCP](#local-cdp-cli-http-api--mcp-automation) · [Building the Kernel](#building-the-kernel) · [Patch Overview](#56-patch-overview) · [Licensing](#licensing--compliance) · [FAQ](#faq)

</div>

---

> **Independent Open-Source Project**: Isles Browser is an independent open-source project. See [LICENSE](LICENSE), [NOTICE](NOTICE), and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for complete license, trademark, and third-party attribution notices.

## Screenshots

<table>
  <tr>
    <td width="50%" align="center">
      <b>Light Mode (简体中文 · Kernel Ready)</b><br/><br/>
      <img src="docs/screenshots/profiles-light.png" alt="Isles Browser Light Mode (zh-CN)" />
    </td>
    <td width="50%" align="center">
      <b>Dark Mode (English · Frameless Window)</b><br/><br/>
      <img src="docs/screenshots/profiles-dark.png" alt="Isles Browser Dark Mode (en-US)" />
    </td>
  </tr>
</table>

---

## Why Isles Browser

| Dimension | Closed-Source Commercial Browsers | AGPL-Derived Forks | **Isles Browser** |
|---|---|---|---|
| **Auditability** | Opaque desktop & kernel binaries | Source open, copyleft restrictions | **100% open client, 56 patches & self-build scripts** |
| **License** | Proprietary subscription | AGPL-3.0 (strong network copyleft) | **MIT desktop client; BSD-3 kernel patches only; zero AGPL** |
| **Privacy** | Cloud-synced cookies / proxy credentials | Often requires backend server | **Local SQLite + Windows DPAPI; zero product telemetry (optional egress lookup can be disabled)** |
| **Fail-Closed Safety** | Bare launches can silently leak host info | Missing keys fall back to host | **Config rejections exit with code 78 (`isles-0010`/`0019`); invalid TZ/locale/key abort fatally (`isles-0011`)** |
| **Secret Delivery** | Flags/temp files readable by other processes | Varies | **Win32 anonymous pipes (`HANDLE_LIST`), zero disk/argv leaks** |

---

## Core Capabilities

- **Fail-Closed Hardened Chromium 159 Kernel**: Validates 75 rules across 67 keys (`isles-0010` / `0011` / `0019`): missing/invalid config or wrong-platform switches exit with code `78`, while invalid ICU timezones, locales, or `os_crypt` key lengths abort fatally (`LOG(FATAL)` in `isles-0011`)—never silently exposing the host's real IP, timezone, locale, fonts, or GPU.
- **Zero-Disk, Zero-Argv Win32 Anonymous-Pipe Injection**: [Win32PipeProcessLauncher.cs](src/IslesBrowser.Infrastructure/Kernel/Win32PipeProcessLauncher.cs) delivers both the Schema v1 fingerprint JSON (`--fury-fp-file-handle`) and the per-profile 32-byte `os_crypt` cookie encryption key (`--fury-oscrypt-file-handle`) through two inheritable anonymous pipes using `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, then immediately closes the write ends (`isles-0013` treats `ERROR_BROKEN_PIPE` as clean EOF).
- **Anti-DNS-Leak Loopback SOCKS5 Relay**: [LocalSocks5Relay.cs](src/IslesBrowser.Infrastructure/Networking/LocalSocks5Relay.cs) spawns an ephemeral `127.0.0.1` RFC 1928 SOCKS5 relay per proxied profile alongside `--host-resolver-rules="MAP * ~NOTFOUND , EXCLUDE 127.0.0.1"`, forwarding upstream SOCKS5 (with optional RFC 1929 auth), HTTP CONNECT, and HTTPS CONNECT (`SslStream` + Basic auth) while rejecting UDP ASSOCIATE.
- **Dual WebRTC Gate & Deep Consistency Patches**: Enforces `disable_non_proxied_udp` in both renderer (`isles-0014`) and network service (`P2P_SOCKET_UDP` blocked; TURN over TCP preserved), glyph-advance ClientRects noise (`isles-0018`, matching `canvas.measureText()`), WebGPU/WebGL vendor parity (`isles-0017`), full persona speech voice synthesis (`isles-0016`), and DirectWrite Typeface font filtering (`isles-0015`).
- **Deterministic Persona Engine & Per-Profile DPAPI Keys**: [FingerprintPersonaGenerator.cs](src/IslesBrowser.Core/Fingerprints/FingerprintPersonaGenerator.cs) derives stable hardware/GPU/screen/noise seeds from `SHA-256(ProfileId)`, optionally aligns timezone/locale/geolocation/voices via the configured egress IP endpoint (defaults to `https://ipwho.is/`; leave blank in Settings to persistently disable outbound egress lookups for strictly offline launches), and keeps per-profile 32-byte `os_crypt` keys protected via DPAPI in [ProfileKeyStore.cs](src/IslesBrowser.Infrastructure/Security/ProfileKeyStore.cs).
- **Built-In Offline Fingerprint Checkup Page**: [LocalCheckupServer.cs](src/IslesBrowser.Infrastructure/Networking/LocalCheckupServer.cs) serves a zero-external-request Secure Context checkup suite on `http://127.0.0.1:<port>/checkup` (bypassing proxies via `--proxy-bypass-list=127.0.0.1;localhost`) auditing Main Frame / Worker / Same-Origin Iframe parity, WebGL vs WebGPU vendor alignment, Canvas readback determinism, ClientRects vs `canvas.measureText()` parity, WebRTC LAN IP leaks, and automation signals.
- **Batch Proxy Import & Encrypted Cross-Machine Backup**: Paste multi-line proxy lists with live validation and credential-redacted error previews ([BatchProxyParser.cs](src/IslesBrowser.Core/Transfer/BatchProxyParser.cs)), and export/restore `.islesbackup` archives protected with **PBKDF2-SHA256 (310,000 iterations) + AES-256-GCM** ([BackupArchiveCrypto.cs](src/IslesBrowser.Core/Transfer/BackupArchiveCrypto.cs)), automatically remapping proxy bindings and re-encrypting credentials with the target machine's DPAPI on import.
- **Frameless Modern UI & Live Bilingual i18n**: Built on [AwAUI 0.3.8](https://github.com/AwAUI/AwAUI) + [AwA.Arc 0.3.4](https://github.com/AwAUI/AwA.Arc) with `ExtendClientArea` custom chrome, Light/Dark themes, and zero-restart **简体中文 / English** switching.

---

## Architecture & Launch Flow

```mermaid
flowchart LR
    UI["IslesBrowser.Desktop<br/>MainShellView + 10 Subviews/Dialogs<br/>WorkspaceController (Core-only deps)"]
    CLI["IslesBrowser.Cli (IsAotCompatible) + automation/<br/>isles CLI / Loopback HTTP API (serve)<br/>stdio MCP Server (mcp) / runner.mjs"]
    CORE["IslesBrowser.Core (IsAotCompatible)<br/>Domain Models / Persona Generator<br/>Proxy Parser / Automation Contracts"]
    INFRA["IslesBrowser.Infrastructure (IsAotCompatible)<br/>SQLite / DPAPI Key Store / FileProfileLeaseManager<br/>Local SOCKS5 Relay / Win32 Pipe Launcher / Rolling File Logs"]
    KERNEL["Isles Chromium 159 Kernel<br/>56 Hardened Patches + Dynamic ffmpeg.dll<br/>Fail-Closed Exit Code 78"]

    UI --> CORE
    UI --> INFRA
    CLI --> CORE
    CLI --> INFRA
    INFRA --> CORE
    INFRA -->|"Anonymous Pipes (JSON + 32B Key)<br/>127.0.0.1 SOCKS5 Relay + Isolated user-data"| KERNEL
```

```mermaid
sequenceDiagram
    actor User
    participant UI as MainShellView
    participant Ctrl as WorkspaceController
    participant Mgr as ProfileSessionManager
    participant Relay as LocalSocks5Relay
    participant Geo as EgressIpLookupService
    participant Pipe as Win32PipeProcessLauncher
    participant Kernel as Isles chrome.exe (159)

    User->>UI: Click Launch
    UI->>Ctrl: LaunchProfileAsync(profile, kernel)
    Ctrl->>Mgr: LaunchAsync(profile, kernel, settings)
    opt Bound Upstream Proxy
        Mgr->>Mgr: Decrypt credentials via DPAPI
        Mgr->>Relay: Start loopback 127.0.0.1 ephemeral SOCKS5 relay
    end
    opt Valid Egress Lookup URL Configured
        Mgr->>Geo: Query egress IP / timezone / geo (via relay if proxied, 5s timeout)
    end
    Mgr->>Mgr: Load/create 32B os_crypt key + generate & pre-validate Schema v1 JSON
    Mgr->>Pipe: CreatePipe × 2 + Write + CreateProcessW(HANDLE_LIST)
    Pipe->>Kernel: Spawn with only the 2 pipe read handles inherited
    Kernel->>Kernel: Validate config (exit 78 on failure) & publish shared memory
    Mgr-->>Ctrl: Return ProfileLaunchResult (containing Session: ProfileSessionInfo)
    Ctrl-->>UI: Return ProfileLaunchResult
    UI-->>User: Show Running status + Stop control
```

---

## Quick Start

### Prerequisites

- Windows 10 / 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned via [global.json](global.json))
- Git, PowerShell 5.1+, and **Node.js ≥ 22** (required for the full test suite, `automation/` zero-dependency JS runner, and CI Node syntax checks)

### Build, Test & Run

The commands below cover the core local pre-PR checks (CI in [.github/workflows/ci.yml](.github/workflows/ci.yml) additionally verifies Desktop + CLI standard and `win-x64` NativeAOT publishes, PowerShell AST parsing, and `node --check` on `automation/**/*.mjs`):

```powershell
git clone https://github.com/smallpeanutbaby/Isles-Browser.git
cd Isles-Browser

dotnet restore IslesBrowser.sln --locked-mode
dotnet format IslesBrowser.sln --verify-no-changes --no-restore
dotnet build IslesBrowser.sln --configuration Release --no-restore
dotnet test IslesBrowser.sln --configuration Release --no-build
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

dotnet run --project src/IslesBrowser.Desktop --configuration Release
# Optional win-x64 NativeAOT publish (outputs native executable + e_sqlite3.dll + compliance notices):
# dotnet publish src/IslesBrowser.Desktop/IslesBrowser.Desktop.csproj -c Release -r win-x64 -p:NativeAot=true -p:NuGetLockFilePath="obj\aot.lock.json" -o artifacts/publish-aot
```

### Local Data Layout & Profile Lifecycle

All state stays locally under `%LOCALAPPDATA%\IslesBrowser\` (overridable via `--data-dir`):
- `isles.db` (SQLite WAL with `user_version` migration guard; proxy secrets encrypted via Windows DPAPI)
- `settings.json` (atomic temp-file swap; corrupted files backed up as `.bad-*`)
- `automation-api.json` (sensitive runtime discovery file containing loopback port and Bearer token while the Automation HTTP API is enabled; best-effort removed on clean shutdown if still owned by the current process, though abnormal crashes or external locks may leave it behind)
- `logs\isles-yyyyMMdd.log` (zero-dependency daily rolling diagnostic logs, 7-day retention, CR/LF-sanitized; omits proxy passwords, Bearer tokens, and browsed target hostnames, while operational entries may record configured proxy endpoints and profile IDs)
- `locks\automation-api.lock` & `locks\<profile-guid>.lock` (cross-process OS exclusive lease locks for the Automation API daemon and active profiles, kept outside `profiles\` to prevent concurrent conflicts or deleting active profiles across Desktop/CLI/API)
- `profiles\<profile-guid>\` (`.isles-oscrypt.dpapi` 32-byte key written with non-overwriting atomic move + isolated `user-data\`). Deleting a stopped profile requires explicit confirmation and removes both the SQLite record and `profiles\<profile-guid>\` (with a standalone retry button if another process locks the folder); closing the main window gracefully stops all managed browser windows and relays.

### CLI Options & Kernel Discovery

- `--data-dir <path>`: Portable data directory override (default `%LOCALAPPDATA%\IslesBrowser`).
- `--software`: Force software rasterization (useful in RDP/headless environments).
- `--enable-api` / `--api-port <port>`: Start the loopback-only authenticated Automation HTTP API alongside the Desktop UI.
- `ISLES_KERNEL_PATH`: Environment variable override for locating `chrome.exe`.
- Auto-discovery order (with full `PEReader` & Chromium sibling validation): Settings custom path → `<app>/kernel/` → `<repo>/kernel/current/` → `ISLES_KERNEL_PATH`.

---

## Local CDP, CLI, HTTP API & MCP Automation

Isles Browser includes opt-in (disabled by default), strictly loopback (`127.0.0.1`) automation interfaces while preserving anti-detect fingerprints (`fury/0300` keeps `navigator.webdriver === false` even under CDP), per-profile persistent `os_crypt` login state, and anti-DNS-leak proxy relays:

- **Controlled Local CDP**: Enable in Desktop `Settings → Automation & Local CDP` or launch via CLI/API to attach `--remote-debugging-address=127.0.0.1 --remote-debugging-port=<0|port>` and discover verified loopback endpoints (`http://127.0.0.1:<port>` & `ws://127.0.0.1:<port>/devtools/browser/...`) directly compatible with Playwright `chromium.connectOverCDP(...)`.
- **Authenticated Loopback HTTP API (`isles serve` or Desktop toggle)**: Binds strictly to `127.0.0.1`, enforces `Host` DNS-rebinding checks, rejects browser `Origin` headers, and requires constant-time verified `Authorization: Bearer <token>` on every `/api/v1/*` route. `isles serve` runs in the foreground until cancelled (run CLI client commands in a second terminal); its sensitive discovery file `<dataDir>/automation-api.json` (paired with `<dataDir>/locks/automation-api.lock`) is best-effort removed on clean shutdown when still owned by the exiting process.
- **Native CLI (`src/IslesBrowser.Cli` → `isles.exe`)**: Build produces `src\IslesBrowser.Cli\bin\Release\net10.0\isles.exe` (not automatically added to `PATH`; invoke by path or `dotnet run --project src/IslesBrowser.Cli -- ...`). Supports `diagnose`, `serve`, `mcp`, `profiles`, `proxies`, `launch`, `stop`, `sessions`, `targets`, `navigate`, `observe`, `eval`, `screenshot`, `cookies export|import` (JSON array / Playwright `storageState` / Netscape `cookies.txt`), and `run <script.mjs> --profile <id|name>` (using the zero-dependency Node.js `>= 22` runner in `automation/runner.mjs` with built-in global `WebSocket`, automatically upgrading to Playwright when installed, writing structured `receipt.json` artifacts).
- **Native stdio MCP Server (`isles mcp`)**: Zero-dependency JSON-RPC 2.0 MCP server (`2024-11-05`) exposing 14 tools (`isles_diagnose`, `isles_list_profiles`, `isles_create_profile`, `isles_delete_profile`, `isles_launch_profile`, `isles_stop_profile`, `isles_list_sessions`, `isles_list_targets`, `isles_navigate`, `isles_observe`, `isles_evaluate`, `isles_screenshot`, `isles_export_cookies`, `isles_import_cookies`).
- **Known Prebuilt Kernel Verification Note**: Because `windows-x64-oss.gn` / `windows-x64-full.gn` combine `is_component_build = false` with `is_component_ffmpeg = true`, Chromium 159's Windows renderer startup CIG (`PreSpawnChild`) can reject unsigned `ffmpeg.dll` with `0x241` unless a kernel patch adds `AllowExtraDll` for `ffmpeg.dll`. Keeping Chromium's full sandbox intact (never passing `--no-sandbox`), real Chromium 159 end-to-end tests verify sandboxed browser-level CDP discovery, `Browser.close` graceful flush, cross-restart cookie persistence, and `isles run`, while page-level `navigate`/`observe`/`eval`/`screenshot` pipelines are verified offline against a loopback RFC 6455 WebSocket mock CDP server.

---

## Building the Kernel

Requires pre-installed `depot_tools` under `<Root>\depot_tools` (`gclient.bat` / `gn.bat` / `autoninja.bat`) and the Visual Studio Windows C++ toolchain + Windows SDK (`-VsInstall` / `$env:vs2026_install`). Keep the Chromium source checkout in a short ASCII path (e.g. `D:\chromium`) with **≥ 120 GB** free space, run all commands from the repository root, and cap `-Jobs` based on RAM (`-Jobs 8` for 32 GB, `-Jobs 14` for 64 GB) to prevent `clang-cl` OOM crashes:

```powershell
# 1. Fetch pinned Chromium 159.0.8154.59 source
powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 -Root D:\chromium

# 2. Apply all 56 patches and verify config-key consistency
powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Src D:\chromium\src
powershell -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 3. Compile (windows-x64-oss = open-source codecs only; windows-x64-full = local H.264/AAC)
powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 -Config windows-x64-oss -Src D:\chromium\src -Jobs 14

# 4. Validate required files (including standalone ffmpeg.dll) and perform a verified staged swap into kernel\current\ (auto-restoring kernel\previous\ on failure)
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss

# Roll back to kernel\previous\ anytime
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -Rollback
```

See [kernel/README.md](kernel/README.md) for full details.

---

## 56-Patch Overview

Ordered in [kernel/patches/series](kernel/patches/series):
- **41 Base Fingerprint Patches (`kernel/patches/fury/`, BSD-3-Clause)**: shared-memory config plumbing, Navigator / Client Hints / Hardware / Screen / Scrollbar / Canvas / WebGL / WebGPU / WebAudio / Speech / Fonts / MediaDevices / WebRTC / Timezone / Locale / Geolocation / `os_crypt` key / Battery / NetInfo / CDC removal / disabling Google background services (`0901`/`0907` intentionally turn off Google Safe Browsing and background extension auto-updates) / Windows profile name & badge (`0900-branding.patch` and `0033-client-rects.patch` excluded).
- **15 Isles Browser Patches (`kernel/patches/isles/`)**:
  - `isles-0001`: Chromium 159 `network_information` include fix
  - `isles-0010` / `0011` / `0019`: strict key/type/range allowlist & fail-closed exit code `78` (`0010`/`0019`), plus fatal abort (`LOG(FATAL)`) on invalid ICU timezone, locale, or `os_crypt` key length (`0011`)
  - `isles-0012`: block host external/registry extensions
  - `isles-0013`: Windows anonymous-pipe `ERROR_BROKEN_PIPE` EOF handling
  - `isles-0014`: dual WebRTC UDP gate (renderer + network service)
  - `isles-0015` / `0016` / `0017` / `0018`: DirectWrite typeface font filter, full persona voice list, WebGPU/WebGL vendor parity, glyph-advance noise
  - `isles-0020` / `0021` / `0022` / `0023`: Isles Browser branding, suppress `--host-resolver-rules` warning bar, Chromium 159 profile-badge Z-order fix, original 9-size Windows `.ico` icon

---

## Engineering Standards & Tests

- `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, `dotnet format --verify-no-changes`, full StyleCop XML documentation, `[LoggerMessage]` source-generated logging, and one-type-per-file enforcement.
- **NativeAOT & Supply-Chain Hardening**: Source-generated `JsonSerializerContext` across all JSON paths, `IsAotCompatible=true` on `Core`/`Infrastructure`/`Cli`, pinned .NET SDK (`global.json`), `packages.lock.json` across all 5 projects (`--locked-mode` in CI), independent Desktop + CLI `win-x64` NativeAOT CI publish verification, `node --check` automation runtime verification, and 40-char commit-SHA pinned GitHub Actions with minimal `contents: read` permissions.
- **188 automated xUnit v3 tests** (141 `Fact` + 47 `InlineData`; on a clean CI runner without a synced local Chromium kernel, the 2 real-kernel tests in `RealKernelCdpEndToEndTests` automatically skip while the remaining 186 execute and pass) covering persona generation, cross-language C#↔C++ `fury_config.cc` 75-rule contract parity & `gpu.noWebgpuAdapter` mutual exclusion, controlled loopback CDP & discovery/graceful close, Bearer/Host/Origin-hardened local Automation HTTP API, JSON/Playwright/Netscape cookie parsing & real Chromium 159 cross-restart persistence, CLI/MCP/Node.js runner integration, session launch/cancellation/concurrency/overlapping `StopAllAsync`/empty & repeated sync-exit stop/shutdown lifecycle, offline checkup server & CSP routes, batch proxy parsing & transactional snapshot/atomic PBKDF2+AES-256-GCM encrypted backup round-trips/export-failure preservation/rollback/integrity validation, loopback SOCKS5 relay (authenticated HTTP CONNECT & RFC 1929 SOCKS5 upstreams, CRLF/oversized-header rejection, UDP rejection), egress IP parsing, Win32 pipe `CommandLineToArgvW` escaping, Windows DPAPI protection & concurrent atomic key store, SQLite schema versioning & foreign-key cascade, concurrent settings serialization, proxy URI/colon/IPv6 parsing, PE kernel locator & `ISLES_KERNEL_PATH`, PowerShell sync/interrupted-rotation recovery/isolated multi-patch reverse-check scripts, bilingual i18n & kernel source localization, rolling file logging, Desktop `WorkspaceController` launch/delete mutex & disk-cleanup retry, and repository license/compliance checks.

---

## Licensing & Compliance

| Component | License | Notes |
|---|---|---|
| Desktop Client (`src/`, `tests/`) | **MIT** | Full text in [LICENSE](LICENSE) |
| Desktop Dependencies (AwAUI, AwA.Arc, SQLite, etc.) | MIT / Apache-2.0 / ISC / Public Domain / Unicode V3 | Zero GPL/LGPL/AGPL dependencies; `LICENSE`, `NOTICE`, and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) copied to every desktop output |
| Upstream Chromium | BSD-3-Clause + upstream notices | See `chrome://credits` in built binaries |
| FFmpeg inside Chromium | LGPL-2.1-or-later | Built dynamically as `ffmpeg.dll` (`is_component_ffmpeg = true`); distributors must satisfy applicable LGPL-2.1 obligations |
| Fury Patches (`kernel/patches/fury/`) | **BSD-3-Clause** (`core/patches/` v0.10.3 only) | Full license in [fury/LICENSE](kernel/patches/fury/LICENSE); zero AGPL components included |
| Widevine CDM | Proprietary (Google LLC) — **Never bundled** | `bundle_widevine_cdm = false` across all profiles |

---

## FAQ

- **Why does launching `kernel\current\chrome.exe` directly exit with code 78?**  
  Fail-closed protection (`isles-0010` / `0019`): without an anonymous-pipe fingerprint config, Chromium would leak the host's real identity. Always launch profiles from the Isles Browser desktop client (or pass `--isles-allow-unconfigured` strictly for local kernel development).
- **`windows-x64-oss` vs `windows-x64-full`?**  
  Use `windows-x64-oss` for unrestricted open-source binary distribution (no patented H.264/AAC codecs). Use `windows-x64-full` for personal local builds needing H.264/AAC playback.
- **Why isn't Widevine CDM included?**  
  `widevinecdm.dll` is Google proprietary software and cannot be redistributed. `bundle_widevine_cdm` is permanently `false`.

---

## Roadmap

- [x] **Step 1**: Engineering scaffold, MIT/NOTICE/LGPL-FFmpeg compliance gates, 56 kernel patches + original icon, SQLite & DPAPI storage, frameless AwAUI + AwA.Arc shell with live bilingual i18n.
- [x] **Step 2**: Deterministic fingerprint persona engine & pre-flight validator, per-profile DPAPI 32-byte `os_crypt` key store, anti-DNS-leak local SOCKS5 relay, egress IP lookup, Win32 anonymous-pipe launcher, and live session lifecycle controls.
- [x] **Step 3**: Built-in offline fingerprint checkup page (Main Frame / Worker / iframe / WebGL / WebGPU / fonts / WebRTC / Canvas) + batch proxy import & PBKDF2-SHA256 + AES-256-GCM encrypted `.islesbackup` workspace backup/restore.
- [x] **Step 4 (Automation & Local CDP)**: Opt-in loopback-only CDP (`127.0.0.1`, `navigator.webdriver === false`), Bearer-authenticated local Automation HTTP API, native CLI (`isles`), native stdio MCP server (`isles mcp`), CDP cookie import/export (JSON / Playwright `storageState` / Netscape), and zero-dependency JS runner (`automation/runner.mjs`, auto-upgrading to Playwright when present).
- [ ] **Step 5**: Fine-grained persona editor and automated release packaging.

## Contributing

The `main` branch is protected and accepts changes exclusively via **Fork → Feature Branch → Pull Request** (requiring passing CI `build-and-test` and code owner review). Please read [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md) before opening a PR.
