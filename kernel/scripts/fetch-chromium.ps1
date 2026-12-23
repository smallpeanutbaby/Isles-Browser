# Fetch Chromium at the pinned tag in kernel\patches\CHROMIUM_VERSION.
# Refuses destructive resets (checkout -f, git clean, gclient --reset --force -D, or clearing
# active rebase state) unless -ForceReset is explicitly passed.
# Usage:
#   powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 [-Tag 159.0.8154.59] [-Root D:\chromium] [-Proxy ""] [-ForceReset]
param(
  [string]$Tag,
  [string]$Root = "D:\chromium",
  [string]$Proxy = "",
  [string]$VsInstall = $env:vs2026_install,
  [switch]$ForceReset
)

if (-not $PSBoundParameters.ContainsKey("Tag")) {
  $versionFile = Join-Path (Split-Path $PSScriptRoot -Parent) "patches\CHROMIUM_VERSION"
  if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) {
    [Console]::Error.WriteLine("FAILED: Chromium version manifest not found: $versionFile")
    exit 1
  }
  $rawLines = @(Get-Content -LiteralPath $versionFile -Encoding utf8 -ErrorAction Stop |
                Where-Object { $null -ne $_ } |
                ForEach-Object { $_.Trim() } |
                Where-Object { $_ -ne "" })
  if ($rawLines.Count -ne 1 -or $rawLines[0] -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    [Console]::Error.WriteLine("FAILED: invalid Chromium version manifest ($versionFile)")
    exit 1
  }
  $Tag = $rawLines[0]
} else {
  $Tag = if ($null -eq $Tag) { "" } else { $Tag.Trim() }
  if ($Tag -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    [Console]::Error.WriteLine("FAILED: invalid -Tag '$Tag'")
    exit 1
  }
}

if (-not [string]::IsNullOrWhiteSpace($Proxy)) {
  [Uri]$parsedProxy = $null
  if (-not [Uri]::TryCreate($Proxy.Trim(), [UriKind]::Absolute, [ref]$parsedProxy) -or
      ($parsedProxy.Scheme -notin @("http", "https", "socks5")) -or
      $parsedProxy.Port -le 0) {
    [Console]::Error.WriteLine("FAILED: invalid -Proxy '$Proxy' (expected http/https/socks5 URI with port)")
    exit 1
  }
  $Proxy = $parsedProxy.AbsoluteUri
}

$ErrorActionPreference = "Continue"
$log = Join-Path $Root "logs\fetch-$(Get-Date -Format yyyyMMdd-HHmmss).log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
function Step([string]$msg) { "[$(Get-Date -Format HH:mm:ss)] $msg" | Tee-Object -FilePath $log -Append }
function Run-Tool([string]$exe, [string[]]$argv) {
  & $exe @argv 2>&1 | Tee-Object -FilePath $log -Append | Out-Host
  return $LASTEXITCODE
}
function Fail([string]$msg) { Step "FAILED: $msg"; exit 1 }

$env:PATH = "$Root\depot_tools;" + $env:PATH
$env:DEPOT_TOOLS_WIN_TOOLCHAIN = "0"
if (-not [string]::IsNullOrWhiteSpace($VsInstall)) { $env:vs2026_install = $VsInstall }

if (-not [string]::IsNullOrWhiteSpace($Proxy)) {
  $env:HTTP_PROXY = $Proxy; $env:HTTPS_PROXY = $Proxy; $env:ALL_PROXY = ""
  $env:NO_PROXY = "localhost,127.0.0.1,::1"
  $boto = Join-Path $Root ".boto"
  $u = [Uri]$Proxy
  Set-Content -Path $boto -Encoding ascii -Value "[Boto]`nproxy = $($u.Host)`nproxy_port = $($u.Port)`n"
  $env:NO_AUTH_BOTO_CONFIG = $boto
}

Set-Location $Root
Step "bootstrap depot_tools"
if ((Run-Tool "gclient.bat" @("--version")) -ne 0) { Fail "depot_tools bootstrap" }

$depotToolsDir = Join-Path $Root "depot_tools"
if (Test-Path -LiteralPath (Join-Path $depotToolsDir ".git")) {
  $dtCommit = (& git -C $depotToolsDir rev-parse HEAD 2>$null)
  if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace("$dtCommit")) {
    Step "depot_tools commit: $(("$dtCommit").Trim())"
  }
}

