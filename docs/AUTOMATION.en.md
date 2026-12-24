<a id="top"></a>

<div align="center">

# Isles Browser Automation Guide

**Local CDP · Native CLI · Authenticated HTTP API · stdio MCP · Node.js Runner**

<p>
  <img src="https://img.shields.io/badge/Bind-127.0.0.1%20Loopback-18181B?style=flat-square" alt="Loopback Only" />
  <img src="https://img.shields.io/badge/HTTP%20API-19%20Endpoints-0F766E?style=flat-square" alt="19 HTTP Endpoints" />
  <img src="https://img.shields.io/badge/CLI-19%20Commands-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt="19 CLI Commands" />
  <img src="https://img.shields.io/badge/MCP-14%20Tools-181717?style=flat-square&logo=modelcontextprotocol&logoColor=white" alt="14 MCP Tools" />
  <img src="https://img.shields.io/badge/Node.js-%E2%89%A5%2022-339933?style=flat-square&logo=nodedotjs&logoColor=white" alt="Node.js 22+" />
</p>

[简体中文](AUTOMATION.md) · **English** · [← Back to README](../README.en.md)

</div>

---

Isles Browser ships an **opt-in (disabled by default)**, strictly **loopback-only (`127.0.0.1`)** automation stack that keeps every anti-detect and isolation guarantee intact:

<table>
  <tr>
    <td width="50%" valign="top">
      <b>🛡️ Fingerprint &amp; Anti-Detect Parity</b><br />
      Kernel patch <code>fury/0300</code> keeps <code>navigator.webdriver === false</code> even over CDP, alongside the full Schema v1 read-only shared-memory fingerprint pipeline.
    </td>
    <td width="50%" valign="top">
      <b>🌐 Anti-DNS-Leak Proxy Relays</b><br />
      Profiles bound to upstream proxies still route exclusively through their ephemeral <code>127.0.0.1</code> SOCKS5 relay with <code>--host-resolver-rules</code>.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <b>🍪 Persistent Per-Profile Login State</b><br />
      Isolated <code>user-data</code> + DPAPI 32-byte <code>os_crypt</code> key; shutdown prefers browser-level CDP <code>Browser.close</code> so cookies and sessions flush cleanly across restarts.
    </td>
    <td width="50%" valign="top">
      <b>🔒 Cross-Process Exclusive Leases</b><br />
      <code>&lt;dataDir&gt;\locks\&lt;profile-guid&gt;.lock</code> coordinates Desktop, CLI, HTTP API, and MCP processes so active profiles cannot be corrupted or deleted concurrently.
    </td>
  </tr>
</table>

## Table of Contents

