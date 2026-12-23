# Shared by apply-patches.ps1: the patch series validator and applied-patch ledger.
# Applied patches are recorded in <src>\.git\isles-applied\ together with the base HEAD commit
# so edited/reordered patches can be cleanly reversed and drifted checkouts are detected before mutation.

function Get-SeriesEntries([string]$patchesDir) {
  $seriesPath = Join-Path $patchesDir "series"
  if (-not (Test-Path -LiteralPath $seriesPath -PathType Leaf)) {
    throw "Patch series manifest not found: $seriesPath"
  }

  $entries = @(Get-Content -LiteralPath $seriesPath -Encoding UTF8 -ErrorAction Stop |
               ForEach-Object { ($_ -replace '#.*$', '').Trim() } |
               Where-Object { $_ -ne "" })
  if ($entries.Count -eq 0) {
    throw "Patch series manifest is empty: $seriesPath"
  }

  $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
  foreach ($entry in $entries) {
    if (-not $seen.Add($entry)) {
      throw "Duplicate patch entry '$entry' in series manifest: $seriesPath"
    }
    $patchFile = Join-Path $patchesDir $entry
    if (-not (Test-Path -LiteralPath $patchFile -PathType Leaf)) {
      throw "Patch listed in series is missing: $patchFile"
    }
  }

  return $entries
}

function Invoke-Git([string]$src, [string[]]$argv, [switch]$Quiet) {
  $prevPref = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $out = & git -C $src @argv 2>&1
    $ok = ($LASTEXITCODE -eq 0)
  } finally {
    $ErrorActionPreference = $prevPref
  }
  if (-not $Quiet) {
    $out | ForEach-Object {
      $s = "$_"
      if ($s -eq "System.Management.Automation.RemoteException") { $s = "" }
      Write-Host "   $s"
    }
  }
  return $ok
}

function Get-GitHead([string]$src) {
  $prevPref = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $head = (& git -C $src rev-parse HEAD 2>&1)
    if ($LASTEXITCODE -ne 0) {
      throw "Failed to resolve git HEAD in '$src': $head"
    }
    return ("$head").Trim()
  } finally {
    $ErrorActionPreference = $prevPref
  }
}

function Get-GitDirtyPaths([string]$src) {
  $prevPref = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $lines = @(& git -C $src -c core.quotepath=false status --porcelain -uall 2>&1)
    if ($LASTEXITCODE -ne 0) {
      throw "Failed to inspect git status in '$src': $($lines -join ' ')"
    }
    $paths = @()
    foreach ($line in $lines) {
      $s = "$line"
      if ($s.Length -lt 4) { continue }
      $p = $s.Substring(3).Trim().Trim('"')
      if ($p -match ' -> (.+)$') { $p = $Matches[1].Trim('"') }
      $paths += ($p -replace '\\', '/')
    }
    return $paths
  } finally {
    $ErrorActionPreference = $prevPref
  }
}

function Get-AppliedDir([string]$src) { Join-Path $src ".git\isles-applied" }

function Get-PatchHash([string]$file) {
  $resolved = (Resolve-Path -LiteralPath $file).ProviderPath
  $sha = [System.Security.Cryptography.SHA256]::Create()
  try {
    $stream = [System.IO.File]::OpenRead($resolved)
    try {
      return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "")
    } finally {
      $stream.Dispose()
    }
  } finally {
    $sha.Dispose()
  }
}

function Get-AppliedBase([string]$src) {
  $baseFile = Join-Path (Get-AppliedDir $src) "base.txt"
  if (-not (Test-Path -LiteralPath $baseFile -PathType Leaf)) { return $null }
  $raw = (Get-Content -LiteralPath $baseFile -Raw -Encoding ascii)
  if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
  return $raw.Trim()
}

function Get-Applied([string]$src) {
  $dir = Get-AppliedDir $src
  if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return @() }

  $list = Join-Path $dir "list.txt"
  if (-not (Test-Path -LiteralPath $list -PathType Leaf)) {
    throw "Incomplete applied-patch ledger in '$dir': directory exists without list.txt."
  }

  $lines = @(Get-Content -LiteralPath $list -Encoding ascii | Where-Object { -not [string]::IsNullOrWhiteSpace("$_") })
  if ($lines.Count -eq 0) {
    throw "Corrupt applied-patch ledger in '$dir': list.txt is empty."
  }

  $out = @()
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $parts = $lines[$i] -split "`t"
    if ($parts.Count -ne 2 -or [string]::IsNullOrWhiteSpace($parts[0]) -or [string]::IsNullOrWhiteSpace($parts[1])) {
      throw "Corrupt applied-patch ledger entry at line $($i + 1) in '$list'."
    }
    $out += [pscustomobject]@{ Name = $parts[0]; Hash = $parts[1]; Copy = (Join-Path $dir ("{0:D3}.patch" -f $i)) }
  }
  return $out
}

