# Configure and build the Isles Browser Chromium kernel.
# Usage:
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 [-Config windows-x64-oss] [-Target chrome] [-Src D:\chromium\src] [-Jobs 0]
#   -Config  GN profile name under kernel\args\ without .gn (windows-x64-oss | windows-x64-full)
#   -CdmKey  Optional alternate_cdm_storage_id_key override (defaults to $env:ISLES_CDM_STORAGE_ID_KEY or a generated 36-byte random key)
param(
  [ValidateSet("windows-x64-oss", "windows-x64-full")]
  [string]$Config = "windows-x64-oss",
  [ValidatePattern('^[A-Za-z0-9_/:.-]+$')]
  [string]$Target = "chrome",
  [string]$Src = "D:\chromium\src",
  [int]$Jobs = 0,
  [string]$CdmKey = $env:ISLES_CDM_STORAGE_ID_KEY,
  [string]$VsInstall = $env:vs2026_install
)

$ErrorActionPreference = "Continue"
$root = Split-Path $Src -Parent
$argsFile = Join-Path (Split-Path $PSScriptRoot -Parent) "args\$Config.gn"
if (-not (Test-Path -LiteralPath $argsFile -PathType Leaf)) { [Console]::Error.WriteLine("no such args file: $argsFile"); exit 1 }

$out = Join-Path $Src "out\$Config"
$log = Join-Path $root "logs\build-$Config-$(Get-Date -Format yyyyMMdd-HHmmss).log"
New-Item -ItemType Directory -Force $out, (Split-Path $log) | Out-Null
function Step([string]$msg) { "[$(Get-Date -Format HH:mm:ss)] $msg" | Tee-Object -FilePath $log -Append }
function Run-Tool([string]$exe, [string[]]$argv) {
  & $exe @argv 2>&1 | Tee-Object -FilePath $log -Append | Out-Host
  return $LASTEXITCODE
}

if ([string]::IsNullOrWhiteSpace($CdmKey)) {
  $bytes = New-Object byte[] 36
  $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
  $rng.GetBytes($bytes)
  $rng.Dispose()
  $CdmKey = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
  Step "generated ephemeral alternate_cdm_storage_id_key for this build (not stored in git)"
} else {
  $CdmKey = $CdmKey.Trim()
  if ($CdmKey -notmatch '^[A-Za-z0-9+/_=-]{16,128}$') {
    [Console]::Error.WriteLine("FAILED: -CdmKey / ISLES_CDM_STORAGE_ID_KEY must be 16-128 URL-safe/Base64 characters with no quotes or whitespace.")
    exit 1
  }
}

$env:PATH = "$root\depot_tools;" + $env:PATH
$env:DEPOT_TOOLS_WIN_TOOLCHAIN = "0"
if (-not [string]::IsNullOrWhiteSpace($VsInstall)) {
  $env:vs2026_install = $VsInstall
}

$utf8 = New-Object System.Text.UTF8Encoding($false)
$gnContent = [IO.File]::ReadAllText($argsFile, $utf8).TrimEnd() + "`n" + "alternate_cdm_storage_id_key = `"$CdmKey`"`n"
[IO.File]::WriteAllText((Join-Path $out "args.gn"), $gnContent, $utf8)

Set-Location $Src
Step "gn gen out\$Config"
if ((Run-Tool "gn.bat" @("gen", "out\$Config")) -ne 0) { Step "FAILED: gn gen"; exit 1 }

$ninjaArgs = @("-C", "out\$Config", $Target)
if ($Jobs -gt 0) { $ninjaArgs += @("-j", "$Jobs") }

$t0 = Get-Date
Step "autoninja $($ninjaArgs -join ' ')"
$rc = Run-Tool "autoninja.bat" $ninjaArgs
$mins = [math]::Round(((Get-Date) - $t0).TotalMinutes, 1)
if ($rc -ne 0) { Step "FAILED: build ($mins min)"; exit 1 }
Step "DONE in $mins min: $out\chrome.exe ($([math]::Round((Get-Item "$out\chrome.exe").Length/1MB,1)) MB)"
