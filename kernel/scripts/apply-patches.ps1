# Apply kernel\patches\series to a Chromium checkout in order.
# Validates the series manifest, ledger integrity, base HEAD, and working tree before mutating any files.
# Usage:
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 [-Src D:\chromium\src] [-MigrateLegacyLedger]
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Reverse [-MigrateLegacyLedger]
param(
  [string]$Src = "D:\chromium\src",
  [string]$PatchesDir = "",
  [switch]$Reverse,
  [switch]$MigrateLegacyLedger
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib-patches.ps1")
$patches = if ([string]::IsNullOrWhiteSpace($PatchesDir)) {
  Join-Path (Split-Path $PSScriptRoot -Parent) "patches"
} else {
  $PatchesDir
}

if (-not (Test-Path -LiteralPath (Join-Path $Src ".git"))) {
  [Console]::Error.WriteLine("FAILED: target is not a git repository: $Src")
  exit 1
}

if ($Reverse) {
  try {
    if (Undo-AppliedFrom $Src 0 -MigrateLegacyLedger:$MigrateLegacyLedger) { "done: all patches reversed"; exit 0 } else { exit 1 }
  } catch {
    [Console]::Error.WriteLine("FAILED: $($_.Exception.Message)")
    exit 1
  }
}

try {
  $series = @(Get-SeriesEntries $patches)
  $start = Sync-Applied $Src $patches $series -MigrateLegacyLedger:$MigrateLegacyLedger
} catch {
  [Console]::Error.WriteLine("FAILED: $($_.Exception.Message)")
  exit 1
}

if ($start -lt 0) { exit 1 }
if ($start) { "$start patch(es) already applied" }
for ($i = $start; $i -lt $series.Count; $i++) {
  $p = $series[$i]; $file = Join-Path $patches $p
  if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { [Console]::Error.WriteLine("!! $p  LISTED BUT MISSING"); exit 1 }
  if (-not (Invoke-Git $Src @("apply", "--check", $file))) { [Console]::Error.WriteLine("!! $p  DOES NOT APPLY ($i applied before it)"); exit 1 }
  if (-not (Invoke-Git $Src @("apply", $file))) { [Console]::Error.WriteLine("!! $p  FAILED after a clean check"); exit 1 }
  try {
    Add-Applied $Src $p $file
  } catch {
    # 写账本失败时立即补偿回退刚打上的补丁，防止源码与账本脱节。
    [void](Invoke-Git $Src @("apply", "--reverse", $file) -Quiet)
    [Console]::Error.WriteLine("FAILED: could not record applied patch '$p' in ledger: $($_.Exception.Message)")
    exit 1
  }
  "ok $p"
}
"done: $($series.Count) patches applied"
