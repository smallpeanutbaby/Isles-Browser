# Copy runtime files from a compiled Chromium output directory into kernel\current\.
# Requires ffmpeg.dll (both GN profiles enable is_component_ffmpeg = true) and never copies Widevine CDM binaries.
# Validates every required runtime file and kernel.json (object root, string version, exact match with chrome.exe)
# before rotating current/previous (both sync and -Rollback).
# Usage:
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -Rollback
param(
  [string]$From = "D:\chromium\src\out\windows-x64-oss",
  [ValidateSet("oss", "full", "unknown")]
  [string]$CodecProfile = "unknown",
  [switch]$Rollback,
  [string]$KernelRoot = ""
)

$ErrorActionPreference = "Stop"
$kernelRoot = if ([string]::IsNullOrWhiteSpace($KernelRoot)) { Split-Path $PSScriptRoot -Parent } else { $KernelRoot }
$current = Join-Path $kernelRoot "current"
$previous = Join-Path $kernelRoot "previous"

function Get-RequiredKernelFiles([string]$version) {
  return @(
    "chrome.exe", "chrome.dll", "chrome_elf.dll", "ffmpeg.dll", "$version.manifest",
    "resources.pak", "chrome_100_percent.pak", "chrome_200_percent.pak",
    "icudtl.dat", "v8_context_snapshot.bin"
  )
}

function Assert-KernelDirectoryValid([string]$dir, [string]$label) {
  $exePath = Join-Path $dir "chrome.exe"
  if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "$label is missing chrome.exe ($dir)."
  }

  $ver = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
  if ([string]::IsNullOrWhiteSpace($ver)) {
    throw "$label has unreadable FileVersion on chrome.exe ($exePath)."
  }
  $ver = $ver.Trim()

  $manifestPath = Join-Path $dir "kernel.json"
  if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or (Get-Item -LiteralPath $manifestPath).Length -le 0) {
    throw "$label is missing or has an empty kernel.json ($manifestPath)."
  }

  $rawJson = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
  if ($rawJson.TrimStart() -notmatch '^\{') {
    throw "$label kernel.json root must be a JSON object ($manifestPath)."
  }

  try {
    $parsed = $rawJson | ConvertFrom-Json
  } catch {
    throw "$label has an invalid kernel.json ($manifestPath): $($_.Exception.Message)"
  }

  if ($null -eq $parsed -or ($parsed -is [System.Array]) -or ($parsed -isnot [System.Management.Automation.PSCustomObject])) {
    throw "$label kernel.json root must be a single JSON object ($manifestPath)."
  }

  $verProp = $parsed.PSObject.Properties["version"]
  if ($null -eq $verProp -or ($verProp.Value -isnot [string]) -or [string]::IsNullOrWhiteSpace($verProp.Value)) {
    throw "$label kernel.json 'version' must be a non-empty string ($manifestPath)."
  }

  $manifestVer = $verProp.Value.Trim()
  if ($manifestVer -cne $ver) {
    throw "$label kernel.json version '$manifestVer' does not match chrome.exe FileVersion '$ver'."
  }

  $requiredFiles = Get-RequiredKernelFiles $ver
  $problems = @()
  foreach ($req in $requiredFiles) {
    $p = Join-Path $dir $req
    if (-not (Test-Path -LiteralPath $p -PathType Leaf) -or (Get-Item -LiteralPath $p).Length -le 0) {
      $problems += $req
    }
  }
  if ($problems.Count -gt 0) {
    throw "$label validation failed; missing or empty required files: $($problems -join ', ')"
  }

  return $ver
}

function Get-KernelVersion([string]$dir) {
  $info = Join-Path $dir "kernel.json"
  if (Test-Path -LiteralPath $info) {
    try {
      $parsed = Get-Content -LiteralPath $info -Raw -Encoding UTF8 | ConvertFrom-Json
      if ($parsed -is [System.Management.Automation.PSCustomObject] -and $parsed.version -is [string] -and -not [string]::IsNullOrWhiteSpace($parsed.version)) {
        return $parsed.version.Trim()
      }
    } catch {}
  }
  return "(none)"
}

