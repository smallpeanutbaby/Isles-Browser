# Copy runtime files from a compiled Chromium output directory into kernel\current\.
# Requires ffmpeg.dll (both GN profiles enable is_component_ffmpeg = true) and never copies Widevine CDM binaries.
# Validates every required runtime file and kernel.json before swapping directories, and uses rollback-compensated
# directory rotation under a named mutex so a locked chrome.exe never destroys kernel\previous.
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
$resolvedRoot = (Resolve-Path -LiteralPath $kernelRoot).Path
$current = Join-Path $resolvedRoot "current"
$previous = Join-Path $resolvedRoot "previous"

function Get-RequiredKernelFiles([string]$version) {
  return @(
    "chrome.exe", "chrome.dll", "chrome_elf.dll", "ffmpeg.dll", "$version.manifest",
    "resources.pak", "chrome_100_percent.pak", "chrome_200_percent.pak",
    "icudtl.dat", "v8_context_snapshot.bin"
  )
}

function Assert-NoForbiddenComponents([string]$dir, [string]$label) {
  $forbidden = @(Get-ChildItem -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue |
                 Where-Object { $_.Name -match 'widevine' } |
                 ForEach-Object { $_.FullName.Substring($dir.Length).TrimStart('\', '/') })
  if ($forbidden.Count -gt 0) {
    throw "$label contains forbidden Widevine component(s): $($forbidden -join ', ')"
  }
}

function Assert-ResourcesPakNotSampleCredits([string]$pakPath, [string]$label) {
  if (-not (Test-Path -LiteralPath $pakPath -PathType Leaf)) { return }
  $item = Get-Item -LiteralPath $pakPath
  if ($item.Length -lt 1024) { return }

  $bytes = [IO.File]::ReadAllBytes($pakPath)
  $ver = [BitConverter]::ToUInt32($bytes, 0)
  if ($ver -ne 5) { return }

  $resCount = [BitConverter]::ToUInt16($bytes, 8)
  $tableEnd = 12 + (($resCount + 1) * 6)
  if ($tableEnd -gt $bytes.Length) { return }

  $sampleMarker = [Text.Encoding]::ASCII.GetBytes("This is sample credits page.")
  for ($i = 0; $i -lt $resCount; $i++) {
    $pos = 12 + ($i * 6)
    $id = [BitConverter]::ToUInt16($bytes, $pos)
    $off = [BitConverter]::ToUInt32($bytes, $pos + 2)
    $nextOff = [BitConverter]::ToUInt32($bytes, $pos + 8)
    if ($nextOff -le $off -or $nextOff -gt $bytes.Length) { continue }
    $len = [int]($nextOff - $off)

    # Check raw uncompressed sample_credits.html
    if ($len -ge $sampleMarker.Length -and $len -lt 4096) {
      $text = [Text.Encoding]::UTF8.GetString($bytes, [int]$off, $len)
      if ($text.Contains("This is sample credits page.")) {
        throw "$label resources.pak contains Chromium's placeholder sample credits page (entry $id). Set generate_about_credits = true in args.gn and rebuild."
      }
    }

    # Chromium 159 embeds IDR_ABOUT_UI_CREDITS_HTML (39071) with 0x1E 0x9B + 6-byte LE uncompressed size (401 bytes for sample vs >1 MB for real credits).
    if ($id -eq 39071 -and $len -ge 8 -and $bytes[$off] -eq 0x1E -and $bytes[$off + 1] -eq 0x9B) {
      $uncompressedSize = [uint64]0
      for ($bIdx = 0; $bIdx -lt 6; $bIdx++) {
        $uncompressedSize = $uncompressedSize -bor ([uint64]$bytes[$off + 2 + $bIdx] -shl (8 * $bIdx))
      }
      if ($uncompressedSize -lt 10000) {
        throw "$label resources.pak entry $id (chrome://credits) is only $uncompressedSize bytes uncompressed (placeholder sample credits page). Set generate_about_credits = true in args.gn and rebuild."
      }
    }
  }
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

  Assert-NoForbiddenComponents $dir $label
  Assert-ResourcesPakNotSampleCredits (Join-Path $dir "resources.pak") $label

  return $ver
}

function Get-KernelVersion([string]$dir) {
  $info = Join-Path $dir "kernel.json"
  if (Test-Path -LiteralPath $info -PathType Leaf) {
    try {
      $parsed = Get-Content -LiteralPath $info -Raw -Encoding UTF8 | ConvertFrom-Json
      if ($parsed -is [System.Management.Automation.PSCustomObject] -and $parsed.version -is [string] -and -not [string]::IsNullOrWhiteSpace($parsed.version)) {
        return $parsed.version.Trim()
      }
    } catch {}
  }
  return "(none)"
}

function New-SyncMutex([string]$rootPath) {
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($rootPath.ToLowerInvariant()))
    $tag = ([BitConverter]::ToString($bytes).Replace("-", "")).Substring(0, 16)
  } finally {
    $sha.Dispose()
  }
  return New-Object System.Threading.Mutex($false, "Local\IslesKernelSync-$tag")
}

function Repair-InterruptedRotation([string]$rootPath, [switch]$RollbackMode) {
  $cur = Join-Path $rootPath "current"
  $prev = Join-Path $rootPath "previous"
  $prevOld = Join-Path $rootPath "previous.old"
  $swp = Join-Path $rootPath "swap"

  # 1. 恢复中断的 -Rollback 轮转状态（swap 存在）
  if (Test-Path -LiteralPath $swp) {
    $hasCur = Test-Path -LiteralPath $cur
    $hasPrev = Test-Path -LiteralPath $prev
    if (-not $hasCur) {
      Rename-Item -LiteralPath $swp -NewName "current"
    } elseif (-not $hasPrev) {
      Rename-Item -LiteralPath $swp -NewName "previous"
    } else {
      throw "Anomalous kernel directory state under '$rootPath': current, previous, and swap all exist. Inspect and resolve manually before syncing."
    }
  }

  # 2. 恢复中断的 sync 轮转状态（previous.old 存在），绝不盲删最后一个有效回滚点。
  if (Test-Path -LiteralPath $prevOld) {
    $hasCur = Test-Path -LiteralPath $cur
    $hasPrev = Test-Path -LiteralPath $prev
    if (-not $hasCur -and $hasPrev) {
      Rename-Item -LiteralPath $prev -NewName "current"
      Rename-Item -LiteralPath $prevOld -NewName "previous"
    } elseif (-not $hasPrev) {
      Rename-Item -LiteralPath $prevOld -NewName "previous"
    } elseif ($hasCur -and $hasPrev) {
      # 仅当 current 与 previous 均已通过完整校验时，previous.old 才确认为切换完成后遗留的旧目录。
      try {
        Assert-KernelDirectoryValid $cur "Existing kernel\current" | Out-Null
        Assert-KernelDirectoryValid $prev "Existing kernel\previous" | Out-Null
      } catch {
        throw "Anomalous interrupted sync state under '$rootPath' (previous.old exists while current/previous failed validation): $($_.Exception.Message)"
      }
      Remove-Item -LiteralPath $prevOld -Recurse -Force
    }
  }

  # 3. 恢复首次升级（此前仅有 current 无 previous）在 current -> previous 后、current.new -> current 前中断的状态。
  if (-not $RollbackMode) {
    $hasCur = Test-Path -LiteralPath $cur
    $hasPrev = Test-Path -LiteralPath $prev
    if (-not $hasCur -and $hasPrev) {
      try {
        Assert-KernelDirectoryValid $prev "Interrupted first-upgrade kernel\previous" | Out-Null
      } catch {
        throw "Anomalous kernel directory state under '$rootPath' (current is missing and previous failed validation): $($_.Exception.Message)"
      }
      Rename-Item -LiteralPath $prev -NewName "current"
    }
  }
}

$mutex = New-SyncMutex $resolvedRoot
$lockAcquired = $false
try {
  try {
    $lockAcquired = $mutex.WaitOne([TimeSpan]::FromSeconds(10))
  } catch [System.Threading.AbandonedMutexException] {
    $lockAcquired = $true
  }
  if (-not $lockAcquired) {
    throw "Another sync-kernel.ps1 process is already operating on '$resolvedRoot'."
  }

  # 在做任何清理或轮转之前，先检测并恢复上次异常中断留下的半轮转目录布局。
  Repair-InterruptedRotation $resolvedRoot -RollbackMode:$Rollback

  if ($Rollback) {
    Assert-KernelDirectoryValid $previous "Rollback target kernel\previous" | Out-Null
    $swap = Join-Path $resolvedRoot "swap"
    if (Test-Path -LiteralPath $swap) { Remove-Item -LiteralPath $swap -Recurse -Force }

    $movedCurrent = $false
    try {
      if (Test-Path -LiteralPath $current) {
        Rename-Item -LiteralPath $current -NewName "swap"
        $movedCurrent = $true
      }
      Rename-Item -LiteralPath $previous -NewName "current"
      if ($movedCurrent) {
        Rename-Item -LiteralPath $swap -NewName "previous"
      }
    } catch {
      # 补偿恢复：保证 kernel\current 与 kernel\previous 维持回滚前完整状态。
      if (-not (Test-Path -LiteralPath $previous) -and (Test-Path -LiteralPath $current) -and $movedCurrent) {
        try { Rename-Item -LiteralPath $current -NewName "previous" } catch {}
      }
      if ($movedCurrent -and -not (Test-Path -LiteralPath $current) -and (Test-Path -LiteralPath $swap)) {
        try { Rename-Item -LiteralPath $swap -NewName "current" } catch {}
      }
      throw
    }

    Write-Host "Rolled back kernel to $(Get-KernelVersion $current)."
    return
  }

  $exe = Join-Path $From "chrome.exe"
  if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Not found: $exe (build the kernel first with kernel\scripts\build.ps1)" }
  $version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
  if ([string]::IsNullOrWhiteSpace($version)) { throw "Unable to read FileVersion from $exe" }
  $version = $version.Trim()

  if ($CodecProfile -eq "unknown") {
    $gnPath = Join-Path $From "args.gn"
    if (Test-Path -LiteralPath $gnPath -PathType Leaf) {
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

  $missing = $required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $From $_) -PathType Leaf) }
  if ($missing) { throw "Build output is missing required files: $($missing -join ', ')" }

  # If the Chromium build tree's generated about_credits.html is present, fail fast if it is the placeholder stub or lacks FFmpeg attribution.
  $generatedCredits = Join-Path $From "gen\components\resources\about_credits.html"
  if (Test-Path -LiteralPath $generatedCredits -PathType Leaf) {
    $creditsContent = Get-Content -LiteralPath $generatedCredits -Raw -Encoding UTF8
    if ($creditsContent.Contains("This is sample credits page.") -or $creditsContent -notmatch 'FFmpeg') {
      throw "Build output generated placeholder or incomplete about_credits.html ($generatedCredits). Ensure generate_about_credits = true in args.gn and rebuild."
    }
  }

  $staging = Join-Path $resolvedRoot "current.new"
  if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
  New-Item -ItemType Directory -Path $staging | Out-Null

  foreach ($name in $required + $optional) {
    $source = Join-Path $From $name
    if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $staging }
  }
  foreach ($folder in $folders) {
    $source = Join-Path $From $folder.Name
    if (Test-Path -LiteralPath $source -PathType Container) {
      $dest = Join-Path $staging $folder.Name
      New-Item -ItemType Directory -Path $dest | Out-Null
      Get-ChildItem -LiteralPath $source -File -Filter $folder.Filter | Copy-Item -Destination $dest
    }
  }

  # Bundle repository license and third-party attribution notices alongside the synced kernel runtime.
  $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
  $noticeMappings = @(
    @{ Source = (Join-Path $repoRoot "LICENSE"); Dest = "LICENSE" },
    @{ Source = (Join-Path $repoRoot "NOTICE"); Dest = "NOTICE" },
    @{ Source = (Join-Path $repoRoot "THIRD-PARTY-NOTICES.md"); Dest = "THIRD-PARTY-NOTICES.md" },
    @{ Source = (Join-Path $repoRoot "kernel\patches\fury\LICENSE"); Dest = "FURY-PATCHES-LICENSE.txt" }
  )
  foreach ($nm in $noticeMappings) {
    if (Test-Path -LiteralPath $nm.Source -PathType Leaf) {
      Copy-Item -LiteralPath $nm.Source -Destination (Join-Path $staging $nm.Dest) -Force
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
  $previousBackup = Join-Path $resolvedRoot "previous.old"
  if (Test-Path -LiteralPath $previousBackup) { Remove-Item -LiteralPath $previousBackup -Recurse -Force }

  $parkedPrevious = $false
  $movedCurrentToPrevious = $false
  try {
    # 先把旧 previous 移到暂存名而不是直接删除，若 current 正被 chrome.exe 占用可完整还原 previous。
    if (Test-Path -LiteralPath $previous) {
      Rename-Item -LiteralPath $previous -NewName "previous.old"
      $parkedPrevious = $true
    }
    if (Test-Path -LiteralPath $current) {
      Rename-Item -LiteralPath $current -NewName "previous"
      $movedCurrentToPrevious = $true
    }
    Rename-Item -LiteralPath $staging -NewName "current"
  } catch {
    if ($movedCurrentToPrevious -and -not (Test-Path -LiteralPath $current) -and (Test-Path -LiteralPath $previous)) {
      try { Rename-Item -LiteralPath $previous -NewName "current" } catch {}
    }
    if ($parkedPrevious -and -not (Test-Path -LiteralPath $previous) -and (Test-Path -LiteralPath $previousBackup)) {
      try { Rename-Item -LiteralPath $previousBackup -NewName "previous" } catch {}
    }
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    throw "Failed to rotate kernel directories (ensure all chrome.exe processes are closed; previous backup preserved): $($_.Exception.Message)"
  }

  if ($parkedPrevious -and (Test-Path -LiteralPath $previousBackup)) {
    Remove-Item -LiteralPath $previousBackup -Recurse -Force -ErrorAction SilentlyContinue
  }

  Write-Host ("Synced kernel {0} ({1}): {2} files, {3:N0} MB -> kernel\current" -f $version, $CodecProfile, $files.Count, ($bytes / 1MB))
  if ($old -ne "(none)") { Write-Host "Previous version $old kept in kernel\previous." }
} finally {
  if ($lockAcquired) { $mutex.ReleaseMutex() }
  $mutex.Dispose()
}
