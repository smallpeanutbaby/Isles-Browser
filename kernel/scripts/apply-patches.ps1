# Apply kernel\patches\series to a Chromium checkout in order.
# Usage:
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 [-Src D:\chromium\src]
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Reverse
param([string]$Src = "D:\chromium\src", [switch]$Reverse)

$ErrorActionPreference = "Continue"
. (Join-Path $PSScriptRoot "lib-patches.ps1")
$patches = Join-Path (Split-Path $PSScriptRoot -Parent) "patches"
$series = Get-SeriesEntries $patches

if ($Reverse) {
  if (Undo-AppliedFrom $Src 0) { "done: all patches reversed"; exit 0 } else { exit 1 }
}

$start = Sync-Applied $Src $patches $series
if ($start -lt 0) { exit 1 }
if ($start) { "$start patch(es) already applied" }
for ($i = $start; $i -lt $series.Count; $i++) {
  $p = $series[$i]; $file = Join-Path $patches $p
  if (-not (Test-Path -LiteralPath $file)) { "!! $p  LISTED BUT MISSING"; exit 1 }
  if (-not (Invoke-Git $Src @("apply", "--check", $file))) { "!! $p  DOES NOT APPLY ($i applied before it)"; exit 1 }
  if (-not (Invoke-Git $Src @("apply", $file))) { "!! $p  FAILED after a clean check"; exit 1 }
  Add-Applied $Src $p $file
  "ok $p"
}
"done: $($series.Count) patches applied"
