# Contributing to Isles Browser

Thank you for your interest in contributing to Isles Browser!

## Fork & Pull Request Workflow

The `main` branch is protected and does not accept direct pushes. All changes must be contributed via **Fork + Pull Request**:

1. **Fork** `smallpeanutbaby/Isles-Browser` to your own GitHub account.
2. **Clone** your fork and create a descriptive feature branch (e.g. `feat/offline-checkup` or `fix/proxy-parser`):
   ```powershell
   git checkout -b feat/your-change
   ```
3. **Implement & verify** your changes locally using the pre-PR checks below.
4. **Push** the branch to your fork and open a **Pull Request** targeting `smallpeanutbaby/Isles-Browser:main`.
5. Wait for the required GitHub Actions check (`build-and-test`) to pass and for code owner review (`@smallpeanutbaby`) before merging.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned via `global.json`)
- Windows 10/11 x64 for desktop UI execution and DPAPI secret storage
- PowerShell 5.1+ and Git (for kernel patch verification scripts)

## Coding & Documentation Standards

Isles Browser enforces strict engineering checks at build time (`Directory.Build.props`, `.editorconfig`, `stylecop.json`):

1. **Zero Warnings (`TreatWarningsAsErrors=true`)**: All compiler, Roslyn analyzer (`AnalysisLevel=latest-recommended`), and StyleCop warnings fail the build.
2. **One Type Per File (`SA1402`, `SA1649`)**: Each `.cs` file contains a single top-level type matching the filename.
3. **Complete XML Documentation (`SA1600`, `SA1602`, `SA1611`, `SA1615`, `SA1618`)**: Every type, member (including `internal` and `private` methods/properties, excluding private fields), enum member, parameter, return value, and generic parameter must have clear XML doc comments.
4. **Architecture Separation**:
   - `IslesBrowser.Core`: Pure domain models, validation rules, and interfaces. Zero UI, filesystem, SQLite, or network dependencies.
   - `IslesBrowser.Infrastructure`: Concrete storage, DPAPI protection, kernel discovery, proxy relay, and OS integrations.
   - `IslesBrowser.Desktop`: Thin `AwAUI` + `AwA.Arc` presentation shell.

## Kernel Patch Rules

- **Never edit files inside `kernel/patches/fury/`**: Keep upstream Fury BSD-3 patches verbatim so future Chromium upgrades stay clean.
- **Put new kernel modifications in `kernel/patches/isles/`** and register them in `kernel/patches/series`.
- **Never re-enable `fury/0900-branding.patch`** or bundle `widevinecdm.dll` (`bundle_widevine_cdm` must stay `false`).
- **Never commit `alternate_cdm_storage_id_key`** into `.gn` files; `kernel/scripts/build.ps1` injects it dynamically.

## Pre-PR Verification

Run the following commands before opening a pull request:

```powershell
dotnet build IslesBrowser.sln --configuration Release
dotnet test IslesBrowser.sln --configuration Release --no-build
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1
```
