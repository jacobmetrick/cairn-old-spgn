<#
.SYNOPSIS
  Build cairn_sim, Spire Mentor's engine as a native library, for seek by simulation (SimSeek.cs).

.DESCRIPTION
  Builds the cairn-sim crate of the Spire Mentor fork at the commit pinned in native\cairn-sim.lock, and copies the
  library to native\<rid>\, where build.ps1 picks it up for the package. Needs Rust (rustup; the fork pins its
  toolchain in rust-toolchain.toml). The profile is the fork's "pyext" (release with thin LTO, panic = "unwind", which
  the library's catch_unwind needs).

  Windows x64 links the C runtime statically (-C target-feature=+crt-static, for an explicit --target
  x86_64-pc-windows-msvc), so cairn_sim.dll imports only system DLLs (KERNEL32, ntdll, bcryptprimitives,
  api-ms-win-core-synch) and loads on a PC without the Visual C++ redistributable, which the game does not ship.
  The flag is set for this build only (CARGO_ENCODED_RUSTFLAGS); with an explicit --target it reaches neither build
  scripts nor proc macros, and the output lands in target\x86_64-pc-windows-msvc\pyext, apart from the workspace's
  own builds (the sts2-py Python module keeps the dynamic runtime). The fork's CI builds the same DLL
  (cairn-sim-<commit>-win-x64), which tools\fetch-cairn-sim.ps1 fetches; either works for a release.

  Windows x64 builds cairn_sim.dll. Releases may take it, and take the Linux and macOS libraries, from the fork's CI
  (tools\fetch-cairn-sim.ps1: glibc 2.28, universal dylib, load-checked; docs\NATIVE-PLATFORMS.md). This command
  still works from PowerShell 7 on Linux (libcairn_sim.so, linked against that machine's glibc) and on macOS
  (libcairn_sim.dylib, arm64 + x86_64 joined with lipo; not run here); nothing in the crate is Windows-only.

  In the Cairn monorepo (default): builds the engine in ..\engine, this checkout's own copy (docs\ENGINE-SUBTREE.md),
  and names it as tools\engine-id.ps1 says: the fork commit in native\cairn-sim.lock while engine\ is unchanged since
  the last sync (so the fork's CI library is the same engine), else engine-tree-<hash>. The lock is not changed.

.PARAMETER EngineDir
  An existing checkout of the fork (its root, holding sts2-rs). Its HEAD is used as it is, and the lock file is
  updated to it, unless -KeepLock. Without it: the monorepo's engine\, or outside the monorepo the pinned commit
  cloned into .scratch\spire-mentor.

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
. (Join-Path $PSScriptRoot 'engine-id.ps1')
$engine = Get-EngineId $root
$lock = $engine.Lock
$monorepoCommit = $null
if (-not $EngineDir -and $engine.InMonorepo) {
    $EngineDir = $engine.EngineDir
    $monorepoCommit = $engine.Id
    $KeepLock = $true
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
if ($monorepoCommit) {
    $commit = $monorepoCommit
    if ($commit -ne $lock.commit) {
        Write-Warning "engine\ differs from fork commit $($lock.commit) (native\cairn-sim.lock); this library is $commit."
    }
} else {
    $commit = (git -C $EngineDir rev-parse HEAD).Trim()
    $dirty = git -C $EngineDir status --porcelain -- sts2-rs
    if ($dirty) { Write-Warning "$EngineDir has uncommitted changes in sts2-rs; the library will not match commit $commit." }
}

$ws = Join-Path $EngineDir 'sts2-rs'
$env:CAIRN_SIM_COMMIT = $commit
# Windows PowerShell turns a native command's stderr (cargo's progress lines) into errors under 'Stop'.
$target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $ws 'target' }
if ($IsLinux) { $rid = 'linux-x64'; $file = 'libcairn_sim.so' }
elseif ($IsMacOS) { $rid = 'osx-universal'; $file = 'libcairn_sim.dylib' }
else { $rid = 'win-x64'; $file = 'cairn_sim.dll' }
# macOS: both architectures, joined with lipo below (the game may run natively on Apple Silicon or under Rosetta).
$triples = if ($IsMacOS) { @('aarch64-apple-darwin', 'x86_64-apple-darwin') } elseif ($IsLinux) { @('') } else { @('x86_64-pc-windows-msvc') }
# Windows: the static C runtime (no VCRUNTIME140.dll or api-ms-win-crt-* imports). Replaces any RUSTFLAGS for this build.
$savedFlags = $env:CARGO_ENCODED_RUSTFLAGS
if (-not ($IsLinux -or $IsMacOS)) { $env:CARGO_ENCODED_RUSTFLAGS = "-C$([char]0x1f)target-feature=+crt-static" }
$ErrorActionPreference = 'Continue'
$cargoExit = 0
foreach ($t in $triples) {
    $targetArgs = if ($t) { @('--target', $t) } else { @() }
    cargo build --manifest-path (Join-Path $ws 'Cargo.toml') -p cairn-sim --lib --profile pyext @targetArgs 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { $cargoExit = $LASTEXITCODE; break }
}
$ErrorActionPreference = 'Stop'
$env:CARGO_ENCODED_RUSTFLAGS = $savedFlags
if ($cargoExit -ne 0) { throw "cargo build failed ($cargoExit)" }

$built = if ($IsLinux -or $IsMacOS) { Join-Path $target "pyext\$file" } else { Join-Path $target "x86_64-pc-windows-msvc\pyext\$file" }
if ($IsMacOS) {
    New-Item -ItemType Directory -Force (Split-Path $built) | Out-Null
    lipo -create -output $built @($triples | ForEach-Object { Join-Path $target "$_/pyext/$file" })
    if ($LASTEXITCODE -ne 0) { throw 'lipo failed' }
}
$out = Join-Path $root "native\$rid"
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item -LiteralPath $built -Destination $out -Force
Set-Content -LiteralPath (Join-Path $out 'commit.txt') -Value $commit -Encoding ascii

if (-not $KeepLock -and $lock.commit -ne $commit) {
    [IO.File]::WriteAllLines($lockFile, [string[]]((Get-Content -LiteralPath $lockFile) -replace "^commit=.*$", "commit=$commit"))
    Write-Host "native\cairn-sim.lock now pins $commit"
}
Write-Host "Built: $(Join-Path $out $file) (engine $commit)"
