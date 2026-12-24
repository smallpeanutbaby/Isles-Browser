<a id="top"></a>
<a id="isles-browser"></a>

<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/hero-light.svg" />
  <img src="docs/assets/hero-light.svg" alt="Isles Browser — Independent, Local-First Anti-Detect Browser" width="100%" />
</picture>

<br />

**An independent, local-first, MIT-licensed open-source anti-detect browser**

Built with **.NET 10**, **AwAUI + AwA.Arc**, **SQLite**, and a hardened **Chromium 159** patch series  
MIT Licensed · Zero Telemetry · Zero AGPL Code · Fail-Closed Security · Bilingual (ZH / EN)

<p>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-18181B?style=flat-square" alt="License: MIT" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10.0" /></a>
  <a href="https://github.com/AwAUI/AwAUI"><img src="https://img.shields.io/badge/UI-AwAUI%20%2B%20AwA.Arc-27272A?style=flat-square" alt="AwAUI + AwA.Arc" /></a>
  <a href="kernel/patches/CHROMIUM_VERSION"><img src="https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4?style=flat-square&logo=googlechrome&logoColor=white" alt="Chromium 159.0.8154.59" /></a>
  <a href="#56-patch-overview"><img src="https://img.shields.io/badge/Patches-56%20Hardened-0F766E?style=flat-square&logo=git&logoColor=white" alt="56 Hardened Patches" /></a>
  <a href="#quick-start"><img src="https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=flat-square" alt="Windows x64" /></a>
  <a href="#engineering-standards--tests"><img src="https://img.shields.io/badge/Tests-224%20Tests-16A34A?style=flat-square&logo=checkmarx&logoColor=white" alt="224 Tests" /></a>
  <a href="docs/AUTOMATION.en.md"><img src="https://img.shields.io/badge/MCP-14%20Tools-181717?style=flat-square&logo=modelcontextprotocol&logoColor=white" alt="MCP 14 Tools" /></a>
</p>

[简体中文](README.md) · **English**