function Remove-TempVerifyDirectory([string]$dirPath) {
  if (-not (Test-Path -LiteralPath $dirPath)) { return }
  try {
    Get-ChildItem -LiteralPath $dirPath -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
      try {
        if (-not $_.PSIsContainer -and (($_.Attributes -band [IO.FileAttributes]::ReadOnly) -ne 0)) {
          $_.Attributes = [IO.FileAttributes]::Normal
        }
      } catch {}
    }
    Remove-Item -LiteralPath $dirPath -Recurse -Force -ErrorAction SilentlyContinue
  } catch {}
}

function Resolve-OwningGitRepo([string]$srcRoot, [string]$relPosixPath) {
  $segments = $relPosixPath.Split('/')
  for ($depth = $segments.Length - 1; $depth -ge 1; $depth--) {
    $prefix = ($segments[0..($depth - 1)] -join '/')
    $candidateDir = Join-Path $srcRoot ($prefix -replace '/', '\')
    if (Test-Path -LiteralPath (Join-Path $candidateDir ".git")) {
      return [pscustomobject]@{
        RepoRoot = $candidateDir
        Prefix   = "$prefix/"
      }
    }
  }
  return [pscustomobject]@{
    RepoRoot = $srcRoot
    Prefix   = ""
  }
}

function Get-RepoDirtyPathSet([hashtable]$cache, [string]$repoRoot, [string]$prefix) {
  $key = $repoRoot.ToLowerInvariant()
  if (-not $cache.ContainsKey($key)) {
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($dp in @(Get-GitDirtyPaths $repoRoot)) {
      if (-not [string]::IsNullOrWhiteSpace($dp)) {
        [void]$set.Add("$prefix$dp")
      }
    }
    $cache[$key] = $set
  }
  return ,$cache[$key]
}

function Assert-AppliedLedgerConsistent([string]$src, [object[]]$applied, [switch]$MigrateLegacyLedger) {
  $ledgerDir = Get-AppliedDir $src
  if ($applied.Count -eq 0) {
    if (Test-Path -LiteralPath $ledgerDir) {
      throw "Incomplete applied-patch ledger directory exists at '$ledgerDir' with zero recorded entries."
    }
    return
  }

  $currentHead = Get-GitHead $src
  $recordedBase = Get-AppliedBase $src
  $needsBaseMigration = [string]::IsNullOrWhiteSpace($recordedBase)
  if ($needsBaseMigration) {
    if (-not $MigrateLegacyLedger) {
      throw "Applied-patch ledger is missing base.txt in '$ledgerDir'; refuse to continue on incomplete ledger. Verify your checkout and re-run with -MigrateLegacyLedger to migrate a pre-base.txt ledger."
    }
  } elseif ($recordedBase -ne $currentHead) {
    throw "Chromium checkout HEAD ($currentHead) no longer matches ledger base ($recordedBase); reverse or reset before continuing."
  }

  foreach ($item in $applied) {
    if (-not (Test-Path -LiteralPath $item.Copy -PathType Leaf)) {
      throw "Applied-patch ledger is missing patch copy '$($item.Copy)' for $($item.Name)."
    }
    $actualCopyHash = Get-PatchHash $item.Copy
    if ($actualCopyHash -ne $item.Hash) {
      throw "Applied-patch ledger copy '$($item.Copy)' hash mismatch for $($item.Name) (expected $($item.Hash), actual $actualCopyHash)."
    }
  }

  # Inspect every file touched by the recorded patches and check its dirty status in its owning
  # Git repository (handles nested Chromium sub-repositories such as third_party/webrtc).
  $copyPaths = @($applied | ForEach-Object { $_.Copy })
  $prevPref = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $statLines = @(& git -C $src -c core.quotepath=false apply --numstat @copyPaths 2>&1)
    if ($LASTEXITCODE -ne 0) {
      throw "Failed to inspect recorded patch copies in ledger: $($statLines -join ' ')"
    }
  } finally {
    $ErrorActionPreference = $prevPref
  }

  $repoDirtyCache = @{}
  $touchedPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
  foreach ($sl in $statLines) {
    $parts = ("$sl") -split "`t", 3
    if ($parts.Count -eq 3 -and -not [string]::IsNullOrWhiteSpace($parts[2])) {
      $touched = ($parts[2].Trim().Trim('"') -replace '\\', '/')
      $owner = Resolve-OwningGitRepo $src $touched
      $ownerDirty = Get-RepoDirtyPathSet $repoDirtyCache $owner.RepoRoot $owner.Prefix
      if (-not $ownerDirty.Contains($touched)) {
        throw "Recorded patch target '$touched' is clean/missing in '$($owner.RepoRoot)'; working tree drifted from ledger."
      }
      [void]$touchedPaths.Add($touched)
    }
  }

  # Isolated layer-by-layer reverse verification catches content drift even when an earlier patch's target file remains dirty.
  $verifyRoot = Join-Path ([IO.Path]::GetTempPath()) ("isles-ledger-verify-" + [Guid]::NewGuid().ToString("N"))
  try {
    New-Item -ItemType Directory -Force -Path $verifyRoot | Out-Null
    if (-not (Invoke-Git $verifyRoot @("init", "-q") -Quiet)) {
      throw "Failed to initialize isolated verification workspace at '$verifyRoot'."
    }
    $srcAutoCrlf = (& git -C $src config --get core.autocrlf 2>$null)
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace("$srcAutoCrlf")) {
      [void](Invoke-Git $verifyRoot @("config", "core.autocrlf", ("$srcAutoCrlf").Trim()) -Quiet)
    }

    foreach ($rel in $touchedPaths) {
      $srcFile = Join-Path $src ($rel -replace '/', '\')
      if (Test-Path -LiteralPath $srcFile -PathType Leaf) {
        $dstFile = Join-Path $verifyRoot ($rel -replace '/', '\')
        $dstDir = Split-Path -Path $dstFile -Parent
        if (-not (Test-Path -LiteralPath $dstDir -PathType Container)) {
          New-Item -ItemType Directory -Force -Path $dstDir | Out-Null
        }
        Copy-Item -LiteralPath $srcFile -Destination $dstFile -Force
      }
    }

    for ($i = $applied.Count - 1; $i -ge 0; $i--) {
      if (-not (Invoke-Git $verifyRoot @("apply", "--reverse", $applied[$i].Copy) -Quiet)) {
        throw "Applied patch '$($applied[$i].Name)' (layer $i) failed isolated reverse verification against '$src'; working tree drifted from ledger."
      }
    }
  } finally {
    Remove-TempVerifyDirectory $verifyRoot
  }

  if ($needsBaseMigration -and $MigrateLegacyLedger) {
    Set-Content -Path (Join-Path $ledgerDir "base.txt") -Encoding ascii -Value $currentHead
    Write-Host "Migrated legacy applied-patch ledger: recorded base HEAD $currentHead"
  }
}

function Add-Applied([string]$src, [string]$name, [string]$file) {
  $dir = Get-AppliedDir $src
  $createdDir = -not (Test-Path -LiteralPath $dir -PathType Container)
  $n = if ($createdDir) { 0 } else { @(Get-Applied $src).Count }
  $copyPath = Join-Path $dir ("{0:D3}.patch" -f $n)
  try {
    if ($createdDir) {
      New-Item -ItemType Directory -Force $dir | Out-Null
    }
    $baseFile = Join-Path $dir "base.txt"
    if (-not (Test-Path -LiteralPath $baseFile -PathType Leaf)) {
      Set-Content -Path $baseFile -Encoding ascii -Value (Get-GitHead $src)
    }
    Copy-Item -LiteralPath $file -Destination $copyPath -Force
    Add-Content -Path (Join-Path $dir "list.txt") -Encoding ascii -Value "$name`t$(Get-PatchHash $file)"
  } catch {
    Remove-Item -LiteralPath $copyPath -Force -ErrorAction SilentlyContinue
    if ($createdDir) {
      Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
    throw
  }
}

function Remove-LastApplied([string]$src) {
  $dir = Get-AppliedDir $src
  $all = @(Get-Applied $src)
  if (-not $all.Count) { return }
  Remove-Item -LiteralPath $all[-1].Copy -Force
  $keep = @($all | Select-Object -SkipLast 1 | ForEach-Object { "$($_.Name)`t$($_.Hash)" })
  if ($keep.Count) { Set-Content -Path (Join-Path $dir "list.txt") -Encoding ascii -Value $keep }
  else { Remove-Item -LiteralPath $dir -Recurse -Force }
}

function Clear-Applied([string]$src) { Remove-Item -LiteralPath (Get-AppliedDir $src) -Recurse -Force -ErrorAction SilentlyContinue }

function Undo-AppliedFrom([string]$src, [int]$from, [switch]$MigrateLegacyLedger) {
  $all = @(Get-Applied $src)
  Assert-AppliedLedgerConsistent $src $all -MigrateLegacyLedger:$MigrateLegacyLedger
  for ($i = $all.Count - 1; $i -ge $from; $i--) {
    if (-not (Invoke-Git $src @("apply", "--reverse", $all[$i].Copy))) { Write-Host "!! could not reverse $($all[$i].Name)"; return $false }
    Write-Host "<< $($all[$i].Name)"
    Remove-LastApplied $src
  }
  return $true
}

function Sync-Applied([string]$src, [string]$patchesDir, [string[]]$series, [switch]$MigrateLegacyLedger) {
  $all = @(Get-Applied $src)
  Assert-AppliedLedgerConsistent $src $all -MigrateLegacyLedger:$MigrateLegacyLedger

  $keep = 0
  while ($keep -lt $all.Count -and $keep -lt $series.Count -and $all[$keep].Name -eq $series[$keep]) {
    $file = Join-Path $patchesDir $series[$keep]
    if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or $all[$keep].Hash -ne (Get-PatchHash $file)) { break }
    $keep++
  }
  if ($keep -lt $all.Count) {
    Write-Host "$($all.Count - $keep) applied patch(es) no longer match the series, starting at $($all[$keep].Name); reversing them"
    if (-not (Undo-AppliedFrom $src $keep -MigrateLegacyLedger:$MigrateLegacyLedger)) { return -1 }
  }
  return $keep
}
