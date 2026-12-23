# Security Policy

## Scope & Design Principles

Isles Browser follows a defense-in-depth local security model:

1. **Fail-Closed Kernel Launch**: The hardened Chromium patch series enforces fail-closed startup without ever falling back to the host machine's real fingerprint:
   - Missing configuration, invalid/unknown/out-of-range config keys, or passing the wrong platform's config switch terminates the browser process immediately with exit code `78` (`isles-0010`, `isles-0019`).
   - Invalid ICU timezone IDs, invalid BCP-47 locales, or invalid/short 32-byte `os_crypt` keys trigger an immediate fatal abort (`LOG(FATAL)` in `isles-0011`) rather than reverting to host defaults or deleting encrypted cookies.
2. **No Fingerprint or Saved Proxy/Cookie Secrets on Command Line or Plaintext Storage**: Fingerprint payloads and 32-byte `os_crypt` keys are passed over Win32 anonymous pipes (`isles-0013`) rather than command-line flags or temp files, and saved proxy passwords are encrypted locally via Windows DPAPI (`DataProtectionScope.CurrentUser`) rather than stored in plaintext.
3. **No Proprietary Binary Redistribution & Reduced Google Background Services**: Widevine CDM binaries are never bundled (`bundle_widevine_cdm = false`), and `fury/0901` / `fury/0907` disable Google Safe Browsing and background extension auto-updates to eliminate unsolicited Google network calls (users should note these default Chromium safety/update features are intentionally turned off in isolated profiles). No product telemetry or auto-update private keys exist in this repository (optional egress IP lookup can be disabled by clearing its URL in Settings).
4. **Loopback-Only Opt-In Automation & Operational Hygiene**:
   - Local CDP remote debugging and the Automation HTTP API are disabled by default and bind strictly to `127.0.0.1`.
   - The HTTP API validates `Host` headers against DNS rebinding, rejects requests carrying browser `Origin` headers, and enforces constant-time `Authorization: Bearer <token>` checks on every endpoint. While enabled, its runtime port and Bearer token are written to the sensitive local discovery file `<dataDir>/automation-api.json` (coordinated via `<dataDir>/locks/automation-api.lock`) and best-effort removed on clean shutdown when still owned by the exiting process (an abnormal crash or external file lock may leave the file behind).
   - Cross-process exclusive profile leases (`<dataDir>/locks/<profileId>.lock`) guard active profiles across Desktop, CLI, and API processes. Rolling diagnostic logs (`<dataDir>/logs/isles-*.log`) replace CR/LF (`\r`/`\n`) to prevent log injection and omit proxy passwords, Bearer tokens, and browsed target hostnames (while operational entries may record configured proxy endpoints/ports or profile IDs).

## Reporting a Vulnerability

If you discover a security issue (such as fingerprint/IP/DNS leakage, proxy bypass, secret exposure, or unsafe IPC/file handling):

- Please avoid publishing exploit details in a public issue before a fix is available.
- Open a private GitHub Security Advisory on the repository (or contact the maintainers privately) with reproduction steps and affected versions.
