<a id="top"></a>

<div align="center">

# Security Policy

**Defense-in-Depth Local Security Model & Vulnerability Disclosure**

<p>
  <img src="https://img.shields.io/badge/Kernel-Fail--Closed%20(Exit%2078)-18181B?style=flat-square" alt="Fail-Closed" />
  <img src="https://img.shields.io/badge/IPC-Win32%20%26%20POSIX%20Pipes-0F766E?style=flat-square" alt="Win32 & POSIX Pipes" />
  <img src="https://img.shields.io/badge/Secrets-DPAPI%20%2F%20AES--256--GCM-512BD4?style=flat-square" alt="DPAPI / AES-256-GCM" />
  <img src="https://img.shields.io/badge/Automation-127.0.0.1%20Opt--In-16A34A?style=flat-square" alt="Loopback Opt-In" />
</p>

[← Back to README](README.en.md) · [简体中文主页](README.md) · [Contributing](CONTRIBUTING.md)

</div>

---

## Security Controls at a Glance

| Threat Surface | Defense Mechanism | Enforcement Point |
|---|---|---|
| Bare or malformed kernel launch | Fail-closed exit (`78`) or fatal abort (`LOG(FATAL)`) — never falls back to host identity | `isles-0010`, `isles-0011`, `isles-0019` |
| Process command-line / temp-file snooping | Win32 anonymous pipes (`HANDLE_LIST`) on Windows; POSIX pipes (`--fury-fp-fd`/`--fury-oscrypt-fd`) on Linux/macOS | `Win32PipeProcessLauncher.cs`, `PosixPipeProcessLauncher.cs`, `isles-0013` |
| Plaintext proxy & cookie secrets on disk | Windows DPAPI (`CurrentUser`) on Windows; POSIX `AES-256-GCM` (strict `0600` verified/tightened `.isles-master.key` or `ISLES_MASTER_PASSPHRASE` PBKDF2-SHA256) on Linux/macOS | `DpapiSecretProtector.cs`, `PosixSecretProtector.cs`, `ProfileKeyStore.cs` |
| Cross-origin / DNS-rebinding attacks on local API | Strict `127.0.0.1` bind, `Host` allowlist, total `Origin` rejection, constant-time Bearer auth, short-lived capability tokens, a separate admin token, and cancellation runner-tree termination | `LocalAutomationApiServer.cs`, `CliApplication.cs` |
| AI agent misled by page content (prompt injection) | MCP safe mode hides and refuses script evaluation, cookies, profile deletion, and proxy/extension changes; per-run site allowlist; actions that need approval are refused when nobody can approve them; audit log | `McpServer.cs`, `BrowserToolRuntime.cs`, `FileAgentAuditSink.cs` |
| Multi-window sync abuse / bookmark / extension tampering | Loopback-only bounded CDP sync (per-field + 64 KB UTF-8 caps, zero global hooks), fail-closed bookmark seeding, and pre-launch `manifest.json` + allowlist extension isolation | `CdpWindowSynchronizer.cs`, `ChromiumBookmarksSeeder.cs`, `ProfileExtensionValidator.cs` |
| Concurrent profile corruption / log injection | Cross-OS exclusive lease locks (`locks/*.lock`: Win32 Toolhelp32, Linux `/proc`, macOS `ps -ww`) & CR/LF-sanitized rolling logs | `FileProfileLeaseManager.cs`, `LocalFileLoggerProvider.cs` |

---

## Scope & Design Principles

Isles Browser follows a defense-in-depth local security model:

1. **Fail-Closed Kernel Launch**: The hardened Chromium patch series enforces fail-closed startup without ever falling back to the host machine's real fingerprint:
   - Missing configuration, invalid/unknown/out-of-range config keys, or passing the wrong platform's config switch terminates the browser process immediately with exit code `78` (`isles-0010`, `isles-0019`).
   - Invalid ICU timezone IDs, invalid BCP-47 locales, or invalid/short 32-byte `os_crypt` keys trigger an immediate fatal abort (`LOG(FATAL)` in `isles-0011`) rather than reverting to host defaults or deleting encrypted cookies.