$gclient = @"
solutions = [
  {
    "name": "src",
    "url": "https://chromium.googlesource.com/chromium/src.git",
    "managed": False,
    "custom_deps": {},
    "custom_vars": {"checkout_pgo_profiles": False},
  },
]
"@
Set-Content -Path (Join-Path $Root ".gclient") -Encoding ascii -Value $gclient

$src = Join-Path $Root "src"
$appliedDir = Join-Path $src ".git\isles-applied"
$rebaseDir = Join-Path $Root "rebase-state"

if (-not (Test-Path -LiteralPath (Join-Path $src ".git"))) {
  Step "shallow fetch chromium/src at refs/tags/$Tag"
  New-Item -ItemType Directory -Force $src | Out-Null
  $initCommands = @(
    @("init", "-q"),
    @("config", "core.autocrlf", "false"),
    @("config", "core.filemode", "false"),
    @("config", "core.longpaths", "true"),
    @("config", "core.preloadindex", "true"),
    @("config", "core.fscache", "true"),
    @("remote", "add", "origin", "https://chromium.googlesource.com/chromium/src.git")
  )
  foreach ($cmdArgs in $initCommands) {
    if ((Run-Tool "git" (@("-C", $src) + $cmdArgs)) -ne 0) { Fail "git $($cmdArgs -join ' ')" }
  }
  if ((Run-Tool "git" @("-C", $src, "fetch", "--depth", "1", "--progress", "origin", "refs/tags/${Tag}:refs/tags/${Tag}")) -ne 0) { Fail "fetch src" }
  if ((Run-Tool "git" @("-C", $src, "-c", "advice.detachedHead=false", "checkout", "-q", "refs/tags/$Tag")) -ne 0) { Fail "checkout src" }
  $switched = $false
} else {
  if ((Run-Tool "git" @("-C", $src, "fetch", "--depth", "1", "--progress", "origin", "refs/tags/${Tag}:refs/tags/${Tag}")) -ne 0) { Fail "fetch tag $Tag" }
  $head = (& git -C $src rev-parse HEAD).Trim()
  $want = (& git -C $src rev-parse "refs/tags/$Tag^{commit}").Trim()
  $switched = ($head -ne $want)
  if ($switched) {
    $dirty = @(& git -C $src status --porcelain 2>&1)
    if ($LASTEXITCODE -ne 0) { Fail "git status check failed in $src" }
    $hasApplied = Test-Path -LiteralPath $appliedDir
    $hasRebase = Test-Path -LiteralPath $rebaseDir

    if (($dirty.Count -gt 0 -or $hasApplied -or $hasRebase) -and -not $ForceReset) {
      Fail "refusing to switch tags without -ForceReset: src has uncommitted changes ($($dirty.Count)), applied-patch ledger ($hasApplied), or active rebase state ($hasRebase). Reverse patches first or pass -ForceReset."
    }

    if ($ForceReset) {
      Step "switching src from $head to $Tag (-ForceReset: discarding local modifications and patch state)"
      if ((Run-Tool "git" @("-C", $src, "-c", "advice.detachedHead=false", "checkout", "-f", "-q", "refs/tags/$Tag")) -ne 0) { Fail "checkout $Tag" }
      if ((Run-Tool "git" @("-C", $src, "clean", "-fdq")) -ne 0) { Fail "clean src" }
      Remove-Item -LiteralPath $appliedDir, $rebaseDir -Recurse -Force -ErrorAction SilentlyContinue
    } else {
      Step "switching clean src from $head to $Tag"
      if ((Run-Tool "git" @("-C", $src, "-c", "advice.detachedHead=false", "checkout", "-q", "refs/tags/$Tag")) -ne 0) { Fail "checkout $Tag" }
    }
  }
}

$resolvedCommit = (& git -C $src rev-parse HEAD).Trim()
Step "chromium/src HEAD commit: $resolvedCommit"

Step "gclient sync"
# Only pass destructive gclient reset flags when -ForceReset was explicitly requested.
$syncArgs = if ($switched -and $ForceReset) { @("sync", "--nohooks", "--no-history", "-j", "8", "--reset", "--force", "-D") } else { @("sync", "--nohooks", "--no-history", "-j", "8") }
if ((Run-Tool "gclient.bat" $syncArgs) -ne 0) { Fail "gclient sync" }

Step "gclient runhooks"
if ((Run-Tool "gclient.bat" @("runhooks")) -ne 0) { Fail "gclient runhooks" }
Step "DONE: Chromium $Tag ($resolvedCommit) ready at $src"
