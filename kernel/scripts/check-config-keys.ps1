# Verify that every fingerprint config key read by kernel\patches\series is covered by
# the fail-closed validator rules (isles-0010 and later patches touching fury_config.cc).
# Exit code: 0 = consistent, 3 = differences found.
$ErrorActionPreference = "Stop"
$patches = Join-Path (Split-Path $PSScriptRoot -Parent) "patches"
$validatorFile = "components/fury/fury_config.cc"
$series = Get-Content (Join-Path $patches "series") | ForEach-Object { ($_ -replace '#.*$', '').Trim() } |
          Where-Object { $_ }

function Get-PatchSections($file) {
  $sections = @{}; $current = $null
  foreach ($line in Get-Content -LiteralPath $file) {
    if ($line.StartsWith("+++ ")) { $current = ($line.Substring(4) -replace '^b/', '' -replace '\t.*$', '').Trim(); $sections[$current] = @(); continue }
    if ($null -ne $current -and ($line.StartsWith("+") -or $line.StartsWith("-")) -and -not $line.StartsWith("---")) { $sections[$current] += $line }
  }
  return $sections
}

$ruleSet = @{}
foreach ($p in $series) {
  $lines = (Get-PatchSections (Join-Path $patches $p))[$validatorFile]
  if (-not $lines) { continue }
  foreach ($line in $lines) { if ($line -match '^-\s*\{"([^"]+)",\s*Kind::') { $ruleSet.Remove($Matches[1]) } }
  foreach ($line in $lines) { if ($line -match '^\+\s*\{"([^"]+)",\s*Kind::') { $ruleSet[$Matches[1]] = $true } }
}
$rules = @($ruleSet.Keys) | Sort-Object
$namespaces = @($rules | ForEach-Object { ($_ -split '\.')[0] }) | Sort-Object -Unique

function Test-Covered($key) {
  $k = $key -split '\.'
  foreach ($r in $rules) {
    $p = $r -split '\.'
    if ($p.Count -ne $k.Count) { continue }
    $ok = $true
    for ($i = 0; $i -lt $k.Count; $i++) { if ($p[$i] -ne '*' -and $p[$i] -ne $k[$i]) { $ok = $false; break } }
    if ($ok) { return $true }
  }
  return $false
}

$read = @{}
$prefixes = @{}
foreach ($p in $series) {
  $sections = Get-PatchSections (Join-Path $patches $p)
  $added = @($sections.Keys | Where-Object { $_ -ne $validatorFile } | ForEach-Object { $sections[$_] } |
             Where-Object { $_.StartsWith("+") })
  foreach ($line in $added) {
    foreach ($m in [regex]::Matches($line, '(?:Get(?:Int|Double|String|Bool|StringList|List|Dict)|Find\w*)\("([A-Za-z_][A-Za-z0-9_.]*)"')) {
      $k = $m.Groups[1].Value
      if ($k.EndsWith(".")) { $prefixes[$k] = $p } else { $read[$k] = $p }
    }
    foreach ($m in [regex]::Matches($line, '"([a-z][A-Za-z0-9]*)\.([A-Za-z0-9_.]*)"')) {
      $ns = $m.Groups[1].Value; $rest = $m.Groups[2].Value; $k = "$ns.$rest"
      if ($namespaces -notcontains $ns) { continue }
      if ($rest -eq "" -or $k.EndsWith(".")) { $prefixes[$k] = $p } else { $read[$k] = $p }
    }
    foreach ($m in [regex]::Matches($line, '"([a-z][A-Za-z0-9]*\.(?:[A-Za-z0-9_]+\.)*)"\s*\)?\s*\+')) { $prefixes[$m.Groups[1].Value] = $p }
  }
}

$intentionallyRejected = @(
  "speech.androidVoices"
)

$problems = 0
"Validator rules: $($rules.Count)    keys read by patches: $($read.Count)    dynamic prefixes: $($prefixes.Count)"
"--- read by a patch but NOT in the validator ---"
foreach ($k in ($read.Keys | Sort-Object)) {
  if ($intentionallyRejected -contains $k) { continue }
  if (-not (Test-Covered $k)) { "  $k    ($($read[$k]))"; $problems++ }
}
"--- dynamic prefixes without a rule ---"
foreach ($pre in ($prefixes.Keys | Sort-Object)) {
  $hasRule = @($rules | Where-Object { $_.StartsWith($pre) }).Count -gt 0
  if (-not $hasRule) { "  $pre*    ($($prefixes[$pre]))"; $problems++ }
}
"--- validator rules no patch reads any more ---"
foreach ($r in $rules) {
  if ($r -eq "schema_version") { continue }
  $used = $false
  foreach ($k in $read.Keys) {
    $kk = $k -split '\.'; $rr = $r -split '\.'
    if ($kk.Count -eq $rr.Count) {
      $m = $true
      for ($i = 0; $i -lt $kk.Count; $i++) { if ($rr[$i] -ne '*' -and $rr[$i] -ne $kk[$i]) { $m = $false; break } }
      if ($m) { $used = $true; break }
    }
  }
  if (-not $used) { foreach ($pre in $prefixes.Keys) { if ($r.StartsWith($pre)) { $used = $true; break } } }
  if (-not $used) { "  $r"; $problems++ }
}
if ($problems -eq 0) { "OK: consistent"; exit 0 } else { "$problems difference(s)"; exit 3 }
