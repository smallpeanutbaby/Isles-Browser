# Security Policy

## Scope & Design Principles

Isles Browser follows a defense-in-depth local security model:

1. **Fail-Closed Kernel Launch**: The hardened Chromium patch series (`isles-0010`, `isles-0011`, `isles-0019`) refuses to start (exit code `78`) if fingerprint configuration or OS crypt keys are missing or invalid, preventing silent fallback to the host machine's real fingerprint.
2. **No Secrets on Command Line or Disk**: Fingerprint payloads and 32-byte OS crypt keys are passed over anonymous pipes (`isles-0013`), and saved proxy passwords are encrypted locally via Windows DPAPI (`DataProtectionScope.CurrentUser`) rather than stored in plaintext.
3. **No Proprietary Binary Redistribution**: Widevine CDM binaries are never bundled (`bundle_widevine_cdm = false`), and no remote telemetry or auto-update private keys exist in this repository.

## Reporting a Vulnerability

If you discover a security issue (such as fingerprint/IP/DNS leakage, proxy bypass, secret exposure, or unsafe IPC/file handling):

- Please avoid publishing exploit details in a public issue before a fix is available.
- Open a private GitHub Security Advisory on the repository (or contact the maintainers privately) with reproduction steps and affected versions.