[Screenshots](#screenshots) · [Why Isles](#why-isles-browser) · [Capabilities](#core-capabilities) · [Architecture](#architecture--launch-flow) · [Quick Start](#quick-start) · [Automation](#local-cdp-cli-http-api--mcp-automation) · [Kernel](#building-the-kernel) · [56 Patches](#56-patch-overview) · [Licensing](#licensing--compliance) · [FAQ](#faq)

</div>

---

> [!NOTE]
> **Independent Open-Source Project**: Isles Browser is an independent open-source project. See [LICENSE](LICENSE), [NOTICE](NOTICE), and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for complete license, trademark, and third-party attribution notices.

## Documentation Hub

| Document | Overview | Languages |
|---|---|---|
| **[README.en.md](README.en.md)** / **[README.md](README.md)** | Product overview, architecture, quick start, 56-patch reference, and licensing compliance | EN · 中文 |
| **[docs/AUTOMATION.en.md](docs/AUTOMATION.en.md)** / **[docs/AUTOMATION.md](docs/AUTOMATION.md)** | Local CDP, 19 HTTP API endpoints, 19 CLI commands, cookie portability, JS runner, and 14 MCP tools | EN · 中文 |
| **[kernel/README.md](kernel/README.md)** | Chromium 159 patch layout, dual GN configs, patch ledger validation, and rollback workflow | EN |
| **[CONTRIBUTING.md](CONTRIBUTING.md)** | Fork & PR workflow, build-time quality gates, NativeAOT hygiene, and kernel patch rules | EN |
| **[SECURITY.md](SECURITY.md)** | Defense-in-depth local security boundaries, runtime secret files, and vulnerability reporting | EN |

---

## Screenshots

<table>
  <tr>
    <td width="50%" align="center">
      <b>Light Mode (简体中文 · Kernel Ready)</b><br /><br />
      <img src="docs/screenshots/profiles-light.png" alt="Isles Browser Light Mode (zh-CN)" />
    </td>
    <td width="50%" align="center">
      <b>Dark Mode (English · Frameless Window)</b><br /><br />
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

<table>
  <tr>
    <td width="33%" valign="top">
      <h4>🛡️ Fail-Closed Kernel</h4>
      <p>Enforces <b>75 rules across 67 keys &amp; 4 dynamic prefixes</b>; rejects bare or invalid configs with exit code <code>78</code> and aborts fatally (<code>LOG(FATAL)</code>) on bad TZ/locale/keys.</p>
    </td>
    <td width="33%" valign="top">
      <h4>🔒 Win32 Pipe Injection</h4>
      <p>Streams fingerprint JSON and per-profile 32B <code>os_crypt</code> keys via <code>HANDLE_LIST</code> pipes with <b>zero temp-file or <code>argv</code> leaks</b> (keys rest encrypted via DPAPI).</p>
    </td>
    <td width="33%" valign="top">
      <h4>🌐 Anti-DNS-Leak Relay</h4>
      <p>Dedicated <code>127.0.0.1</code> RFC 1928 SOCKS5 relay per proxied profile supporting SOCKS5 / HTTP / HTTPS upstreams while blocking UDP.</p>
    </td>
  </tr>
  <tr>
    <td width="33%" valign="top">
      <h4>🧬 Cross-API Consistency</h4>
      <p>Dual WebRTC UDP gate, HarfBuzz glyph-advance noise, WebGPU/WebGL vendor parity, persona voices, and DirectWrite font filtering.</p>
    </td>
    <td width="33%" valign="top">
      <h4>🧪 Offline Checkup &amp; Backup</h4>
      <p>Zero-egress <code>127.0.0.1</code> fingerprint checkup page, batch proxy import, and PBKDF2-SHA256 + AES-256-GCM encrypted archives.</p>
    </td>
    <td width="33%" valign="top">
      <h4>🤖 Local Automation Stack</h4>
      <p>Opt-in loopback-only CDP, 19-route Bearer HTTP API, native CLI, zero-dep Node.js runner, and 14-tool stdio MCP server.</p>
    </td>
  </tr>
</table>

- **Fail-Closed Hardened Chromium 159 Kernel**: Validates 75 rules across 67 keys and 4 dynamic prefixes (`isles-0010` / `0011` / `0019`): missing/invalid config or wrong-platform switches exit with code `78`, while invalid ICU timezones, locales, or `os_crypt` key lengths abort fatally (`LOG(FATAL)` in `isles-0011`)—never silently exposing the host's real IP, timezone, locale, fonts, or GPU.
- **Zero-Disk, Zero-Argv Win32 Anonymous-Pipe Injection**: [Win32PipeProcessLauncher.cs](src/IslesBrowser.Infrastructure/Kernel/Win32PipeProcessLauncher.cs) delivers both the Schema v1 fingerprint JSON (`--fury-fp-file-handle`) and the per-profile 32-byte `os_crypt` cookie encryption key (`--fury-oscrypt-file-handle`) through two inheritable anonymous pipes using `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, then immediately closes the write ends (`isles-0013` treats `ERROR_BROKEN_PIPE` as clean EOF).
- **Anti-DNS-Leak Loopback SOCKS5 Relay**: [LocalSocks5Relay.cs](src/IslesBrowser.Infrastructure/Networking/LocalSocks5Relay.cs) spawns an ephemeral `127.0.0.1` RFC 1928 SOCKS5 relay per proxied profile alongside `--host-resolver-rules="MAP * ~NOTFOUND , EXCLUDE 127.0.0.1"`, forwarding upstream SOCKS5 (with optional RFC 1929 auth), HTTP CONNECT, and HTTPS CONNECT (`SslStream` + Basic auth) while rejecting UDP ASSOCIATE.
- **Dual WebRTC Gate & Deep Consistency Patches**: Enforces `disable_non_proxied_udp` in both renderer (`isles-0014`) and network service (`P2P_SOCKET_UDP` blocked; TURN over TCP preserved), glyph-advance ClientRects noise (`isles-0018`, matching `canvas.measureText()`), WebGPU/WebGL vendor parity (`isles-0017`), full persona speech voice synthesis (`isles-0016`), and DirectWrite Typeface font filtering (`isles-0015`).
- **Deterministic Persona Engine, Fine-Grained Overrides & Per-Profile DPAPI Keys**: [FingerprintPersonaGenerator.cs](src/IslesBrowser.Core/Fingerprints/FingerprintPersonaGenerator.cs) derives stable hardware/GPU/screen/noise seeds from `SHA-256(ProfileId)`, layers validated per-profile [FingerprintOverrides.cs](src/IslesBrowser.Core/Fingerprints/FingerprintOverrides.cs) tuned via [FingerprintEditorDialogView.cs](src/IslesBrowser.Desktop/Views/FingerprintEditorDialogView.cs) (CPU, memory, max touch points, resolution/DPR, 7 `isles-0017`-safe GPU presets or `noWebgpuAdapter`, region/timezone/locale/geo, WebRTC public IP, `netinfo.effectiveType`, battery, and noise seeds with live offline 75-rule pre-flight preview without egress network calls, one-click seed reroll, optimistic concurrency `updated_at` guard, SQLite `user_version = 2` persistence, `.islesbackup` round-trip, and `POST /api/v1/profiles` / `PUT /api/v1/profiles/{id}` support), optionally aligns unlocked region/timezone/locale/geolocation/voices via the configured egress IP endpoint at launch (defaults to `https://ipwho.is/`; leave blank in Settings for strictly offline launches), and keeps per-profile 32-byte `os_crypt` keys protected via DPAPI in [ProfileKeyStore.cs](src/IslesBrowser.Infrastructure/Security/ProfileKeyStore.cs).
- **Built-In Offline Fingerprint Checkup Page**: [LocalCheckupServer.cs](src/IslesBrowser.Infrastructure/Networking/LocalCheckupServer.cs) serves a zero-external-request Secure Context checkup suite on `http://127.0.0.1:<port>/checkup` (bypassing proxies via `--proxy-bypass-list=127.0.0.1;localhost`) auditing Main Frame / Worker / Same-Origin Iframe parity, WebGL vs WebGPU vendor alignment, Canvas readback determinism, ClientRects vs `canvas.measureText()` parity, WebRTC LAN IP leaks, and automation signals.
- **Batch Proxy Import & Encrypted Cross-Machine Backup**: Paste multi-line proxy lists with live validation and credential-redacted error previews ([BatchProxyParser.cs](src/IslesBrowser.Core/Transfer/BatchProxyParser.cs)), and export/restore `.islesbackup` archives protected with **PBKDF2-SHA256 (310,000 iterations) + AES-256-GCM** ([BackupArchiveCrypto.cs](src/IslesBrowser.Core/Transfer/BackupArchiveCrypto.cs)), automatically remapping proxy bindings and re-encrypting credentials with the target machine's DPAPI on import.
- **Frameless Modern UI & Live Bilingual i18n**: Built on [AwAUI 0.3.8](https://github.com/AwAUI/AwAUI) + [AwA.Arc 0.3.4](https://github.com/AwAUI/AwA.Arc) with `ExtendClientArea` custom chrome, Light/Dark themes, and zero-restart **简体中文 / English** switching.

---

## Architecture & Launch Flow

```mermaid
flowchart LR
    UI["IslesBrowser.Desktop<br/>MainShellView + 12 Subviews/Dialogs<br/>WorkspaceController (Core-only deps)"]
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

| Requirement | Details |
|---|---|
| **OS** | Windows 10 / 11 x64 |
| **.NET SDK** | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned via [global.json](global.json)) |
| **Tooling** | Git, PowerShell 5.1+, and **Node.js ≥ 22** (required for the full test suite, `automation/` zero-dependency JS runner, and CI Node syntax checks) |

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
# Optional standalone win-x64 NativeAOT publish (outputs native executable + e_sqlite3.dll + compliance notices):
# dotnet publish src/IslesBrowser.Desktop/IslesBrowser.Desktop.csproj -c Release -r win-x64 -p:NativeAot=true -p:NuGetLockFilePath="obj\aot.lock.json" -o artifacts/publish-aot
# Optional automated release packaging (produces portable NativeAOT + framework-dependent ZIPs, RELEASE-MANIFEST.json, SHA256SUMS.txt, and release-notes.md):
# powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 0.2.0 -Flavor all -OutputDir artifacts\release
```

### Local Data Layout & Profile Lifecycle

All state stays locally under `%LOCALAPPDATA%\IslesBrowser\` (overridable via `--data-dir`):
- `isles.db` (SQLite WAL with `user_version` migration guard; proxy secrets encrypted via Windows DPAPI)
- `settings.json` (atomic temp-file swap; corrupted files backed up as `.bad-*`)
- `automation-api.json` (sensitive runtime discovery file containing loopback port and Bearer token while the Automation HTTP API is enabled; best-effort removed on clean shutdown if still owned by the current process, though abnormal crashes or external locks may leave it behind)
- `logs\isles-yyyyMMdd.log` (zero-dependency daily rolling diagnostic logs, 7-day retention, CR/LF-sanitized; omits proxy passwords, Bearer tokens, and browsed target hostnames, while operational entries may record configured proxy endpoints and profile IDs)
- `locks\automation-api.lock` & `locks\<profile-guid>.lock` (cross-process OS exclusive lease locks for the Automation API daemon and active profiles, kept outside `profiles\` to prevent concurrent conflicts or deleting active profiles across Desktop/CLI/API)
- `profiles\<profile-guid>\` (`.isles-oscrypt.dpapi` 32-byte key written with non-overwriting atomic move + isolated `user-data\`).

> [!IMPORTANT]
> Deleting a stopped profile requires explicit confirmation and removes both the SQLite record and `profiles\<profile-guid>\` (with a standalone retry button if another process locks the folder); closing the main window gracefully stops all managed browser windows and relays.

### CLI Options & Kernel Discovery

| Option / Variable | Purpose |
|---|---|
| `--data-dir <path>` | Portable data directory override (default `%LOCALAPPDATA%\IslesBrowser`) |
| `--software` | Force software rasterization (useful in RDP/headless environments) |
| `--enable-api` / `--api-port <port>` | Start the loopback-only authenticated Automation HTTP API alongside the Desktop UI |
| `ISLES_KERNEL_PATH` | Environment variable override for locating `chrome.exe` |

Auto-discovery order (with full `PEReader` & Chromium sibling validation): **Settings custom path → `<app>/kernel/` → `<repo>/kernel/current/` → `ISLES_KERNEL_PATH`**.

---

## Local CDP, CLI, HTTP API & MCP Automation

> [!TIP]
> **For the complete developer & API reference, see [docs/AUTOMATION.en.md](docs/AUTOMATION.en.md) ([简体中文](docs/AUTOMATION.md))**, covering all 19 HTTP API endpoints & status codes, every `isles` CLI command, Playwright `connectOverCDP` & custom `.mjs` runner scripts (`receipt.json`), all 3 cookie formats, and all 14 MCP tool schemas.

Isles Browser includes opt-in (disabled by default), strictly loopback (`127.0.0.1`) automation interfaces while preserving `navigator.webdriver === false` (`fury/0300`), per-profile persistent `os_crypt` login state, cross-process lease locks, and anti-DNS-leak proxy relays:

| Capability | Entry Point | Highlights |
|---|---|---|
| **Controlled Local CDP** | Desktop Settings / `isles launch --cdp` | Verified `127.0.0.1` endpoints compatible with Playwright `chromium.connectOverCDP(...)` |
| **Loopback HTTP API** | Desktop toggle / `--enable-api` / `isles serve` | 19 `/api/v1/*` routes (including `PUT /api/v1/profiles/{id}` with custom fingerprint overrides) enforcing loopback binding, `Host` DNS-rebinding checks, `Origin` rejection, and constant-time `Authorization: Bearer <token>` auth (`<dataDir>\automation-api.json`) |
| **Native CLI & JS Runner** | `isles.exe` + `automation/runner.mjs` | Full profile/proxy/session/page/cookie management plus `isles run` (zero-dependency Node.js ≥ 22 global-`WebSocket` driver that auto-upgrades to Playwright when installed and writes `receipt.json`) |
| **Native stdio MCP Server** | `isles mcp` | Zero-dependency JSON-RPC 2.0 MCP server (`2024-11-05`) exposing 14 tools (`isles_diagnose` through `isles_import_cookies`) for AI agents |

> [!NOTE]
> `isles serve` runs in the foreground until cancelled, and built `isles.exe` is not automatically added to `PATH`. See [docs/AUTOMATION.en.md](docs/AUTOMATION.en.md#9-security-boundaries-known-limits--faq) for full security boundaries and the prebuilt Chromium 159 renderer CIG note.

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

<details open>
<summary><b>Show / Hide all 15 Isles hardening &amp; branding patches</b></summary>

| Patch | Purpose |
|---|---|
| `isles-0001` | Chromium 159 `network_information` include fix |
| `isles-0010` / `0011` / `0019` | Strict key/type/range allowlist & fail-closed exit code `78` (`0010`/`0019`), plus fatal abort (`LOG(FATAL)`) on invalid ICU timezone, locale, or `os_crypt` key length (`0011`) |
| `isles-0012` | Block host external/registry extensions |
| `isles-0013` | Windows anonymous-pipe `ERROR_BROKEN_PIPE` EOF handling |
| `isles-0014` | Dual WebRTC UDP gate (renderer + network service) |
| `isles-0015` / `0016` / `0017` / `0018` | DirectWrite typeface font filter, full persona voice list, WebGPU/WebGL vendor parity, glyph-advance noise |
| `isles-0020` / `0021` / `0022` / `0023` | Isles Browser branding, suppress `--host-resolver-rules` warning bar, Chromium 159 profile-badge Z-order fix, original 9-size Windows `.ico` icon |

</details>

---

## Engineering Standards & Tests

- `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, `dotnet format --verify-no-changes`, full StyleCop XML documentation, `[LoggerMessage]` source-generated logging, and one-type-per-file enforcement.
- **NativeAOT, Supply-Chain & Automated Release Pipeline**: Source-generated `JsonSerializerContext` across all JSON paths, `IsAotCompatible=true` on `Core`/`Infrastructure`/`Cli`, pinned .NET SDK (`global.json`), `packages.lock.json` across all 5 projects (`--locked-mode` in CI), independent Desktop + CLI `win-x64` NativeAOT CI publish verification, `node --check` automation runtime verification, and 40-char commit-SHA pinned GitHub Actions with minimal `contents: read` permissions. [scripts/package-release.ps1](scripts/package-release.ps1) and [.github/workflows/release.yml](.github/workflows/release.yml) automate tagged (`v*.*.*`) and manual GitHub Releases producing both portable NativeAOT (`IslesBrowser-<ver>-win-x64-portable.zip`) and framework-dependent (`IslesBrowser-<ver>-win-x64-framework-dependent.zip`) archives with `.pdb` stripping, fail-closed `widevinecdm*`/notice compliance gating, embedded `RELEASE-MANIFEST.json`, and independent Linux `sha256sum -c SHA256SUMS.txt` verification.
- **224 automated xUnit v3 tests** (157 `Fact` + 67 `InlineData`; on a clean CI runner without a synced local Chromium kernel, the 2 real-kernel tests in `RealKernelCdpEndToEndTests` automatically skip while the remaining 222 execute and pass) covering persona generation, fine-grained `FingerprintOverrides` & `FingerprintFormState` round-trips, cross-language C#↔C++ `fury_config.cc` 75-rule contract parity & `gpu.noWebgpuAdapter` mutual exclusion, controlled loopback CDP & discovery/graceful close, Bearer/Host/Origin-hardened local Automation HTTP API (including `POST /api/v1/profiles` & `PUT /api/v1/profiles/{id}` overrides validation), JSON/Playwright/Netscape cookie parsing & real Chromium 159 cross-restart persistence, CLI/MCP/Node.js runner integration, session launch/cancellation/concurrency/overlapping `StopAllAsync`/empty & repeated sync-exit stop/shutdown lifecycle, offline checkup server & CSP routes, batch proxy parsing & transactional snapshot/atomic PBKDF2+AES-256-GCM encrypted backup round-trips (preserving custom fingerprint overrides)/export-failure preservation/rollback/integrity validation, loopback SOCKS5 relay (authenticated HTTP CONNECT & RFC 1929 SOCKS5 upstreams, CRLF/oversized-header rejection, UDP rejection), egress IP parsing, Win32 pipe `CommandLineToArgvW` escaping, Windows DPAPI protection & concurrent atomic key store, SQLite `user_version` v1→v2 schema migration & foreign-key cascade, concurrent settings serialization, proxy URI/colon/IPv6 parsing, PE kernel locator & `ISLES_KERNEL_PATH`, PowerShell sync/interrupted-rotation recovery/isolated multi-patch reverse-check scripts, bilingual i18n & kernel source localization, rolling file logging, Desktop `WorkspaceController` launch/update/delete mutex & disk-cleanup retry, and repository license/release-packaging compliance checks (`ReleasePackagingTests`).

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

<details>
<summary><b>1. Why does launching <code>kernel\current\chrome.exe</code> directly exit with code 78?</b></summary>

Fail-closed protection (`isles-0010` / `0019`): without an anonymous-pipe fingerprint config, Chromium would leak the host's real identity. Always launch profiles from the Isles Browser desktop client (or pass `--isles-allow-unconfigured` strictly for local kernel development).
</details>

<details>
<summary><b>2. <code>windows-x64-oss</code> vs <code>windows-x64-full</code>?</b></summary>

Use `windows-x64-oss` for unrestricted open-source binary distribution (no patented H.264/AAC codecs). Use `windows-x64-full` for personal local builds needing H.264/AAC playback.
</details>

<details>
<summary><b>3. Why isn't Widevine CDM included?</b></summary>

`widevinecdm.dll` is Google proprietary software and cannot be redistributed. `bundle_widevine_cdm` is permanently `false`.
</details>

---

## Roadmap

- [x] **Step 1**: Engineering scaffold, MIT/NOTICE/LGPL-FFmpeg compliance gates, 56 kernel patches + original icon, SQLite & DPAPI storage, frameless AwAUI + AwA.Arc shell with live bilingual i18n.
- [x] **Step 2**: Deterministic fingerprint persona engine & pre-flight validator, per-profile DPAPI 32-byte `os_crypt` key store, anti-DNS-leak local SOCKS5 relay, egress IP lookup, Win32 anonymous-pipe launcher, and live session lifecycle controls.
- [x] **Step 3**: Built-in offline fingerprint checkup page (Main Frame / Worker / iframe / WebGL / WebGPU / fonts / WebRTC / Canvas) + batch proxy import & PBKDF2-SHA256 + AES-256-GCM encrypted `.islesbackup` workspace backup/restore.
- [x] **Step 4 (Automation & Local CDP)**: Opt-in loopback-only CDP (`127.0.0.1`, `navigator.webdriver === false`), Bearer-authenticated local Automation HTTP API, native CLI (`isles`), native stdio MCP server (`isles mcp`), CDP cookie import/export (JSON / Playwright `storageState` / Netscape), and zero-dependency JS runner (`automation/runner.mjs`, auto-upgrading to Playwright when present).
- [x] **Step 5 (Fine-Grained Persona Editor & Automated Release Pipeline)**: Per-profile fine-grained fingerprint tuning modal (`FingerprintOverrides`, SQLite v2 migration, live 75-rule pre-flight preview, `.islesbackup` & HTTP API persistence) and automated GitHub Release packaging workflow (`scripts/package-release.ps1` + `.github/workflows/release.yml`, dual ZIP flavors, compliance gates, per-archive manifests, and independent SHA-256 checksum verification).

## Contributing

Repository maintainers (admins) may push directly to `main`, while external community contributions go through **Fork → Feature Branch → Pull Request** (requiring passing CI `build-and-test` and code owner review). Please read [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md) before opening a PR.

<div align="center">

---

<sub>MIT Licensed · Local-First · Zero Telemetry · <a href="#top">↑ Back to top</a></sub>

</div>