1. [Prerequisites & Building `isles.exe`](#1-prerequisites--building-islesexe)
2. [Hosting Modes & Discovery Files](#2-hosting-modes--discovery-files)
3. [Controlled Local CDP Remote Debugging](#3-controlled-local-cdp-remote-debugging)
4. [Authenticated Loopback HTTP API Reference](#4-authenticated-loopback-http-api-reference)
5. [Native CLI (`isles`) Command Reference](#5-native-cli-isles-command-reference)
6. [Cookie Export / Import & Session Portability](#6-cookie-export--import--session-portability)
7. [JS Automation Runner (`isles run`)](#7-js-automation-runner-isles-run)
8. [Native stdio MCP Server (`isles mcp`) & All 14 Tools](#8-native-stdio-mcp-server-isles-mcp--all-14-tools)
9. [Security Boundaries, Known Limits & FAQ](#9-security-boundaries-known-limits--faq)

---

## 1. Prerequisites & Building `isles.exe`

- **OS**: Windows 10 / 11 x64
- **Ready Isles Chromium Kernel**: Configured via Desktop Settings, synced into `kernel/current/`, or specified via `ISLES_KERNEL_PATH`
- **Node.js ≥ 22** (required for the zero-dependency global-`WebSocket` driver in `automation/isles-runtime.mjs`; if `playwright` or `playwright-core` is installed in Node's resolution path, the runner upgrades automatically)

Building the solution outputs `src\IslesBrowser.Cli\bin\Release\net10.0\isles.exe` (**not automatically added to `PATH`**):

```powershell
# Option A: Run directly via dotnet from the repository root
dotnet run --project src/IslesBrowser.Cli --configuration Release -- diagnose --json

# Option B: Add the CLI output folder to your current terminal PATH
$env:PATH = "$PWD\src\IslesBrowser.Cli\bin\Release\net10.0;$env:PATH"
isles --help

# Option C: Publish win-x64 NativeAOT CLI binary (+ e_sqlite3.dll + automation/*.mjs)
dotnet publish src/IslesBrowser.Cli/IslesBrowser.Cli.csproj -c Release -r win-x64 -p:NativeAot=true -p:NuGetLockFilePath="obj\aot.lock.json" -o artifacts/publish-cli-aot
```

> [!TIP]
> Shorthand `isles ...` examples below assume `isles.exe` is on your `PATH`; otherwise substitute the full executable path or `dotnet run --project src/IslesBrowser.Cli --configuration Release -- ...`.

---

## 2. Hosting Modes & Discovery Files

```mermaid
flowchart LR
    subgraph Clients["Automation Clients"]
        CLI["isles CLI"]
        MCP["AI Agent / MCP<br/>(isles mcp)"]
        RUN["JS Runner / Playwright<br/>(isles run)"]
        HTTP["Custom HTTP Client"]
    end

    subgraph Host["Local Host (Desktop --enable-api or isles serve)"]
        API["LocalAutomationApiServer<br/>127.0.0.1 · Bearer · Host/Origin Guards"]
        MGR["ProfileSessionManager<br/>Lease Lock · Win32 Pipes · SOCKS5 Relay"]
    end

    subgraph Browser["Isolated Profile"]
        CDP["Isles Chromium 159<br/>127.0.0.1 Loopback CDP · webdriver=false"]
    end

    CLI -->|"Bearer HTTP"| API
    HTTP -->|"Bearer HTTP"| API
    MCP -->|"Auto-discover or in-process"| API
    RUN -->|"Auto-discover or ephemeral"| API
    RUN -.->|"connectOverCDP / WS"| CDP
    API --> MGR
    MGR -->|"Pipe IPC + Loopback Relay"| CDP
```

| Scenario | Recommended Mode | Behavior |
|---|---|---|
| Watch profiles visually in UI while driving scripts/agents | **Desktop Local Automation API** | Enable in `Settings → Automation & Local CDP`, or start `IslesBrowser.Desktop.exe --enable-api [--api-port <port>]` |
| Headless server or multi-command CLI scripts | **Headless daemon `isles serve`** | Runs in the foreground until `Ctrl+C`, gracefully stopping all managed sessions on exit |
| One-shot JS script execution | **Direct `isles run` (no `serve` required)** | Auto-starts an ephemeral in-process API + profile and shuts down cleanly after script completion |
| AI agent integration (Claude / Cursor / VS Code / Antigravity / Codex) | **Native `isles mcp`** | Reuses a running local API daemon if present; otherwise manages sessions in-process and stops them on EOF |

When Desktop or `isles serve` enables the local HTTP API, two runtime files are managed under `<dataDir>` (default `%LOCALAPPDATA%\IslesBrowser\`, overridable via `--data-dir`):

- `<dataDir>\locks\automation-api.lock`: Exclusive publisher lock preventing two API daemons from contending on the same data directory.
- `<dataDir>\automation-api.json`: **Sensitive runtime discovery file** holding the active loopback port and 256-bit random Bearer token (best-effort removed on clean shutdown when still owned by the exiting process; an abnormal crash or external file lock may leave it behind):

```json
{
  "processId": 18420,
  "port": 51923,
  "baseUrl": "http://127.0.0.1:51923",
  "token": "<64-hex-char-random-bearer-token>",
  "mode": "daemon",
  "startedAtUtc": "2026-12-23T16:00:00Z"
}
```

---

## 3. Controlled Local CDP Remote Debugging

1. **Enable via Desktop UI**: Turn on local CDP in `Settings → Automation & Local CDP` (`0` = ephemeral loopback port). Running profiles display a `CDP :<port>` badge.
2. **Enable via CLI / API / MCP**: Enabled automatically by `isles launch <profile> --cdp`, `POST /api/v1/profiles/{id}/launch` (`enableCdp` defaults to `true`), and `isles_launch_profile`.
3. **Race-Free Endpoint Discovery**: Before spawn, Isles removes any stale `<user-data-dir>\DevToolsActivePort`, passes `--remote-debugging-address=127.0.0.1 --remote-debugging-port=<0|port>`, and verifies both the newly written `DevToolsActivePort` and `http://127.0.0.1:<port>/json/version` via [CdpEndpointResolver.cs](../src/IslesBrowser.Infrastructure/Kernel/CdpEndpointResolver.cs).

### Connecting with Playwright

```javascript
import { chromium } from 'playwright';

const browser = await chromium.connectOverCDP('http://127.0.0.1:51234');
const context = browser.contexts()[0] ?? await browser.newContext();
const page = context.pages()[0] ?? await context.newPage();

await page.goto('https://example.com');
const webdriver = await page.evaluate(() => navigator.webdriver); // false (via fury/0300)
console.log({ title: await page.title(), webdriver });

// Disconnects Playwright without killing the Isles browser window
await browser.close();
```

---

## 4. Authenticated Loopback HTTP API Reference

Implemented without external HTTP frameworks in [LocalAutomationApiServer.cs](../src/IslesBrowser.Infrastructure/Automation/LocalAutomationApiServer.cs):

> [!IMPORTANT]
> - **Loopback Binding**: Strictly binds `127.0.0.1` (`IPAddress.Loopback`).
> - **DNS Rebinding Guard**: `Host` must match `127.0.0.1:<port>`, `localhost:<port>`, or `[::1]:<port>` (`403 Forbidden` otherwise).
> - **Cross-Origin Rejection**: Rejects **every** request carrying an `Origin` header (`403 Forbidden`).
> - **Constant-Time Bearer Auth**: Every `/api/v1/*` route requires `Authorization: Bearer <token>` (`401 Unauthorized` otherwise).

- **Framing & Limits**:
  - `Transfer-Encoding: chunked` is rejected (`411 Length Required`; send `Content-Length`; `Expect: 100-continue` is supported).
  - Max headers: `8 KB`; max body: `256 KB` default, `512 KB` for `/api/v1/proxies/import`, `4 MB` for `/api/v1/sessions/{id}/cookies` (`413 Content Too Large`).
  - Max concurrent connections: `32` (`503`); per-request server timeout: `25s` (`504 Gateway Timeout`).

### All 19 HTTP Endpoints

| Method | Path | Purpose | Body | Success |
|---|---|---|---|---|
| `GET` | `/api/v1/health` | Server, kernel, and active-session health | None | `200 OK` |
| `GET` | `/api/v1/profiles` | List profiles with live running/CDP state | None | `200 OK` |
| `POST` | `/api/v1/profiles` | Create an isolated profile (optional `fingerprintOverrides`) | `CreateProfileRequest` | `201 Created` |
| `PUT` | `/api/v1/profiles/{id}` | **Full replacement** of profile fields and optional `fingerprintOverrides` (omitting `groupName`, `proxyId`, `notes`, or `fingerprintOverrides` clears them to `null`; supports optional `expectedUpdatedAt` optimistic concurrency guard returning `409 Conflict`; 75-rule pre-flight validated) | `CreateProfileRequest` | `200 OK` |
| `DELETE` | `/api/v1/profiles/{id}` | Delete a stopped profile and its local folder | None | `200 OK` |
| `POST` | `/api/v1/profiles/{id}/launch` | Launch (or reuse) a profile with optional CDP | `LaunchProfileRequest` (optional) | `200 OK` |
| `POST` | `/api/v1/profiles/{id}/stop` | Gracefully stop a profile (optional `expectedSessionId`) | `StopProfileRequest` (optional) | `200 OK` |
| `GET` | `/api/v1/proxies` | List saved proxies (redacted, no passwords) | None | `200 OK` |
| `POST` | `/api/v1/proxies/import` | Batch import proxy lines (DPAPI encrypted) | `{ "lines": "..." }` | `200 OK` |
| `GET` | `/api/v1/sessions` | List active sessions & loopback CDP endpoints | None | `200 OK` |
| `POST` | `/api/v1/sessions/stop-all` | Gracefully stop all active sessions & relays | None | `200 OK` |
| `GET` | `/api/v1/sessions/{id}/targets` | List open CDP page/worker targets | None | `200 OK` |
| `GET` | `/api/v1/sessions/{id}/cookies` | Export all cookies as standardized JSON envelope | None | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/cookies` | Import cookies (JSON / Playwright `storageState` / Netscape `cookies.txt`) | Raw text (up to 4 MB) | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/navigate` | Navigate a tab to `http(s)://` or `about:blank` | `NavigateRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/observe` | Capture structured DOM/viewport observation (+ optional PNG) | `ObserveRequest` (optional) | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/eval` | Evaluate JavaScript expression and return JSON value | `EvalRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/screenshot` | Capture PNG screenshot (Base64) | `ScreenshotRequest` (optional) | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/cdp` | Raw CDP command passthrough (`browser` or `page` scope) | `CdpCommandRequest` | `200 OK` |

### Common Error Status Codes

| Status Code | When Returned |
|---|---|
| `400 Bad Request` | Invalid JSON, missing required fields, malformed GUID, invalid `fingerprintOverrides`, unknown `proxyId`, or all cookie records failed to parse |
| `401 Unauthorized` | Missing or invalid `Authorization: Bearer <token>` header |
| `403 Forbidden` | Non-loopback `Host` header, or any request carrying an `Origin` header |
| `404 Not Found` | Unknown route, profile not found, or session not running |
| `409 Conflict` | Deleting a running/externally leased profile, `expectedUpdatedAt` optimistic concurrency mismatch on `PUT /api/v1/profiles/{id}`, session launched without CDP, or launch conflict |
| `411 Length Required` | Request uses `Transfer-Encoding: chunked` instead of `Content-Length` |
| `413 Content Too Large` | Request body exceeds the route's size limit |
| `422 Unprocessable Entity` | Kernel rejected the fingerprint payload (exit code `78`) |
| `502 Bad Gateway` | Loopback CDP HTTP/WebSocket transport or CDP command execution failed |
| `503 Service Unavailable` | No valid kernel detected, or concurrent connection limit (`32`) reached |
| `504 Gateway Timeout` | Local operation or CDP response timed out (`25s` default) |

### PowerShell Quick Example

```powershell
$disc = Get-Content "$env:LOCALAPPDATA\IslesBrowser\automation-api.json" -Raw | ConvertFrom-Json
$headers = @{ Authorization = "Bearer $($disc.token)" }

Invoke-RestMethod -Uri "$($disc.baseUrl)/api/v1/health" -Headers $headers

$profile = Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/profiles" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ name = 'API-Demo-01'; groupName = 'Auto' } | ConvertTo-Json)

$session = Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/profiles/$($profile.id)/launch" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ initialUrl = 'https://example.com'; enableCdp = $true; cdpPort = 0; headless = $false } | ConvertTo-Json)

Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/sessions/$($profile.id)/cdp" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ method = 'Browser.getVersion'; scope = 'browser' } | ConvertTo-Json)

Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/profiles/$($profile.id)/stop" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ expectedSessionId = $session.sessionId } | ConvertTo-Json)
```

---

## 5. Native CLI (`isles`) Command Reference

- **Global Options**: `--data-dir <path>` (override `%LOCALAPPDATA%\IslesBrowser`), `--json` (machine-readable JSON).
- **Profile Resolution (`<id|name>`)**: Matches exact GUID, unique case-insensitive name, or unique GUID prefix (ambiguous matches fail safely).

| Command | Syntax & Flags | Requires Running Daemon? |
|---|---|---|
| `diagnose` | `isles diagnose [--json]` | No (exits `1` if no kernel detected) |
| `serve` | `isles serve [--port <p>] [--json]` | Runs foreground daemon until `Ctrl+C` |
| `mcp` | `isles mcp` | No (reuses daemon if running, else in-process) |
| `profiles list` | `isles profiles list [--json]` | No |
| `profiles create` | `isles profiles create <name> [--group <g>] [--proxy <guid>] [--notes <n>] [--json]` | No |
| `profiles delete` | `isles profiles delete <id\|name> [--json]` | No (guards via cross-process lease lock) |
| `proxies list` | `isles proxies list [--json]` | No |
| `proxies import` | `isles proxies import --in <proxies.txt> [--json]` | No |
| `launch` | `isles launch <id\|name> [--url <http(s)://...>] [--cdp\|--no-cdp] [--cdp-port <p>] [--headless] [--wait] [--json]` | **Yes** unless `--wait` is passed |
| `stop` | `isles stop <id\|name> \| --all [--json]` | **Yes** |
| `sessions` | `isles sessions [--json]` | No (returns empty list if no daemon) |
| `targets` | `isles targets <id\|name> [--json]` | **Yes** |
| `navigate` | `isles navigate <id\|name> <url> [--target <id>] [--json]` | **Yes** |
| `observe` | `isles observe <id\|name> [--target <id>] [--screenshot <pngPath>] [--json]` | **Yes** |
| `eval` | `isles eval <id\|name> <js-expression> [--target <id>] [--json]` | **Yes** |
| `screenshot` | `isles screenshot <id\|name> --out <file.png> [--target <id>] [--full-page] [--json]` | **Yes** |
| `cookies export` | `isles cookies export <id\|name> [--out <cookies.json>] [--json]` | **Yes** |
| `cookies import` | `isles cookies import <id\|name> --in <cookies.json\|cookies.txt> [--json]` | **Yes** |
| `run` | `isles run <script.mjs> --profile <id\|name> [--artifacts <dir>] [--url <url>] [--headless] [--keep-open] [--node <path>] [--json]` | No (`--keep-open` requires daemon) |

---

## 6. Cookie Export / Import & Session Portability

[BrowserCookieParser.cs](../src/IslesBrowser.Core/Automation/BrowserCookieParser.cs) accepts three input formats (parse errors never echo cookie values):

1. **Isles Cookie Envelope JSON** (`{ "profileId": "...", "exportedAtUtc": "...", "cookies": [...] }`)
2. **Playwright `storageState` JSON** (`{ "cookies": [...] }`) or a **raw Cookie JSON array**
3. **Netscape `cookies.txt`** (tab-delimited, supporting `#HttpOnly_` prefixes and `#` comments)

```powershell
isles cookies export US-Research-01 --out .\us-cookies.json
isles cookies import US-Backup-02 --in .\us-cookies.json
```

> [!NOTE]
> Due to Chromium App-Bound Encryption (`v20`) and anti-correlation isolation boundaries, hot-attaching to a host Chrome/Edge profile directory is intentionally unsupported; migrate cookies explicitly via export/import instead.

---

## 7. JS Automation Runner (`isles run`)

`isles run` invokes [automation/runner.mjs](../automation/runner.mjs) + [automation/isles-runtime.mjs](../automation/isles-runtime.mjs):

- **Automatic Driver Upgrade**: Uses Playwright (`driver: "playwright"`) automatically if `playwright` or `playwright-core` is resolvable; otherwise uses the zero-dependency Node.js ≥ 22 global-`WebSocket` CDP driver (`driver: "cdp-native"`).
- **Injected Environment Variables**: `ISLES_CDP_URL`, `ISLES_CDP_WS`, `ISLES_API_URL`, `ISLES_API_TOKEN`, `ISLES_PROFILE_ID`, `ISLES_PROFILE_NAME`, `ISLES_ARTIFACTS_DIR`.
- **Script Contract**: Export `default async function ({ page, context, browser, isles, expect })` (or named `export async function run(...)`).
- **Built-in Helpers**:
  - `page` (`NativeCdpPage` or Playwright `Page`): `goto`, `evaluate`, `url`, `title`, `content`, `waitForSelector`, `click`, `fill`, `screenshot`, `send`, `close`
  - `context`: `pages()`, `newPage()`, `cookies()`, `addCookies(cookies)`
  - `isles`: `session`, `artifactPath(relativeName)` (traversal-guarded & recorded into `receipt.json`), `observe({ targetId, screenshot })`, `cookies.export()`, `cookies.import(arr)`, `cdp(method, params)`
  - `expect(actual)`: `toBe`, `toEqual`, `toContain`, `toMatch`, `toBeTruthy`, `toBeFalsy`, `toHaveLength`, plus `.not.*`
- **Structured Receipt**: Writes `receipt.json` (`ok`, `script`, `profileId`, `driver`, `startedAt`, `finishedAt`, `durationMs`, `result`, `artifacts`, `error`) to `--artifacts <dir>` and prints it to stdout. See [automation/examples/check-fingerprint.mjs](../automation/examples/check-fingerprint.mjs).

---

## 8. Native stdio MCP Server (`isles mcp`) & All 14 Tools

[McpServer.cs](../src/IslesBrowser.Cli/McpServer.cs) implements a zero-dependency stdio JSON-RPC 2.0 MCP server (`protocolVersion: "2024-11-05"`, methods `initialize`, `ping`, `tools/list`, `tools/call`).

### Client Configuration Example

```json
{
  "mcpServers": {
    "isles-browser": {
      "command": "D:\\path\\to\\isles.exe",
      "args": ["mcp"]
    }
  }
}
```

### Complete Tool Table (14 Tools)

| Tool | Description | Arguments (`*` = required) |
|---|---|---|
| `isles_diagnose` | Inspect kernel, SQLite workspace, and daemon health | None |
| `isles_list_profiles` | List all profiles with running session & CDP status | None |
| `isles_create_profile` | Create a new isolated profile | `name*` (string), `groupName` (string), `proxyId` (string GUID), `notes` (string) |
| `isles_delete_profile` | Delete a stopped profile and clean up local folder | `profile*` (string: GUID / unique prefix / name) |
| `isles_launch_profile` | Launch a profile with loopback CDP enabled | `profile*` (string), `initialUrl` (string), `cdpPort` (integer, `0` = auto), `headless` (boolean) |
| `isles_stop_profile` | Gracefully stop a running profile & proxy relay | `profile*` (string) |
| `isles_list_sessions` | List all active sessions & loopback CDP endpoints | None |
| `isles_list_targets` | List open CDP page/worker targets for a session | `profile*` (string) |
| `isles_navigate` | Navigate a tab to `http://`, `https://`, or `about:blank` | `profile*` (string), `url*` (string), `targetId` (string) |
| `isles_observe` | Structured page observation (URL, title, visible elements, optional PNG) | `profile*` (string), `targetId` (string), `includeScreenshot` (boolean) |
| `isles_evaluate` | Evaluate JavaScript expression in a tab | `profile*` (string), `expression*` (string), `targetId` (string), `awaitPromise` (boolean, default `true`) |
| `isles_screenshot` | Capture PNG screenshot (returns Base64 or saves to `outputPath`) | `profile*` (string), `targetId` (string), `fullPage` (boolean), `outputPath` (string) |
| `isles_export_cookies` | Export all cookies from a running profile as JSON | `profile*` (string) |
| `isles_import_cookies` | Import JSON / Playwright `storageState` / Netscape cookies | `profile*` (string), `cookies*` (string) |

---

## 9. Security Boundaries, Known Limits & FAQ

<details open>
<summary><b>1. Foreground Daemon (<code>isles serve</code>)</b></summary>

`isles serve` blocks in the foreground until cancelled (`Ctrl+C`); run subsequent `isles` commands in a second terminal (or enable Local Automation API in Desktop Settings).
</details>

<details open>
<summary><b>2. Discovery File Lifecycle (<code>automation-api.json</code>)</b></summary>

`<dataDir>\automation-api.json` holds the active Bearer token while the API is running and is best-effort deleted on clean shutdown if still owned by the exiting process; stale files left after a hard crash are ignored once PID liveness checks fail.
</details>

<details open>
<summary><b>3. Known Prebuilt Chromium 159 Renderer CIG Note</b></summary>

Because `windows-x64-oss.gn` / `windows-x64-full.gn` combine `is_component_build = false` with `is_component_ffmpeg = true`, Chromium 159's Windows renderer startup CIG (`PreSpawnChild`) can reject unsigned `ffmpeg.dll` with `0x241` unless a kernel patch adds `AllowExtraDll` for `ffmpeg.dll`. Keeping Chromium's full sandbox intact (never passing `--no-sandbox`), real Chromium 159 end-to-end tests verify sandboxed browser-level CDP discovery, `Browser.close` graceful flush, cross-restart cookie persistence, and `isles run`, while page-level `navigate`/`observe`/`eval`/`screenshot` pipelines are verified offline against a loopback RFC 6455 WebSocket mock CDP server.
</details>

<div align="center">

---

<sub>[← Back to README](../README.en.md) · [简体中文](AUTOMATION.md) · <a href="#top">↑ Back to top</a></sub>

</div>
