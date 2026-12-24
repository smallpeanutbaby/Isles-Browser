<a id="top"></a>

<div align="center">

# Contributing to Isles Browser

**Engineering Standards, PR Workflow & Kernel Patch Rules**

<p>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-18181B?style=flat-square" alt="MIT License" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Warnings-TreatAsErrors-16A34A?style=flat-square&logo=checkmarx&logoColor=white" alt="Zero Warnings" />
  <img src="https://img.shields.io/badge/NativeAOT-Compatible-0F766E?style=flat-square" alt="NativeAOT" />
</p>

[← Back to README](README.en.md) · [简体中文主页](README.md) · [Security Policy](SECURITY.md)

</div>

---

Thank you for your interest in contributing to Isles Browser!

## Fork & Pull Request Workflow

```mermaid
flowchart LR
    FORK["1. Fork Repo"] --> BRANCH["2. Feature Branch"]
    BRANCH --> VERIFY["3. Local Pre-PR Checks<br/>(restore · format · build · test · keys)"]
    VERIFY --> PR["4. Open PR → main"]
    PR --> CI["5. CI build-and-test +<br/>Code Owner Review"]
```

Repository maintainers (admins) may push directly to `main` after local verification. All external community contributions must go through **Fork + Pull Request**:

1. **Fork** `smallpeanutbaby/Isles-Browser` to your own GitHub account.
2. **Clone** your fork and create a descriptive feature branch (e.g. `feat/offline-checkup` or `fix/proxy-parser`):
   ```powershell
   git checkout -b feat/your-change
   ```
3. **Implement & verify** your changes locally using the pre-PR checks below.
4. **Push** the branch to your fork and open a **Pull Request** targeting `smallpeanutbaby/Isles-Browser:main`.
5. Wait for the required GitHub Actions check (`build-and-test`) to pass and for code owner review (`@smallpeanutbaby`) before merging.

---

## Prerequisites

| Requirement | Details |
|---|---|
| **.NET SDK** | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned via [global.json](global.json)) |
| **OS** | Windows 10/11 x64 for full Desktop UI and DPAPI; `Core`, `Infrastructure`, and `Cli` (HTTP API, MCP, POSIX pipes & AES-256-GCM secret store) also build and pass CI on Linux & macOS |
| **Shell & VCS** | PowerShell 5.1+ and Git (for kernel patch & release packaging scripts on Windows) |
| **Node.js & Python** | **Node.js ≥ 22** (required for running the full test suite including `CdpClientAndRunnerIntegrationTests`, TypeScript SDK smoke tests, and `node --check` CI gates); **Python ≥ 3.10** (optional locally, checked in CI via `py_compile` for `sdk/python/`) |

---

## Architecture Boundaries

| Project / Directory | Responsibility | Dependency Rules |
|---|---|---|
| `src/IslesBrowser.Core` | Pure domain models, validation rules, automation contracts, and interfaces | Zero UI, filesystem, SQLite, or network dependencies (`IsAotCompatible=true`) |
| `src/IslesBrowser.Infrastructure` | Storage, DPAPI protection, cross-process file leases, kernel discovery, proxy relay, CDP/HTTP automation runtime, rolling logs, OS integrations | Implements `Core` abstractions (`IsAotCompatible=true`) |
| `src/IslesBrowser.Desktop` | Thin `AwAUI` + `AwA.Arc` presentation shell (`Views/*` + `WorkspaceController`) | `WorkspaceController` depends on `Core` only; only `AppServices` wires `Infrastructure` |
| `src/IslesBrowser.Cli`, `automation/` & `sdk/` | Headless CLI (`isles`), loopback HTTP API daemon (`serve`), stdio MCP server (`mcp`, 20 tools), Node.js runner (`automation/runner.mjs`), OpenAPI 3.1 (`docs/openapi.yaml`), and zero-dependency TypeScript & Python SDKs (`sdk/`) | `IsAotCompatible=true` on `Cli`; zero runtime dependencies in `automation/` and `sdk/` |

---

## Coding & Documentation Standards

Isles Browser enforces strict engineering checks at build time ([Directory.Build.props](Directory.Build.props), [.editorconfig](.editorconfig), [stylecop.json](stylecop.json)):

1. **Zero Warnings (`TreatWarningsAsErrors=true`)**: All compiler, Roslyn analyzer (`AnalysisLevel=latest-recommended`), and StyleCop warnings fail the build.
2. **One Type Per File (`SA1402`, `SA1649`)**: Each `.cs` file contains a single top-level type matching the filename.
3. **Complete XML Documentation (`SA1600`, `SA1602`, `SA1611`, `SA1615`, `SA1618`)**: Every type, member (including `internal` and `private` methods/properties, excluding private fields), enum member, parameter, return value, and generic parameter must have clear XML doc comments.
4. **NativeAOT, Logging & Lockfile Hygiene**:
   - Use `[LoggerMessage]` source-generated logging methods (`CA1848`/`CA1873`); never log proxy passwords, bearer tokens, or browsed target hostnames.
   - Use source-generated `JsonSerializerContext` for all JSON serialization (`IsAotCompatible=true` on `Core`, `Infrastructure`, and `Cli`).
   - Keep `packages.lock.json` updated across all 5 projects when NuGet package versions change so CI `--locked-mode` restore stays green.

---

## Kernel Patch Rules

> [!WARNING]
> - **Never edit files inside `kernel/patches/fury/`**: Keep upstream Fury BSD-3 patches verbatim so future Chromium upgrades stay clean.
> - **Put new kernel modifications in `kernel/patches/isles/`** and register them in `kernel/patches/series`.
> - **Never re-enable `fury/0900-branding.patch`** or bundle `widevinecdm.dll` (`bundle_widevine_cdm` must stay `false`).
> - **Never commit `alternate_cdm_storage_id_key`** into `.gn` files; `kernel/scripts/build.ps1` injects it dynamically.

---

## Pre-PR Verification

Run the following core verification subset locally before opening a pull request (CI in [.github/workflows/ci.yml](.github/workflows/ci.yml) additionally runs Desktop + CLI standard and `win-x64` NativeAOT publishes, PowerShell script AST syntax, `node --check` on `automation/` & `sdk/typescript/isles-client.mjs`, `python -m py_compile` on `sdk/python/`, and cross-platform `ubuntu-latest` / `macos-15-intel` builds & tests):

```powershell
dotnet restore IslesBrowser.sln --locked-mode
dotnet format IslesBrowser.sln --verify-no-changes --no-restore
dotnet build IslesBrowser.sln --configuration Release --no-restore
dotnet test IslesBrowser.sln --configuration Release --no-build
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1
```

<div align="center">

---

<sub>[← Back to README](README.en.md) · [简体中文主页](README.md) · <a href="#top">↑ Back to top</a></sub>

</div>