if ($Rollback) {
  Assert-KernelDirectoryValid $previous "Rollback target kernel\previous" | Out-Null
  $swap = Join-Path $kernelRoot "swap"
  if (Test-Path -LiteralPath $swap) { Remove-Item -LiteralPath $swap -Recurse -Force }
  if (Test-Path -LiteralPath $current) { Rename-Item -LiteralPath $current -NewName "swap" }
  Rename-Item -LiteralPath $previous -NewName "current"
  if (Test-Path -LiteralPath $swap) { Rename-Item -LiteralPath $swap -NewName "previous" }
  Write-Host "Rolled back kernel to $(Get-KernelVersion $current)."
  return
}

$exe = Join-Path $From "chrome.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "Not found: $exe (build the kernel first with kernel\scripts\build.ps1)" }
$version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
if ([string]::IsNullOrWhiteSpace($version)) { throw "Unable to read FileVersion from $exe" }
$version = $version.Trim()

if ($CodecProfile -eq "unknown") {
  $gnPath = Join-Path $From "args.gn"
  if (Test-Path -LiteralPath $gnPath) {
    $gn = Get-Content -LiteralPath $gnPath -Raw
    if ($gn -match '(?m)^\s*proprietary_codecs\s*=\s*true\b') { $CodecProfile = "full" }
    elseif ($gn -match '(?m)^\s*proprietary_codecs\s*=\s*false\b') { $CodecProfile = "oss" }
  }
}

$required = Get-RequiredKernelFiles $version
$optional = @(
  "chrome_proxy.exe", "chrome_pwa_launcher.exe", "chrome_wer.dll", "notification_helper.exe", "eventlog_provider.dll",
  "chrome_child.dll", "chrome_renderer.dll", "optimization_guide_internal.dll", "libLiteRtWebGpuAccelerator.dll",
  "d3dcompiler_47.dll", "dxcompiler.dll", "dxil.dll", "libEGL.dll", "libGLESv2.dll",
  "vk_swiftshader.dll", "vk_swiftshader_icd.json", "vulkan-1.dll",
  "snapshot_blob.bin", "headless_command_resources.pak"
)
$folders = @(
  @{ Name = "locales"; Filter = "*.pak" },
  @{ Name = "Extensions"; Filter = "*" },
  @{ Name = "MEIPreload"; Filter = "*" },
  @{ Name = "IwaKeyDistribution"; Filter = "*" }
)

$missing = $required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $From $_)) }
if ($missing) { throw "Build output is missing required files: $($missing -join ', ')" }

$staging = Join-Path $kernelRoot "current.new"
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Path $staging | Out-Null

foreach ($name in $required + $optional) {
  $source = Join-Path $From $name
  if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $staging }
}
foreach ($folder in $folders) {
  $source = Join-Path $From $folder.Name
  if (Test-Path -LiteralPath $source) {
    $dest = Join-Path $staging $folder.Name
    New-Item -ItemType Directory -Path $dest | Out-Null
    Get-ChildItem -LiteralPath $source -File -Filter $folder.Filter | Copy-Item -Destination $dest
  }
}

$files = Get-ChildItem -LiteralPath $staging -File -Recurse
$bytes = ($files | Measure-Object Length -Sum).Sum
$info = [ordered]@{
  version      = $version
  codecProfile = $CodecProfile
  source       = (Resolve-Path -LiteralPath $From).Path
  syncedAt     = (Get-Date).ToString("o")
  files        = $files.Count
  bytes        = $bytes
}
[IO.File]::WriteAllText((Join-Path $staging "kernel.json"), ($info | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))

try {
  Assert-KernelDirectoryValid $staging "Staging directory kernel\current.new" | Out-Null
} catch {
  Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
  throw
}

$old = Get-KernelVersion $current
if (Test-Path -LiteralPath $previous) { Remove-Item -LiteralPath $previous -Recurse -Force }
if (Test-Path -LiteralPath $current) { Rename-Item -LiteralPath $current -NewName "previous" }
Rename-Item -LiteralPath $staging -NewName "current"

Write-Host ("Synced kernel {0} ({1}): {2} files, {3:N0} MB -> kernel\current" -f $version, $CodecProfile, $files.Count, ($bytes / 1MB))
if ($old -ne "(none)") { Write-Host "Previous version $old kept in kernel\previous." }
