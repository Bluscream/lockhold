<#
.SYNOPSIS
  Build, test, publish (self-contained win-x64), smoke-test and package LockHold into an MSI.
.DESCRIPTION
  Output: <build dir>\artifacts\LockHold-<version>-x64.msi (the path is printed at the end).
  When the repo sits on a Btrfs (WinBtrfs) volume, which Windows tends to corrupt, the build runs in a
  fresh clone at -NtfsBuildDir instead; that clone only contains committed changes.
#>
[CmdletBinding()]
param(
  [string]$Version = '',
  [string]$NtfsBuildDir = 'G:\_TEMP\build\lockhold'
)
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version }

function Invoke-Step([string]$Name, [scriptblock]$Command) {
  Write-Host "==> $Name"
  & $Command
  if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)" }
}

function Test-OnBtrfs([string]$Path) {
  $drive = $Path.Substring(0, 1)
  $fs = (Get-Volume -DriveLetter $drive -ErrorAction SilentlyContinue).FileSystemType
  "$fs" -match 'btrfs|Unknown' -or ((fsutil fsinfo volumeinfo "${drive}:\" 2>$null) -match 'btrfs')
}

if (Test-OnBtrfs $root) {
  $leaf = Split-Path $NtfsBuildDir -Leaf
  if ($leaf -notmatch 'lockhold' -or (Test-OnBtrfs $NtfsBuildDir)) { throw "refusing to use '$NtfsBuildDir' as throwaway build dir" }
  $dirty = git -C $root status --porcelain
  if ($dirty) { Write-Warning "uncommitted changes are NOT part of this build (it clones HEAD):`n$($dirty -join "`n")" }
  Write-Host "==> repo is on Btrfs; building HEAD in a fresh clone at $NtfsBuildDir"
  if (Test-Path $NtfsBuildDir) { Remove-Item -Recurse -Force $NtfsBuildDir }
  git clone -q $root $NtfsBuildDir
  if ($LASTEXITCODE -ne 0) { throw 'clone to NTFS failed' }
  & (Join-Path $NtfsBuildDir 'build.ps1') -Version $Version -NtfsBuildDir $NtfsBuildDir
  return
}

$publish = Join-Path $root 'artifacts\publish'
Invoke-Step 'build' { dotnet build "$root\LockHold.sln" -c Release -warnaserror -p:Version=$Version }
Invoke-Step 'test' { dotnet test "$root\LockHold.sln" -c Release --no-build }
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
foreach ($p in 'LockHold.Service', 'LockHold.UI') {
  Invoke-Step "publish $p" {
    dotnet publish "$root\src\$p\$p.csproj" -c Release -r win-x64 --self-contained -warnaserror `
      -p:Version=$Version -p:DebugType=none -o $publish
  }
}

# A release is a fixed set of assets: verify it before packaging.
foreach ($f in 'LockHold.Service.exe', 'LockHold.UI.exe', 'LockHold.Core.dll', 'System.ServiceProcess.ServiceController.dll', 'System.Windows.Forms.dll') {
  if (-not (Test-Path (Join-Path $publish $f))) { throw "publish output is missing $f" }
}

& (Join-Path $root 'smoke-test.ps1') -ServiceExe (Join-Path $publish 'LockHold.Service.exe')
if (-not $?) { throw 'smoke test failed' }

Invoke-Step 'msi' {
  dotnet build "$root\installer\LockHold.Installer.wixproj" -c Release -p:ProductVersion=$Version -p:PublishDir=$publish `
    -o (Join-Path $root 'artifacts')
}
$msi = Join-Path $root "artifacts\LockHold-$Version-x64.msi"
if (-not (Test-Path $msi)) { throw "MSI not produced: $msi" }
Get-Item $msi | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
