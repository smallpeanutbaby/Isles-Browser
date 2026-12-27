<a id="top"></a>

<div align="center">

# Isles Browser Roadmap

**Completed Milestones, Release History & Future Direction**

<p>
  <a href="../README.en.md"><img src="https://img.shields.io/badge/Current%20Release-v0.2.2-16A34A?style=flat-square" alt="Current Release v0.2.2" /></a>
  <img src="https://img.shields.io/badge/Milestones-Steps%201%20--%208%20Done-0F766E?style=flat-square" alt="Steps 1-8 Done" />
  <img src="https://img.shields.io/badge/Tests-689%20Passing-512BD4?style=flat-square&logo=checkmarx&logoColor=white" alt="689 Tests" />
</p>

[简体中文](ROADMAP.md) · **English** · [← Back to README](../README.en.md)

</div>

---

## Milestone Overview

```mermaid
flowchart LR
    S1["Step 1<br/>Scaffold &amp; Compliance"] --> S2["Step 2<br/>Persona &amp; Pipe IPC"]
    S2 --> S3["Step 3<br/>Checkup &amp; Backup"]
    S3 --> S4["Step 4<br/>CDP / API / CLI / MCP"]
    S4 --> S5["Step 5 (v0.1.0)<br/>Fine-Grained Editor &amp; Release"]
    S5 --> S6["Step 6 (v0.2.0)<br/>Productivity, SDKs &amp; Cross-OS"]
    S6 --> S7["Step 7 (v0.2.1)<br/>Extensions, Task Center, CIG &amp; UX"]
    S7 --> S8["Step 8 (v0.2.2)<br/>Built-In AI Agent, Side Panel &amp; Studio UI"]
    S8 -.-> S9["Next<br/>Cross-OS Kernel &amp; Self-Hosted Sync"]
```

---

## Completed Milestones

### [x] Step 1: Engineering Scaffold, Compliance Gates & Frameless Bilingual Shell
- **Build & Compliance Gates**: Layered `Core` / `Infrastructure` / `Desktop` / `Cli` / `Tests` architecture with `TreatWarningsAsErrors`, `StyleCop.Analyzers`, `AnalysisLevel=latest-recommended`, locked `packages.lock.json`, and automated MIT / `NOTICE` / `THIRD-PARTY-NOTICES.md` / dynamic LGPL `ffmpeg.dll` compliance tests.
- **Initial 56 Hardened Chromium 159 Patches (as of Step 1; expanded to 57 in Step 7)**: 41 verbatim upstream BSD-3 fingerprint patches (zero AGPL) + 15 independent Isles branding, icon, and fail-closed security patches (`bundle_widevine_cdm = false`).
- **Modern Frameless Desktop Shell**: AwAUI + AwA.Arc custom chrome with Light/Dark themes, live `zh-CN` / `en-US` localization, and SQLite + Windows DPAPI local persistence.

### [x] Step 2: Deterministic Persona Engine, Anti-DNS-Leak Relay & Zero-Disk Pipe Launch
- **Deterministic Fingerprint Engine**: `SHA-256("isles-persona-v1:" + ProfileId)` persona generation with cross-language C#↔C++ `fury_config.cc` contract validation (75 rules / 67 keys / 4 dynamic prefixes).
- **Zero-Disk, Zero-Argv Anonymous Pipes**: Win32 `CreatePipe` + `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` delivery for fingerprint JSON and per-profile 32-byte `os_crypt` keys (`isles-0013` clean EOF).
- **Anti-DNS-Leak Loopback SOCKS5 Relay**: Per-profile ephemeral `127.0.0.1` RFC 1928 relay (SOCKS5 / HTTP / HTTPS upstreams, UDP rejected) with optional egress geo-IP/timezone alignment and cross-process exclusive leases (`locks/<profile-guid>.lock`).

### [x] Step 3: Offline Fingerprint Checkup, Batch Proxy Import & Encrypted Backups
- **Built-In Offline Checkup Suite**: Zero-egress `http://127.0.0.1:<port>/checkup` Secure Context diagnostics checking Main Frame / Worker / Same-Origin Iframe parity, WebGL↔WebGPU alignment, Canvas readback determinism, ClientRects↔`measureText()` parity, and WebRTC LAN IP leaks.
- **Batch Proxy Import**: Multi-line paste parser with credential-redacted previews supporting standard URIs, `scheme://host:port:user:pass` (including IPv6), and bare colon strings.
- **Encrypted Workspace Archives (`.islesbackup`)**: PBKDF2-SHA256 (310,000 iterations) + AES-256-GCM export/import with atomic single-transaction restore and target-machine secret re-encryption.

