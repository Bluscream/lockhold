<#
.SYNOPSIS
  Build, test, publish (self-contained win-x64) and package LockHold into an MSI.
  Output: artifacts\LockHold-<version>-x64.msi
#>
[CmdletBinding()]
param(
  [string]$Version = '1.0.0',
  # Where to build when the repo sits on a Btrfs (WinBtrfs) volume, which Windows tends to corrupt.
  [string]$NtfsBuildDir = 'G:\_TEMP\build\lockhold'
)
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$fs = (Get-Volume -DriveLetter $root.Substring(0, 1) -ErrorAction SilentlyContinue).FileSystemType
if ("$fs" -match 'btrfs|Unknown' -or ((fsutil fsinfo volumeinfo "$($root.Substring(0, 2))\" 2>$null) -match 'btrfs')) {
  Write-Host "==> repo is on Btrfs; building in a fresh clone at $NtfsBuildDir"
  if (Test-Path $NtfsBuildDir) { Remove-Item -Recurse -Force $NtfsBuildDir }
  git clone -q $root $NtfsBuildDir
  if ($LASTEXITCODE -ne 0) { throw 'clone to NTFS failed' }
  & (Join-Path $NtfsBuildDir 'build.ps1') -Version $Version -NtfsBuildDir $NtfsBuildDir
  return
}
$publish = Join-Path $root 'artifacts\publish'

function Invoke-Step([string]$Name, [scriptblock]$Command) {
  Write-Host "==> $Name"
  & $Command
  if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)" }
}

Invoke-Step 'build' { dotnet build "$root\LockHold.sln" -c Release -warnaserror }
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

Invoke-Step 'msi' {
  dotnet build "$root\installer\LockHold.Installer.wixproj" -c Release -p:ProductVersion=$Version -p:PublishDir=$publish `
    -o (Join-Path $root 'artifacts')
}
$msi = Join-Path $root "artifacts\LockHold-$Version-x64.msi"
if (-not (Test-Path $msi)) { throw "MSI not produced: $msi" }
Get-Item $msi | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
