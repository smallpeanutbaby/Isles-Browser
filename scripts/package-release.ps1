# Package Isles Browser Windows release archives with compliance checks, per-archive manifest,
# SHA256SUMS.txt, and generated release notes.
# Usage (run from repository root):
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1 [-Version 0.2.0] [-Flavor all|aot|standard] [-OutputDir artifacts\release]
param(
  [string]$Version = "",
  [ValidateSet("win-x64")]
  [string]$Runtime = "win-x64",
  [ValidateSet("all", "aot", "standard")]
  [string]$Flavor = "all",
  [string]$OutputDir = "artifacts\release",
  [string]$RepoRoot = "",
  [string]$PrebuiltDesktopAotDir = "",
  [string]$PrebuiltCliAotDir = "",
  [string]$PrebuiltDesktopStdDir = "",
  [string]$PrebuiltCliStdDir = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$resolvedRoot = if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
  (Resolve-Path -LiteralPath (Split-Path $PSScriptRoot -Parent)).Path
} else {
  (Resolve-Path -LiteralPath $RepoRoot).Path
}

function Get-Sha256HexLower([string]$filePath) {
  $resolved = (Resolve-Path -LiteralPath $filePath).ProviderPath
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $stream = [System.IO.File]::OpenRead($resolved)
    try {
      return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "").ToLowerInvariant()
    } finally {
      $stream.Dispose()
    }
  } finally {
    $sha.Dispose()
  }
}

function Resolve-ReleaseVersion([string]$rawVersion, [string]$rootPath) {
  $candidate = $rawVersion
  if ([string]::IsNullOrWhiteSpace($candidate)) {
    $propsPath = Join-Path $rootPath "Directory.Build.props"
    if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) {
      throw "Directory.Build.props not found at '$propsPath' and -Version was not specified."
    }
    [xml]$propsXml = Get-Content -LiteralPath $propsPath -Raw -Encoding UTF8
    $verNode = $propsXml.SelectSingleNode("//Version")
    if ($null -eq $verNode -or [string]::IsNullOrWhiteSpace($verNode.InnerText)) {
      throw "Unable to read <Version> from '$propsPath'."
    }
    $candidate = $verNode.InnerText
  }

  $clean = $candidate.Trim()
  if ($clean.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
    $clean = $clean.Substring(1)
  }
  # Strictly enforce ASCII-only SemVer release subset: X.Y.Z or X.Y.Z-prerelease (no +build metadata in tag/zip names; [0-9] rejects full-width digits).
  if ($clean -notmatch '^(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*)?$') {
    throw "Invalid release version '$rawVersion' (expected ASCII SemVer release subset like 0.2.0 or v0.2.0-rc.1 without +build metadata)."
  }
  return $clean
}

function Get-GitCommitSha([string]$rootPath) {
  $prevPref = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $sha = (& git -C $rootPath rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace("$sha")) {
      return ("$sha").Trim()
    }
  } catch {}
  finally {
    $ErrorActionPreference = $prevPref
  }
  return "unknown"
}

