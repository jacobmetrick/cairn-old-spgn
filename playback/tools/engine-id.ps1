<#
.SYNOPSIS
  Which engine the cairn_sim library should come from: dot-source it and call Get-EngineId.

.DESCRIPTION
  In the Cairn monorepo the engine is the subtree at engine/ (squashed from the Spire Mentor fork, docs\ENGINE-SUBTREE.md).
  native\cairn-sim.lock names the fork commit engine/ was last synced to (commit=) and that commit's tree (tree=).
  While engine/ is unchanged since that sync, the engine is that fork commit, so a library from the fork's CI
  (tools\fetch-cairn-sim.ps1) and one built here (tools\build-cairn-sim.ps1) are the same engine and both say
  commit.txt = the fork commit. Once engine/ changes in the monorepo, the engine is named by its tree,
  engine-tree-<12 hex> (plus -dirty for uncommitted changes under engine\sts2-rs), and only a local build matches it.

  Outside the monorepo (no engine\sts2-rs beside playback\), the lock's commit is the engine, as before.

  Returns @{ Id; EngineDir (or $null); Lock (hashtable); InMonorepo (bool) }.
#>
function Get-EngineId([string]$PlaybackRoot) {
    $lockFile = Join-Path $PlaybackRoot 'native\cairn-sim.lock'
    $lock = @{}
    foreach ($line in Get-Content -LiteralPath $lockFile) {
        if ($line -match '^\s*([a-z]+)\s*=\s*(.+?)\s*$') { $lock[$Matches[1]] = $Matches[2] }
    }
    $engineDir = Join-Path (Split-Path $PlaybackRoot -Parent) 'engine'
    if (-not (Test-Path -LiteralPath (Join-Path $engineDir 'sts2-rs\Cargo.toml'))) {
        return @{ Id = $lock.commit; EngineDir = $null; Lock = $lock; InMonorepo = $false }
    }
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try {
        $tree = "$(git -C $engineDir rev-parse HEAD:engine 2>$null)".Trim()
        $dirty = @(git -C $engineDir status --porcelain -- sts2-rs 2>$null).Count -gt 0
    } finally { $ErrorActionPreference = $prev }
    $id = if ($tree -and $tree -eq $lock.tree -and -not $dirty) { $lock.commit }
          else { "engine-tree-$($tree.Substring(0, [Math]::Min(12, $tree.Length)))$(if ($dirty) { '-dirty' })" }
    @{ Id = $id; EngineDir = (Resolve-Path -LiteralPath $engineDir).Path; Lock = $lock; InMonorepo = $true }
}
