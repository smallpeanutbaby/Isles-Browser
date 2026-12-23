# Shared by apply-patches.ps1 and rebase-patches.ps1: the series and applied-patch ledger.
# Applied patches are recorded in <src>\.git\isles-applied\ so edited/reordered patches can be
# cleanly reversed even when later patches modify the same files.

function Get-SeriesEntries($patchesDir) {
  @(Get-Content (Join-Path $patchesDir "series") | ForEach-Object { ($_ -replace '#.*$', '').Trim() } | Where-Object { $_ })
}

function Invoke-Git($src, [string[]]$argv, [switch]$Quiet) {
  $out = & git -C $src @argv 2>&1
  $ok = ($LASTEXITCODE -eq 0)
  if (-not $Quiet) {
    $out | ForEach-Object {
      $s = "$_"
      if ($s -eq "System.Management.Automation.RemoteException") { $s = "" }
      Write-Host "   $s"
    }
  }
  return $ok
}

function Get-AppliedDir($src) { Join-Path $src ".git\isles-applied" }

function Get-PatchHash($file) { (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash }

function Get-Applied($src) {
  $dir = Get-AppliedDir $src
  $list = Join-Path $dir "list.txt"
  if (-not (Test-Path $list)) { return @() }
  $lines = @(Get-Content $list | Where-Object { $_ })
  $out = @()
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $name, $hash = $lines[$i] -split "`t"
    $out += [pscustomobject]@{ Name = $name; Hash = $hash; Copy = (Join-Path $dir ("{0:D3}.patch" -f $i)) }
  }
  return $out
}

function Add-Applied($src, $name, $file) {
  $dir = Get-AppliedDir $src
  New-Item -ItemType Directory -Force $dir | Out-Null
  $n = @(Get-Applied $src).Count
  Copy-Item -LiteralPath $file (Join-Path $dir ("{0:D3}.patch" -f $n)) -Force
  Add-Content -Path (Join-Path $dir "list.txt") -Encoding ascii -Value "$name`t$(Get-PatchHash $file)"
}

function Remove-LastApplied($src) {
  $dir = Get-AppliedDir $src
  $all = @(Get-Applied $src)
  if (-not $all.Count) { return }
  Remove-Item -LiteralPath $all[-1].Copy -Force
  $keep = @($all | Select-Object -SkipLast 1 | ForEach-Object { "$($_.Name)`t$($_.Hash)" })
  if ($keep.Count) { Set-Content -Path (Join-Path $dir "list.txt") -Encoding ascii -Value $keep }
  else { Remove-Item -LiteralPath $dir -Recurse -Force }
}

function Clear-Applied($src) { Remove-Item -LiteralPath (Get-AppliedDir $src) -Recurse -Force -ErrorAction SilentlyContinue }

function Undo-AppliedFrom($src, [int]$from) {
  $all = @(Get-Applied $src)
  for ($i = $all.Count - 1; $i -ge $from; $i--) {
    if (-not (Invoke-Git $src @("apply", "--reverse", $all[$i].Copy))) { Write-Host "!! could not reverse $($all[$i].Name)"; return $false }
    Write-Host "<< $($all[$i].Name)"
    Remove-LastApplied $src
  }
  return $true
}

function Sync-Applied($src, $patchesDir, $series) {
  $all = @(Get-Applied $src)
  $keep = 0
  while ($keep -lt $all.Count -and $keep -lt $series.Count -and $all[$keep].Name -eq $series[$keep]) {
    $file = Join-Path $patchesDir $series[$keep]
    if (-not (Test-Path -LiteralPath $file) -or $all[$keep].Hash -ne (Get-PatchHash $file)) { break }
    $keep++
  }
  if ($keep -lt $all.Count) {
    Write-Host "$($all.Count - $keep) applied patch(es) no longer match the series, starting at $($all[$keep].Name); reversing them"
    if (-not (Undo-AppliedFrom $src $keep)) { return -1 }
  }
  return $keep
}
