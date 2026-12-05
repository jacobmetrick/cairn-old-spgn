<#
.SYNOPSIS
  Download the Windows, Linux and macOS builds of cairn_sim (seek by simulation) for the engine commit
  native\cairn-sim.lock pins, from the fork's GitHub Actions run.

.DESCRIPTION
  The fork's workflow .github/workflows/cairn-sim-native.yml builds, tests and load-checks the library on every push
  to a cairn/* branch, and uploads per commit:
    cairn-sim-<commit>-win-x64         -> native\win-x64\cairn_sim.dll           (x86_64, static C runtime)
    cairn-sim-<commit>-linux-x64      -> native\linux-x64\libcairn_sim.so       (x86_64, glibc >= 2.28)
    cairn-sim-<commit>-osx-universal   -> native\osx-universal\libcairn_sim.dylib (arm64 + x86_64, macOS >= 11)
  each with commit.txt, which must match the lock. build.ps1 packages whichever libraries native\ holds.
  Needs the GitHub CLI (gh), signed in. Artifacts expire after 90 days: re-run the workflow for the commit
  (gh workflow run cairn-sim-native.yml --ref <a cairn/* branch at that commit>) if the download finds none.
  tools\build-cairn-sim.ps1 builds the same cairn_sim.dll locally (same flags) as an alternative to the CI one; the
  CI one is also load-checked in Nano Server, a Windows without the Visual C++ redistributable.

.PARAMETER Platform
  Which to fetch; default all three.
#>
param(
    [ValidateSet('win-x64', 'linux-x64', 'osx-universal')]
    [string[]]$Platform = @('win-x64', 'linux-x64', 'osx-universal')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$lock = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $root 'native\cairn-sim.lock')) {
    if ($line -match '^\s*([a-z]+)\s*=\s*(.+?)\s*$') { $lock[$Matches[1]] = $Matches[2] }
}
if (-not $lock.commit -or $lock.commit -eq 'PENDING') { throw 'native\cairn-sim.lock pins no commit.' }
if ($lock.repository -notmatch 'github\.com[/:]([^/]+/[^/]+?)(\.git)?$') { throw "Not a GitHub repository: $($lock.repository)" }
$repo = $Matches[1]
$commit = $lock.commit

$runs = gh run list -R $repo --workflow cairn-sim-native.yml --commit $commit --status success --json databaseId,headBranch --limit 1 | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'gh run list failed (is gh installed and signed in?)' }
if (-not $runs) { throw "No successful cairn-sim-native run in $repo for $commit (push a cairn/* branch at that commit)." }
$run = $runs[0].databaseId
Write-Host "Run $run ($($runs[0].headBranch)) for engine $commit"

$files = @{ 'win-x64' = 'cairn_sim.dll'; 'linux-x64' = 'libcairn_sim.so'; 'osx-universal' = 'libcairn_sim.dylib' }
foreach ($p in $Platform) {
    $tmp = Join-Path $root ".scratch\cairn-sim-$p"
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    gh run download $run -R $repo -n "cairn-sim-$commit-$p" -D $tmp
    if ($LASTEXITCODE -ne 0) { throw "Artifact cairn-sim-$commit-$p not downloadable (expired? re-run the workflow)." }
    $got = (Get-Content -LiteralPath (Join-Path $tmp 'commit.txt') -Raw).Trim()
    if ($got -ne $commit) { throw "Artifact for $p says commit $got, the lock pins $commit." }
    $out = Join-Path $root "native\$p"
    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item -LiteralPath (Join-Path $tmp $files[$p]), (Join-Path $tmp 'commit.txt') -Destination $out -Force
    Remove-Item -LiteralPath $tmp -Recurse -Force
    Write-Host "Fetched: $(Join-Path $out $files[$p])"
}