2. **No Runtime Fingerprint Payload or Saved Proxy/Cookie Secrets on Command Line or Plaintext Secret Storage**: At launch time, full effective fingerprint payloads and 32-byte `os_crypt` keys are passed over OS anonymous pipes (Win32 `HANDLE_LIST` via `isles-0013` on Windows; POSIX inherited FDs `--fury-fp-fd`/`--fury-oscrypt-fd` on Linux/macOS) rather than command-line flags or temp files. Saved proxy passwords (`proxies.password_protected`) and per-profile 32-byte `os_crypt` keys (`.isles-oscrypt.dpapi`) are encrypted locally via Windows DPAPI (`DataProtectionScope.CurrentUser`) on Windows, or via `AES-256-GCM` on Linux/macOS (backed by a `.isles-master.key` file whose Unix permissions are verified and tightened to exact `0600` on every load—failing closed if unreadable or unable to tighten—or a PBKDF2-SHA256 310,000-iteration key derived from `ISLES_MASTER_PASSPHRASE` + `.isles-master.salt`). First-time creation of `.isles-master.key`/`.salt` and `.isles-oscrypt.dpapi` is serialized with cross-process exclusive init locks (`locks/master-secret.lock` and `profiles/<guid>/.isles-oscrypt.lock`) plus flushed `0600` temp-file atomic moves to prevent POSIX `rename(2)` overwrite or partial-read races. Non-secret user-authored profile metadata, optional `fingerprint_overrides`, `startup_urls`, `bookmarks`, `extension_paths_json`, `profile_templates`, and `automation_schedules` are persisted in plaintext columns inside the local SQLite database (`isles.db`, protected by OS user-profile permissions).
3. **No Proprietary Binary Redistribution & Reduced Google Background Services**: Widevine CDM binaries are never bundled (`bundle_widevine_cdm = false`), and `fury/0901` / `fury/0907` disable Google Safe Browsing and background extension auto-updates to eliminate unsolicited Google network calls (users should note these default Chromium safety/update features are intentionally turned off in isolated profiles). No product telemetry or auto-update private keys exist in this repository (optional egress IP lookup can be disabled by clearing its URL in Settings).
4. **Loopback-Only Opt-In Automation & Operational Hygiene**:
   - Local CDP remote debugging, controlled-CDP multi-window synchronization (`CdpWindowSynchronizer`, using zero global OS hooks), and the Automation HTTP API are disabled by default and bind strictly to `127.0.0.1`.
   - The HTTP API validates `Host` headers against DNS rebinding, rejects requests carrying browser `Origin` headers, and enforces constant-time `Authorization: Bearer <token>` checks on every endpoint. Controlling a browser session additionally requires a capability token that is bound to one profile, one browser session, and one client, and expires within 5 minutes; script evaluation, cookies, raw CDP, and starting agent runs also require the separate admin token. Scripts started by `isles run` receive the Bearer token but not the admin token; they do control their own profile through its CDP endpoint, so only run scripts you trust. While enabled, its runtime port and both tokens are written to the sensitive local discovery file `<dataDir>/automation-api.json` (coordinated via `<dataDir>/locks/workspace-host.lock`) and best-effort removed on clean shutdown when still owned by the exiting process (an abnormal crash or external file lock may leave the file behind). Cancelling `isles run` or `isles batch run` terminates the spawned Node.js runner process tree (`Kill(entireProcessTree: true)`) so orphaned runners cannot retain `ISLES_API_TOKEN` or CDP endpoints.
   - Cross-process exclusive profile leases (`<dataDir>/locks/<profileId>.lock`) guard active profiles across Desktop, CLI, and API processes on Windows (Toolhelp32), Linux (`/proc/<pid>/stat` + `cmdline`), and macOS (`/bin/ps -ww`), failing closed on unreadable/corrupt lock files while safely reclaiming confirmed dead-host locks. Existing corrupted `Default/Bookmarks` files are never overwritten by `ChromiumBookmarksSeeder`. Rolling diagnostic logs (`<dataDir>/logs/isles-*.log`) replace CR/LF (`\r`/`\n`) to prevent log injection and omit proxy passwords, Bearer tokens, and browsed target hostnames (while operational entries may record configured proxy endpoints/ports or profile IDs).

---

## Reporting a Vulnerability

> [!IMPORTANT]
> If you discover a security issue (such as fingerprint/IP/DNS leakage, proxy bypass, secret exposure, or unsafe IPC/file handling):
>
> - Please **do not** publish exploit details in a public issue before a fix is available.
> - Open a private **GitHub Security Advisory** on the repository (or contact the maintainers privately) with reproduction steps and affected versions.

<div align="center">

---

<sub>[← Back to README](README.en.md) · [简体中文主页](README.md) · <a href="#top">↑ Back to top</a></sub>

</div>