function Copy-FilteredTree([string]$sourceDir, [string]$destDir) {
  if (-not (Test-Path -LiteralPath $sourceDir -PathType Container)) {
    throw "Source publish directory does not exist: $sourceDir"
  }
  New-Item -ItemType Directory -Force -Path $destDir | Out-Null
  $srcFull = (Resolve-Path -LiteralPath $sourceDir).Path.TrimEnd('\')
  foreach ($file in Get-ChildItem -LiteralPath $srcFull -File -Recurse) {
    if ($file.Extension -eq ".pdb") { continue }
    if ($file.Name -match '^(isles|IslesBrowser\.[^.]+)\.xml$') { continue }
    $rel = $file.FullName.Substring($srcFull.Length + 1)
    $target = Join-Path $destDir $rel
    $targetParent = Split-Path -Path $target -Parent
    if (-not (Test-Path -LiteralPath $targetParent -PathType Container)) {
      New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
    }
    Copy-Item -LiteralPath $file.FullName -Destination $target -Force
  }
}

function Copy-RepoReleaseDocs([string]$rootPath, [string]$stageDir) {
  $rootFiles = @("LICENSE", "NOTICE", "THIRD-PARTY-NOTICES.md", "README.md", "README.en.md")
  foreach ($rf in $rootFiles) {
    $src = Join-Path $rootPath $rf
    if (Test-Path -LiteralPath $src -PathType Leaf) {
      Copy-Item -LiteralPath $src -Destination (Join-Path $stageDir $rf) -Force
    }
  }
  $docsSrc = Join-Path $rootPath "docs"
  $docsDst = Join-Path $stageDir "docs"
  foreach ($relDoc in @(
    "AUTOMATION.md",
    "AUTOMATION.en.md",
    "ROADMAP.md",
    "ROADMAP.en.md",
    "openapi.yaml",
    "assets\hero-dark.svg",
    "assets\hero-light.svg",
    "screenshots\profiles-dark.png",
    "screenshots\profiles-light.png"
  )) {
    $src = Join-Path $docsSrc $relDoc
    if (Test-Path -LiteralPath $src -PathType Leaf) {
      $dst = Join-Path $docsDst $relDoc
      $dstParent = Split-Path -Path $dst -Parent
      if (-not (Test-Path -LiteralPath $dstParent -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $dstParent | Out-Null
      }
      Copy-Item -LiteralPath $src -Destination $dst -Force
    }
  }

  $sdkSrc = Join-Path $rootPath "sdk"
  $sdkDst = Join-Path $stageDir "sdk"
  foreach ($relSdk in @(
    "typescript\isles-client.mjs",
    "typescript\isles-client.d.ts",
    "typescript\package.json",
    "python\pyproject.toml",
    "python\isles_browser\__init__.py",
    "python\isles_browser\client.py"
  )) {
    $src = Join-Path $sdkSrc $relSdk
    if (Test-Path -LiteralPath $src -PathType Leaf) {
      $dst = Join-Path $sdkDst $relSdk
      $dstParent = Split-Path -Path $dst -Parent
      if (-not (Test-Path -LiteralPath $dstParent -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $dstParent | Out-Null
      }
      Copy-Item -LiteralPath $src -Destination $dst -Force
    }
  }

  $extSrc = Join-Path $rootPath "extensions\isles-agent-sidepanel"
  $extDst = Join-Path $stageDir "extensions\isles-agent-sidepanel"
  foreach ($relExt in @(
    "manifest.json",
    "background.js",
    "sidepanel.html",
    "sidepanel.css",
    "sidepanel.js"
  )) {
    $src = Join-Path $extSrc $relExt
    if (Test-Path -LiteralPath $src -PathType Leaf) {
      if (-not (Test-Path -LiteralPath $extDst -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $extDst | Out-Null
      }
      Copy-Item -LiteralPath $src -Destination (Join-Path $extDst $relExt) -Force
    }
  }
}

function Assert-ReleaseStageCompliant([string]$stageDir, [string]$flavorName) {
  $allFiles = @(Get-ChildItem -LiteralPath $stageDir -File -Recurse)
  if ($allFiles.Count -eq 0) {
    throw "Release staging directory '$stageDir' is empty."
  }

  foreach ($f in $allFiles) {
    if ($f.Name -like "*widevinecdm*") {
      throw "Compliance failure: forbidden proprietary binary '$($f.FullName)' found in release staging."
    }
    if ($f.Extension -eq ".pdb") {
      throw "Hygiene failure: debug symbol '$($f.FullName)' must not be bundled in release archive."
    }
    if ($f.Name -match '^(isles|IslesBrowser\.[^.]+)\.xml$') {
      throw "Hygiene failure: XML doc file '$($f.FullName)' must not be bundled in release archive."
    }
  }

  $required = @(
    "IslesBrowser.Desktop.exe",
    "isles.exe",
    "LICENSE",
    "NOTICE",
    "THIRD-PARTY-NOTICES.md",
    "automation\isles-runtime.mjs",
    "automation\runner.mjs",
    "automation\examples\check-fingerprint.mjs",
    "extensions\isles-agent-sidepanel\manifest.json",
    "extensions\isles-agent-sidepanel\background.js",
    "extensions\isles-agent-sidepanel\sidepanel.html",
    "extensions\isles-agent-sidepanel\sidepanel.css",
    "extensions\isles-agent-sidepanel\sidepanel.js",
    "docs\ROADMAP.md",
    "docs\ROADMAP.en.md",
    "docs\openapi.yaml",
    "sdk\typescript\isles-client.mjs",
    "sdk\typescript\isles-client.d.ts",
    "sdk\typescript\package.json",
    "sdk\python\pyproject.toml",
    "sdk\python\isles_browser\__init__.py",
    "sdk\python\isles_browser\client.py"
  )
  if ($flavorName -eq "aot") {
    $required += "e_sqlite3.dll"
  } elseif ($flavorName -eq "standard") {
    $required += @(
      "IslesBrowser.Desktop.dll",
      "IslesBrowser.Desktop.runtimeconfig.json",
      "IslesBrowser.Desktop.deps.json",
      "isles.dll",
      "isles.runtimeconfig.json",
      "isles.deps.json",
      "IslesBrowser.Core.dll",
      "IslesBrowser.Infrastructure.dll",
      "runtimes\win-x64\native\e_sqlite3.dll"
    )
  }

  foreach ($rel in $required) {
    $full = Join-Path $stageDir $rel
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
      throw "Release compliance failure ($flavorName): missing required file '$rel'."
    }
    if ((Get-Item -LiteralPath $full).Length -le 0) {
      throw "Release compliance failure ($flavorName): required file '$rel' is empty."
    }
  }

  $noticesPath = Join-Path $stageDir "THIRD-PARTY-NOTICES.md"
  $noticesText = [IO.File]::ReadAllText($noticesPath)
  if ($noticesText -notmatch 'UNICODE LICENSE V3' -or $noticesText -notmatch 'Copyright \(c\) 2026 AwAUI') {
    throw "Release compliance failure ($flavorName): THIRD-PARTY-NOTICES.md is missing required attribution text."
  }
}

function Write-ReleaseManifest([string]$stageDir, [string]$cleanVersion, [string]$runtimeId, [string]$flavorName, [string]$commitSha) {
  $stageFull = (Resolve-Path -LiteralPath $stageDir).Path.TrimEnd('\')
  $entries = @()
  $files = @(Get-ChildItem -LiteralPath $stageFull -File -Recurse | Sort-Object FullName)
  foreach ($f in $files) {
    $rel = $f.FullName.Substring($stageFull.Length + 1).Replace('\', '/')
    $entries += [ordered]@{
      path   = $rel
      bytes  = [long]$f.Length
      sha256 = Get-Sha256HexLower $f.FullName
    }
  }

  $manifest = [ordered]@{
    product    = "Isles Browser"
    version    = $cleanVersion
    runtime    = $runtimeId
    flavor     = $flavorName
    commit     = $commitSha
    builtAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
    fileCount  = $entries.Count
    files      = $entries
  }

  $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
  [IO.File]::WriteAllText(
    (Join-Path $stageDir "RELEASE-MANIFEST.json"),
    ($manifest | ConvertTo-Json -Depth 4),
    $utf8NoBom)
}

function Invoke-DotnetPublish([string]$projectPath, [string[]]$extraArgs, [string]$publishDir) {
  $global:LASTEXITCODE = 0
  & dotnet publish $projectPath @extraArgs -o $publishDir
  if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for '$projectPath' (exit code $LASTEXITCODE)."
  }
}

function Invoke-ExtractedCliSmokeTest([string]$zipPath, [string]$workRoot, [string]$flavorName) {
  $smokeDir = Join-Path $workRoot ("smoke-" + $flavorName)
  if (Test-Path -LiteralPath $smokeDir) { Remove-Item -LiteralPath $smokeDir -Recurse -Force }
  [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $smokeDir)
  $cliExe = Join-Path $smokeDir "isles.exe"
  $global:LASTEXITCODE = 0
  $output = & $cliExe --help 2>&1
  if ($LASTEXITCODE -ne 0) {
    throw "Extracted CLI smoke test failed ($flavorName, exit code $LASTEXITCODE): $($output -join "`n")"
  }
}

$cleanVersion = Resolve-ReleaseVersion $Version $resolvedRoot
$commitSha = Get-GitCommitSha $resolvedRoot
$resolvedOut = if ([IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $resolvedRoot $OutputDir }
New-Item -ItemType Directory -Force -Path $resolvedOut | Out-Null

$runId = [Guid]::NewGuid().ToString("N")
$workTemp = Join-Path ([IO.Path]::GetTempPath()) ("isles-release-" + $runId)
New-Item -ItemType Directory -Force -Path $workTemp | Out-Null

# Stage the entire release batch on the same volume as OutputDir before swapping any final file,
# and keep a rollback backup directory so even a mid-commit lock failure restores the entire previous batch cleanly.
$batchStage = Join-Path $resolvedOut (".staging-" + $runId)
$rollbackDir = Join-Path $resolvedOut (".rollback-" + $runId)
New-Item -ItemType Directory -Force -Path $batchStage | Out-Null

$producedAssets = @()
$createdAotLocks = New-Object System.Collections.Generic.List[string]
$preserveRollbackDir = $false
$needStandardRestore = ($Flavor -in @("all", "standard")) -and ([string]::IsNullOrWhiteSpace($PrebuiltDesktopStdDir) -or [string]::IsNullOrWhiteSpace($PrebuiltCliStdDir))

try {
  if ($needStandardRestore) {
    $global:LASTEXITCODE = 0
    & dotnet restore (Join-Path $resolvedRoot "IslesBrowser.sln") --locked-mode
    if ($LASTEXITCODE -ne 0) {
      throw "dotnet restore --locked-mode failed (exit code $LASTEXITCODE)."
    }
  }

  $desktopCsproj = Join-Path $resolvedRoot "src\IslesBrowser.Desktop\IslesBrowser.Desktop.csproj"
  $cliCsproj = Join-Path $resolvedRoot "src\IslesBrowser.Cli\IslesBrowser.Cli.csproj"

  # Run framework-dependent (--no-restore against locked RID-less assets) BEFORE NativeAOT (-r win-x64),
  # so the RID-specific AOT restore never invalidates the RID-less project.assets.json.
  if ($Flavor -in @("all", "standard")) {
    $desktopStdSrc = $PrebuiltDesktopStdDir
    if ([string]::IsNullOrWhiteSpace($desktopStdSrc)) {
      $desktopStdSrc = Join-Path $workTemp "pub-desktop-std"
      Invoke-DotnetPublish $desktopCsproj @("-c", "Release", "--no-restore", "-p:Version=$cleanVersion") $desktopStdSrc
    }

    $cliStdSrc = $PrebuiltCliStdDir
    if ([string]::IsNullOrWhiteSpace($cliStdSrc)) {
      $cliStdSrc = Join-Path $workTemp "pub-cli-std"
      Invoke-DotnetPublish $cliCsproj @("-c", "Release", "--no-restore", "-p:Version=$cleanVersion") $cliStdSrc
    }

    $stageStd = Join-Path $workTemp "stage-std"
    Copy-FilteredTree $desktopStdSrc $stageStd
    Copy-FilteredTree $cliStdSrc $stageStd
    Copy-RepoReleaseDocs $resolvedRoot $stageStd
    Assert-ReleaseStageCompliant $stageStd "standard"
    Write-ReleaseManifest $stageStd $cleanVersion $Runtime "framework-dependent" $commitSha

    $zipName = "IslesBrowser-$cleanVersion-$Runtime-framework-dependent.zip"
    $zipStagedPath = Join-Path $batchStage $zipName
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageStd, $zipStagedPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    if ([string]::IsNullOrWhiteSpace($PrebuiltDesktopStdDir) -and [string]::IsNullOrWhiteSpace($PrebuiltCliStdDir)) {
      Invoke-ExtractedCliSmokeTest $zipStagedPath $workTemp "standard"
    }

    $producedAssets += [pscustomobject]@{
      Name       = $zipName
      Flavor     = "Framework-dependent (requires .NET 10 Desktop/Runtime)"
      StagedPath = $zipStagedPath
      FinalPath  = Join-Path $resolvedOut $zipName
      Bytes      = (Get-Item -LiteralPath $zipStagedPath).Length
      Sha256     = Get-Sha256HexLower $zipStagedPath
    }
  }

  if ($Flavor -in @("all", "aot")) {
    $aotLockRel = "obj\aot-$runId.lock.json"
    $willRunAotPublish = [string]::IsNullOrWhiteSpace($PrebuiltDesktopAotDir) -or [string]::IsNullOrWhiteSpace($PrebuiltCliAotDir)
    if ($willRunAotPublish) {
      foreach ($proj in @("src\IslesBrowser.Core", "src\IslesBrowser.Infrastructure", "src\IslesBrowser.Desktop", "src\IslesBrowser.Cli")) {
        $createdAotLocks.Add((Join-Path (Join-Path $resolvedRoot $proj) $aotLockRel))
      }
    }

    $desktopAotSrc = $PrebuiltDesktopAotDir
    if ([string]::IsNullOrWhiteSpace($desktopAotSrc)) {
      $desktopAotSrc = Join-Path $workTemp "pub-desktop-aot"
      Invoke-DotnetPublish $desktopCsproj @("-c", "Release", "-r", $Runtime, "-p:NativeAot=true", "-p:Version=$cleanVersion", "-p:NuGetLockFilePath=$aotLockRel") $desktopAotSrc
    }

    $cliAotSrc = $PrebuiltCliAotDir
    if ([string]::IsNullOrWhiteSpace($cliAotSrc)) {
      $cliAotSrc = Join-Path $workTemp "pub-cli-aot"
      Invoke-DotnetPublish $cliCsproj @("-c", "Release", "-r", $Runtime, "-p:NativeAot=true", "-p:Version=$cleanVersion", "-p:NuGetLockFilePath=$aotLockRel") $cliAotSrc
    }

    $stageAot = Join-Path $workTemp "stage-aot"
    Copy-FilteredTree $desktopAotSrc $stageAot
    Copy-FilteredTree $cliAotSrc $stageAot
    Copy-RepoReleaseDocs $resolvedRoot $stageAot
    Assert-ReleaseStageCompliant $stageAot "aot"
    Write-ReleaseManifest $stageAot $cleanVersion $Runtime "portable-nativeaot" $commitSha

    $zipName = "IslesBrowser-$cleanVersion-$Runtime-portable.zip"
    $zipStagedPath = Join-Path $batchStage $zipName
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageAot, $zipStagedPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    if ([string]::IsNullOrWhiteSpace($PrebuiltDesktopAotDir) -and [string]::IsNullOrWhiteSpace($PrebuiltCliAotDir)) {
      Invoke-ExtractedCliSmokeTest $zipStagedPath $workTemp "aot"
    }

    $producedAssets += [pscustomobject]@{
      Name       = $zipName
      Flavor     = "Portable NativeAOT (no .NET runtime required)"
      StagedPath = $zipStagedPath
      FinalPath  = Join-Path $resolvedOut $zipName
      Bytes      = (Get-Item -LiteralPath $zipStagedPath).Length
      Sha256     = Get-Sha256HexLower $zipStagedPath
    }
  }

  $sortedAssets = @($producedAssets | Sort-Object Name)
  $utf8NoBom = New-Object System.Text.UTF8Encoding($false)

  # Write standard sha256sum-compatible SHA256SUMS.txt into staging and verify exact file set + hashes before committing to OutputDir.
  $checksumLines = @($sortedAssets | ForEach-Object { "$($_.Sha256)  $($_.Name)" })
  $stagedSumsPath = Join-Path $batchStage "SHA256SUMS.txt"
  [IO.File]::WriteAllText($stagedSumsPath, (($checksumLines -join "`n") + "`n"), $utf8NoBom)

  $stagedZips = @(Get-ChildItem -LiteralPath $batchStage -Filter "*.zip" -File | Select-Object -ExpandProperty Name | Sort-Object)
  $listedZips = @($checksumLines | ForEach-Object { ($_ -split '  ', 2)[1] } | Sort-Object)
  if (($stagedZips -join '|') -ne ($listedZips -join '|')) {
    throw "SHA256SUMS entry set mismatch: staged=[$($stagedZips -join ', ')] listed=[$($listedZips -join ', ')]."
  }

  foreach ($line in $checksumLines) {
    $parts = $line -split '  ', 2
    $actual = Get-Sha256HexLower (Join-Path $batchStage $parts[1])
    if ($actual -ne $parts[0]) {
      throw "SHA256SUMS self-verification mismatch for '$($parts[1])'."
    }
  }

  # Generate release notes markdown for GitHub Releases inside staging.
  $tableRows = @($sortedAssets | ForEach-Object {
    $mb = [math]::Round($_.Bytes / 1MB, 2).ToString("0.00", [System.Globalization.CultureInfo]::InvariantCulture)
    "| ``$($_.Name)`` | $($_.Flavor) | $mb MB | ``$($_.Sha256)`` |"
  })

  $recommendedArchive = ($sortedAssets | Where-Object { $_.Name -like "*-portable.zip" } | Select-Object -First 1)
  if ($null -eq $recommendedArchive) { $recommendedArchive = $sortedAssets[0] }

  $notesLines = @(
    "## Isles Browser v$cleanVersion",
    "",
    "- **Commit**: ``$commitSha``",
    "- **Target Platform**: Windows x64 (``$Runtime``)",
    "- **Compliance**: MIT client + full ``LICENSE``, ``NOTICE``, and ``THIRD-PARTY-NOTICES.md`` bundled in every archive; zero Widevine CDM binaries included.",
    "",
    "### Release Artifacts & SHA-256 Checksums",
    "",
    "| Archive | Type | Size | SHA-256 |",
    "|---|---|---|---|"
  ) + $tableRows + @(
    "",
    "Verify checksums with ``sha256sum -c SHA256SUMS.txt`` (or PowerShell ``Get-FileHash``).",
    "",
    "### Quick Start",
    "",
    "1. Download ``$($recommendedArchive.Name)`` — $($recommendedArchive.Flavor) — and extract it.",
    "2. Build or place your Isles Chromium 159 kernel under ``kernel/`` next to ``IslesBrowser.Desktop.exe`` (or configure the kernel path in Settings / ``ISLES_KERNEL_PATH``).",
    "3. Run ``IslesBrowser.Desktop.exe`` for the desktop UI, or ``isles.exe --help`` / ``isles.exe serve`` / ``isles.exe mcp`` for local CDP, CLI, HTTP API, and MCP automation (see ``docs/AUTOMATION.md``, ``docs/openapi.yaml``, and ``sdk/``)."
  )
  $stagedNotesPath = Join-Path $batchStage "release-notes.md"
  [IO.File]::WriteAllText($stagedNotesPath, (($notesLines -join "`n") + "`n"), $utf8NoBom)

  # Commit the entire verified batch to OutputDir on the same volume with transactional rollback
  # so a mid-commit destination lock failure restores every previously replaced file cleanly.
  $batchMoves = New-Object System.Collections.Generic.List[object]
  foreach ($asset in $sortedAssets) {
    $batchMoves.Add([pscustomobject]@{
      Name       = $asset.Name
      StagedPath = $asset.StagedPath
      FinalPath  = $asset.FinalPath
    })
  }
  $batchMoves.Add([pscustomobject]@{
    Name       = "SHA256SUMS.txt"
    StagedPath = $stagedSumsPath
    FinalPath  = Join-Path $resolvedOut "SHA256SUMS.txt"
  })
  $batchMoves.Add([pscustomobject]@{
    Name       = "release-notes.md"
    StagedPath = $stagedNotesPath
    FinalPath  = Join-Path $resolvedOut "release-notes.md"
  })

  New-Item -ItemType Directory -Force -Path $rollbackDir | Out-Null
  $committedRecords = New-Object System.Collections.Generic.List[object]
  try {
    foreach ($move in $batchMoves) {
      $backupPath = Join-Path $rollbackDir $move.Name
      $existedBefore = Test-Path -LiteralPath $move.FinalPath -PathType Leaf
      if ($existedBefore) {
        Move-Item -LiteralPath $move.FinalPath -Destination $backupPath -Force
      }
      $record = [pscustomobject]@{
        FinalPath     = $move.FinalPath
        BackupPath    = $backupPath
        ExistedBefore = $existedBefore
        MovedNew      = $false
      }
      $committedRecords.Add($record)
      Move-Item -LiteralPath $move.StagedPath -Destination $move.FinalPath -Force
      $record.MovedNew = $true
    }
  } catch {
    $originalError = $_
    $rollbackErrors = New-Object System.Collections.Generic.List[string]
    for ($i = $committedRecords.Count - 1; $i -ge 0; $i--) {
      $rec = $committedRecords[$i]
      if ($rec.MovedNew -and (Test-Path -LiteralPath $rec.FinalPath -PathType Leaf)) {
        try {
          Remove-Item -LiteralPath $rec.FinalPath -Force -ErrorAction Stop
        } catch {
          $rollbackErrors.Add("Failed to remove partial file '$($rec.FinalPath)': $($_.Exception.Message)")
        }
      }
      if ($rec.ExistedBefore -and (Test-Path -LiteralPath $rec.BackupPath -PathType Leaf)) {
        try {
          Move-Item -LiteralPath $rec.BackupPath -Destination $rec.FinalPath -Force -ErrorAction Stop
        } catch {
          $rollbackErrors.Add("Failed to restore backup '$($rec.BackupPath)' to '$($rec.FinalPath)': $($_.Exception.Message)")
        }
      }
    }
    if ($rollbackErrors.Count -gt 0) {
      $preserveRollbackDir = $true
      throw "Release commit failed ($($originalError.Exception.Message)) AND rollback was incomplete. Backup preserved at '$rollbackDir'. Details: $($rollbackErrors -join '; ')"
    }
    throw
  }

  Write-Host "Packaged $($sortedAssets.Count) release archive(s) for v$cleanVersion into '$resolvedOut':"
  foreach ($asset in $sortedAssets) {
    Write-Host ("  {0}  ({1:N2} MB)  {2}" -f $asset.Name, ($asset.Bytes / 1MB), $asset.Sha256)
  }
} finally {
  if ((-not $preserveRollbackDir) -and (Test-Path -LiteralPath $rollbackDir)) {
    Remove-Item -LiteralPath $rollbackDir -Recurse -Force -ErrorAction SilentlyContinue
  }
  if (Test-Path -LiteralPath $batchStage) {
    Remove-Item -LiteralPath $batchStage -Recurse -Force -ErrorAction SilentlyContinue
  }
  if (Test-Path -LiteralPath $workTemp) {
    Remove-Item -LiteralPath $workTemp -Recurse -Force -ErrorAction SilentlyContinue
  }
  foreach ($aotLock in $createdAotLocks) {
    if (Test-Path -LiteralPath $aotLock) { Remove-Item -LiteralPath $aotLock -Force -ErrorAction SilentlyContinue }
  }
}
