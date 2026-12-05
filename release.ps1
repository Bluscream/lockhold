<#
.SYNOPSIS
  Publish a GitHub release of LockHold: full build gate, MSI + SHA-256 as assets, tag v<version>.
.DESCRIPTION
  The version comes from Directory.Build.props (bump it in the release commit first). Refuses to run
  unless HEAD is a clean main that is already pushed, so the release is exactly what is on GitHub.
  Runs build.ps1 (build, tests, publish, smoke test, MSI), pushes the tag v<version> if it is not on
  GitHub yet, and creates the release with notes: -NotesFile (optional) first, then the commits made
  directly on main since the previous tag, then GitHub's list of merged pull requests.
  GitHub Actions do not run under this account, so releases are made locally with this script.
.EXAMPLE
  .\release.ps1 -NotesFile notes.md
#>
[CmdletBinding()]
param(
  [string]$NotesFile = '',
  [switch]$Draft
)
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
$InformationPreference = 'Continue'   # progress lines on the information stream, not the pipeline
$root = $PSScriptRoot

function Invoke-Git {
  $out = git -C $root @args
  if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed (exit $LASTEXITCODE)" }
  $out
}

$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$tag = "v$version"
if ($NotesFile -and -not (Test-Path -LiteralPath $NotesFile)) { throw "notes file not found: $NotesFile" }

# The GitHub remote, whatever it is called in this clone ('origin', 'github', ...).
$remote = Invoke-Git remote -v |
  ForEach-Object { if ($_ -match '^(\S+)\s+\S*github\.com[:/]+[^/]+/lockhold(\.git)?\s+\(push\)$') { $Matches[1] } } |
  Select-Object -First 1
if (-not $remote) { throw 'no git remote points at the GitHub lockhold repository' }
$repo = (gh repo view (Invoke-Git remote get-url $remote) --json nameWithOwner --jq .nameWithOwner)
if ($LASTEXITCODE -ne 0 -or -not $repo) { throw 'gh cannot see the repository (gh auth status?)' }

# Release only what is committed and pushed.
if (Invoke-Git status --porcelain) { throw 'working tree is not clean; commit or stash first' }
if ((Invoke-Git rev-parse --abbrev-ref HEAD) -ne 'main') { throw 'releases are made from main' }
Invoke-Git fetch --quiet --tags $remote main | Out-Null
$head = Invoke-Git rev-parse HEAD
if ($head -ne (Invoke-Git rev-parse "$remote/main")) { throw "HEAD is not $remote/main; push (or pull) first" }

# The tag may already exist (a re-run after a failed upload) but only on this commit.
$tagCommit = git -C $root rev-parse --verify --quiet "refs/tags/$tag^{commit}"
if ($tagCommit -and $tagCommit -ne $head) { throw "$tag already exists on $tagCommit, not on HEAD; bump the version" }
gh release view $tag -R $repo --json tagName 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) { throw "release $tag already exists on GitHub" }
$previous = git -C $root describe --tags --abbrev=0 --exclude $tag HEAD 2>$null
if ($LASTEXITCODE -ne 0) { $previous = '' }

# Full gate; build output stays visible, the MSI path is the object build.ps1 ends with.
& (Join-Path $root 'build.ps1') -Version $version | Tee-Object -Variable buildOutput
$msi = @($buildOutput | Where-Object { $_ -isnot [string] -and $_.PSObject.Properties['FullName'] })[-1].FullName
if (-not (Test-Path -LiteralPath $msi) -or (Split-Path $msi -Leaf) -ne "LockHold-$version-x64.msi") { throw "unexpected MSI: $msi" }
$sha = "$msi.sha256"
"$((Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $msi -Leaf)" |
  Set-Content -LiteralPath $sha -Encoding ascii -NoNewline

$notes = [System.Collections.Generic.List[string]]::new()
if ($NotesFile) { $notes.Add((Get-Content -Raw -LiteralPath $NotesFile).TrimEnd()); $notes.Add('') }
if ($previous) {
  # First-parent, no merges: the commits made on main itself; merged PRs come from --generate-notes.
  $direct = @(Invoke-Git log --first-parent --no-merges --format='- %s (%h)' "$previous..HEAD")
  if ($direct) { $notes.Add('## Commits'); $notes.AddRange([string[]]$direct); $notes.Add('') }
}
$notes.Add("Installer: ``LockHold-$version-x64.msi`` (self-contained, x64). Verify with ``Get-FileHash`` against the ``.sha256`` file.")
$notesPath = Join-Path ([System.IO.Path]::GetTempPath()) "lockhold-$tag-notes.md"
$notes -join "`n" | Set-Content -LiteralPath $notesPath -Encoding utf8

if (-not $tagCommit) {
  Write-Information "==> tag $tag on $head"
  Invoke-Git tag $tag $head | Out-Null
}
Write-Information "==> push $tag to $remote"
Invoke-Git push --quiet $remote "refs/tags/$tag" | Out-Null

$ghArgs = @('release', 'create', $tag, $msi, $sha, '-R', $repo, '--verify-tag', '--title', "LockHold $version",
  '--notes-file', $notesPath, '--generate-notes')
if ($previous) { $ghArgs += @('--notes-start-tag', $previous) }
if ($Draft) { $ghArgs += '--draft' }
Write-Information "==> gh release create $tag"
gh @ghArgs
if ($LASTEXITCODE -ne 0) { throw "gh release create failed (exit $LASTEXITCODE); the tag is pushed, re-run to retry" }
Remove-Item -LiteralPath $notesPath