### [x] Step 4: Controlled Local CDP, Authenticated HTTP API, Native CLI & stdio MCP
- **Controlled Loopback CDP**: Opt-in `127.0.0.1`-only debugging with verified `DevToolsActivePort` + `/json/version`, `navigator.webdriver === false`, and Playwright `connectOverCDP` compatibility.
- **Loopback HTTP API**: Zero-dependency server enforcing `127.0.0.1` bind, `Host` DNS-rebinding allowlist, total `Origin` rejection, and constant-time Bearer token auth.
- **Native CLI, Cookie Transfer & MCP**: `isles` CLI, 3-format cookie import/export (Isles JSON / Playwright `storageState` / Netscape `cookies.txt`), native stdio MCP server (`isles mcp`), and zero-dependency JS runner ([automation/runner.mjs](../automation/runner.mjs), auto-upgrading to Playwright when available).

### [x] Step 5 (`v0.1.0`): Fine-Grained Persona Editor & Automated Release Pipeline
- **Fine-Grained Fingerprint Tuning**: Per-profile overrides (`FingerprintOverrides`), SQLite `user_version = 2` migration, optimistic concurrency protection (`updated_at`), and live 75-rule pre-flight preview persisted across backups and HTTP API.
- **Automated Release Packaging**: [scripts/package-release.ps1](../scripts/package-release.ps1) and [.github/workflows/release.yml](../.github/workflows/release.yml) producing portable NativeAOT and framework-dependent ZIP archives with `.pdb`/`.xml` stripping, fail-closed `widevinecdm*`/notice checks, transactional staging with preserved `.rollback-*` diagnostics, extracted `isles.exe --help` smoke tests, `RELEASE-MANIFEST.json`, and independent Linux `sha256sum -c SHA256SUMS.txt` verification.

### [x] Step 6 (`v0.2.0`): Productivity Suite, Multi-Window Sync, SDK Ecosystem & Cross-Platform Core
- **Proxy Health & Latency Checker**: Single and deduplicated concurrent checks with stale-timestamp guards, offline TCP fallback, redacted error persistence, and live UI badges.
- **Cloning, Templates & Bulk Ops**: One-click cloning (fresh GUID + re-rolled explicit noise seeds), reusable `ProfileTemplate` CRUD, and multi-select bulk staggered launch/stop/proxy/group/delete guarded by ref-counted `ProfileOperationGate`.
- **Window Tiling & Controlled-CDP Window Sync**: Exact proportional non-overlapping `Grid` / `Horizontal` / `Vertical` / `Cascade` layouts (NativeAOT Win32) and zero-global-hook controlled-CDP master→follower synchronization with CSPRNG jitter and serialized lifecycle control.
- **Persistent Startup URLs & Non-Destructive Bookmarks (as of Step 6)**: SQLite `user_version = 3` (subsequently migrated to `v4` in Step 7) storage with fail-closed `Default/Bookmarks` seeding (`Isles Presets` folder only; corrupted existing files preserved untouched).
- **Automation & SDK Ecosystem (as of Step 6)**: CDP `click`/`type`/`wait`/`scroll` primitives, **39 HTTP API endpoints** (expanded to 40 in Step 7; see [docs/openapi.yaml](openapi.yaml) OpenAPI 3.1.0), **20 MCP tools** (including JSON Schema `oneOf` union contracts), concurrent `isles batch run` JSON/Markdown reports (with cancellation process-tree cleanup), and zero-dependency [TypeScript](../sdk/typescript/isles-client.mjs) & [Python](../sdk/python/isles_browser/client.py) SDKs.
- **Real-World Hardware Corpus & Cross-Platform Foundation (as of Step 6)**: 18 `isles-0017`-safe desktop GPU presets + 14 market-weighted hardware archetypes; Linux/macOS `Core` / `Infrastructure` / `Cli` support (POSIX `--fury-fp-fd` pipes, POSIX AES-256-GCM `0600` key / `ISLES_MASTER_PASSPHRASE`, Linux `/proc` + macOS `ps -ww` cross-process lease recovery, cross-platform CI matrix, and **280 automated tests** at that milestone).

