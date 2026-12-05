<#
.SYNOPSIS
  Build cairn_sim, Spire Mentor's engine as a native library, for seek by simulation (SimSeek.cs).

.DESCRIPTION
  Builds the cairn-sim crate of the Spire Mentor fork at the commit pinned in native\cairn-sim.lock, and copies the
  library to native\<rid>\, where build.ps1 picks it up for the package. Needs Rust (rustup; the fork pins its
  toolchain in rust-toolchain.toml). The profile is the fork's "pyext" (release with thin LTO, panic = "unwind", which
  the library's catch_unwind needs).

  Windows x64 builds cairn_sim.dll. On Linux (libcairn_sim.so) and macOS (libcairn_sim.dylib) the same command works
  from PowerShell 7 with the native toolchain; nothing in the crate is Windows-only.

.PARAMETER EngineDir
  An existing checkout of the fork (its root, holding sts2-rs). Its HEAD is used as it is, and the lock file is
  updated to it, unless -KeepLock. Without it, the pinned commit is cloned into .scratch\spire-mentor.

.PARAMETER KeepLock
  With -EngineDir: build that checkout but leave native\cairn-sim.lock alone.
#>
param(
    [string]$EngineDir,
    [switch]$KeepLock
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$lockFile = Join-Path $root 'native\cairn-sim.lock'
$lock = @{}
foreach ($line in Get-Content -LiteralPath $lockFile) {
    if ($line -match '^\s*([a-z]+)\s*=\s*(.+?)\s*$') { $lock[$Matches[1]] = $Matches[2] }
}

if (-not $EngineDir) {
    if ($lock.commit -eq 'PENDING') { throw "native\cairn-sim.lock pins no commit yet: pass -EngineDir." }
    $EngineDir = Join-Path $root '.scratch\spire-mentor'
    if (-not (Test-Path (Join-Path $EngineDir '.git'))) {
        git clone -q --filter=blob:none $lock.repository $EngineDir
        if ($LASTEXITCODE -ne 0) { throw "clone of $($lock.repository) failed" }
    }
    git -C $EngineDir fetch -q origin
    git -C $EngineDir checkout -q --detach $lock.commit
    if ($LASTEXITCODE -ne 0) { throw "commit $($lock.commit) not found in $($lock.repository)" }
}
$EngineDir = (Resolve-Path $EngineDir).Path
$commit = (git -C $EngineDir rev-parse HEAD).Trim()
$dirty = git -C $EngineDir status --porcelain -- sts2-rs
if ($dirty) { Write-Warning "$EngineDir has uncommitted changes in sts2-rs; the library will not match commit $commit." }

$ws = Join-Path $EngineDir 'sts2-rs'
$env:CAIRN_SIM_COMMIT = $commit
# Windows PowerShell turns a native command's stderr (cargo's progress lines) into errors under 'Stop'.
$ErrorActionPreference = 'Continue'
cargo build --manifest-path (Join-Path $ws 'Cargo.toml') -p cairn-sim --lib --profile pyext 2>&1 | ForEach-Object { "$_" }
$cargoExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($cargoExit -ne 0) { throw "cargo build failed ($cargoExit)" }

if ($IsLinux) { $rid = 'linux-x64'; $file = 'libcairn_sim.so' }
elseif ($IsMacOS) { $rid = 'osx-arm64'; $file = 'libcairn_sim.dylib' }
else { $rid = 'win-x64'; $file = 'cairn_sim.dll' }
$target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $ws 'target' }
$built = Join-Path $target "pyext\$file"
$out = Join-Path $root "native\$rid"
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item -LiteralPath $built -Destination $out -Force
Set-Content -LiteralPath (Join-Path $out 'commit.txt') -Value $commit -Encoding ascii

if (-not $KeepLock -and $lock.commit -ne $commit) {
    [IO.File]::WriteAllLines($lockFile, [string[]]((Get-Content -LiteralPath $lockFile) -replace "^commit=.*$", "commit=$commit"))
    Write-Host "native\cairn-sim.lock now pins $commit"
}
Write-Host "Built: $(Join-Path $out $file) (engine $commit)"
