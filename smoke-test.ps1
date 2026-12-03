<#
.SYNOPSIS
  Smoke-tests a published LockHold.Service.exe: --console with a temp config must lock a temp file
  and a temp folder (delete and rename refused), and release them when the process ends.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ServiceExe)
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

Write-Host '==> smoke test (published service exe)'
$dir = Join-Path $env:TEMP ('lockhold-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$file = Join-Path $dir 'held.bin'
$folder = Join-Path $dir 'held-folder'
Set-Content -LiteralPath $file -Value 'x'
New-Item -ItemType Directory -Path $folder | Out-Null
$cfg = Join-Path $dir 'config.json'
@{ Entries = @(@{ Path = $file; Share = 'None' }, @{ Path = $folder; Share = 'None' }) } | ConvertTo-Json -Depth 4 |
  Set-Content -LiteralPath $cfg
$proc = Start-Process -FilePath $ServiceExe -ArgumentList '--console', '--config', "`"$cfg`"", '--log', "`"$dir\log.txt`"" `
  -PassThru -WindowStyle Hidden
try {
  $deadline = (Get-Date).AddSeconds(20)
  while ((Get-Date) -lt $deadline -and -not ((Test-Path "$dir\log.txt") -and
         @(Select-String -LiteralPath "$dir\log.txt" -Pattern '^\S+ \S+ locked ').Count -ge 2)) { Start-Sleep -Milliseconds 200 }
  foreach ($p in $file, $folder) {
    try { Remove-Item -LiteralPath $p -Force -Recurse -ErrorAction Stop; throw "smoke test: $p could be deleted while held" }
    catch [System.IO.IOException] { }
    try { Rename-Item -LiteralPath $p -NewName 'renamed' -ErrorAction Stop; throw "smoke test: $p could be renamed while held" }
    catch [System.IO.IOException] { }
  }
  $state = Get-Content -Raw "$dir\state.json" | ConvertFrom-Json
  if (@($state.Entries | Where-Object Status -eq 'Held').Count -ne 2) { throw 'smoke test: state.json does not report both paths as Held' }
} finally {
  if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
  $proc.WaitForExit()
}
Remove-Item -LiteralPath $dir -Recurse -Force   # works only if the locks were released
Write-Host '    published service locks file + folder, reports state, releases on exit'