### [x] Step 7 (`v0.2.1`): Isolated Extensions, Automation Task Center, CIG Hardening & Desktop UX
- **Chromium 159 Component `ffmpeg.dll` CIG Patch (Patch #57)**: Added `isles-0024-allow-component-ffmpeg-cig.patch` calling `AllowExtraDll` for `ffmpeg.dll` in Windows renderer `PreSpawnChild`, preventing `0x241` CIG conflicts without disabling the sandbox.
- **Security Hardening Closure**: Bounded `CdpWindowSynchronizer` per-field lengths and 64 KB per-poll UTF-8 budgets with redacted drop logging; hardened `PosixSecretProtector` to verify and tighten existing `.isles-master.key`/`.salt` permissions to strict `0600` (fail-closed if unable to verify).
- **Per-Profile & Template Isolated Unpacked Extensions**: Added `ProfileExtensionValidator` (anti-injection & fail-closed pre-launch `manifest.json` checks), Windows/POSIX `--disable-extensions-except` + `--load-extension` isolation, SQLite `user_version = 4` migration, `.islesbackup` round-trip, 40th HTTP API endpoint (`POST /api/v1/profiles/bulk-extensions`), TS/Python SDK helpers, CLI `--extension`, and MCP `isles_update_profile` `extensionPaths` `oneOf` schema.
- **Desktop Automation Task Center & Local Scheduler**: Added `AutomationPageView` scanning `<dataDir>/artifacts/` for `receipt.json` & `batch-report.json` with one-click re-run, plus SQLite `automation_schedules` CRUD and overlap-guarded background polling (`AutomationScheduleBackgroundRunner`).
- **Desktop UX, Shell Refactor & Node 24 / Coverlet CI**: Split `MainShellView` into cohesive partials with extracted pure services (`ProfileGroupFilter`, `ShellShortcutDispatcher`, `DesktopTrayManager`), added group quick-filter chips, global shortcuts (`Ctrl+K`/`Ctrl+N`/`Ctrl+T`/`Ctrl+R`/`F5`/`Escape`), opt-in minimize-to-tray, Node 24 native 40-char Action SHAs across all workflows, `macos-15-intel` CI leg, and Coverlet `XPlat Code Coverage` (**302 automated tests** at that milestone).

### [x] Step 8 (`v0.2.2`): Built-In AI Agent Runtime, Zero-Footprint Side Panel, Per-Profile Subagents & Studio UI Overhaul
- **Defense-in-Depth Agent Runtime (Phases 0–2)**: Delivered single-chokepoint `BrowserToolRuntime`, HMAC `Capability Token` bound to `ProfileId`/`SessionGeneration`/`Audience`/`ConnectionNonce`, independent heartbeat-backed `AgentRelayKillSwitch` + pinned-IP `AgentEgressRelay` SSRF/DNS-rebinding protection, two-phase human approval (`PreActionGrant` + `PostNavigationRecheck`) with CAS `ProfileActionLease` serialization, `workspace-host.lock` single-host state machine, persistent `CdpSessionHub` (AXTree + open Shadow DOM / iframe `Ref` snapshots, `DocumentEpoch` staleness checks, dialog/file sandboxing), and SQLite `user_version = 5` cross-process migration with `FileAgentSecretStore` & `FileAgentArtifactStore`.
- **Dual Interactive Surfaces (Form 1 Desktop Studio + Form 2 In-Browser MV3 Side Panel)**: Built a full-height conversational AI Agent workspace with dedicated Operator, Model, Skill, and Plugin configuration views plus anti-repeat human approval dialogs, alongside `extensions/isles-agent-sidepanel` (zero `content_scripts`, zero `debugger`, zero page-fingerprint surface, communicating over OS-ACL named pipes with parent-process ancestry verification and live bidirectional desktop sync).
- **Per-Profile Subagent Coordinator & Cross-Process Schedule Claiming (Phase 4)**: Added `depth=1` `AgentSubagentCoordinator` (per-profile concurrency = 1, isolated leases and token/step budgets, `isles agent batch`, and `/api/v1/agent/*` bringing the specification to **43 OpenAPI operations**), plus cross-process `BEGIN IMMEDIATE` heartbeat lease claiming for `automation_schedules`.
- **Full-App Studio Visual & Accessibility Overhaul**: Redesigned dark/light theme tokens and collapsible sidebar hierarchy, eliminated nested input borders, preserved unsaved edits across optimistic concurrency conflicts, and verified zero text/control clipping across `1200×760` and `960×620` bilingual viewports (**689 automated tests**).

---

## Future Direction (Planned / Backlog)

> [!NOTE]
> The items below represent candidate directions for future releases and community contributions. See [CONTRIBUTING.md](../CONTRIBUTING.md) if you would like to propose or help build any of them.

- [ ] **Linux & macOS Prebuilt Kernels & Desktop Packaging**: Cross-platform Chromium 159 GN profiles, build scripts, and native desktop packages.
- [ ] **Optional Zero-Trust Self-Hosted Sync**: End-to-end encrypted workspace sync over user-controlled storage (S3 / WebDAV / Git) while keeping zero-telemetry local-first defaults intact.
- [ ] **Verified Offline `.crx` Unpacking**: Extend the isolated unpacked extension pipeline with offline `.crx` signature verification and versioned extension bundles.

<div align="center">

---

<sub>[← Back to README](../README.en.md) · [简体中文](ROADMAP.md) · [Automation Guide](AUTOMATION.en.md) · <a href="#top">↑ Back to top</a></sub>

</div>
