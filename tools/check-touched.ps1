<#
The monorepo's T0 (sts2-envs\TESTING.md): runs the fast check of every component a change touches, and only those.

  recorder\  -> recorder\tools\check-all-targets.ps1   (every game build in sts2-envs\builds)
  playback\  -> playback\tools\check-all-targets.ps1   (every game target; includes SpecVectorTests on spec\vectors)
  spec\      -> spec\tools\check-vectors.ps1           (regenerate the vectors, then playback's reader over them)
  engine\    -> cargo nextest run -p <touched crates> and cargo test --doc -p <same>, in engine\sts2-rs
  tape-convert\ (or playback\, whose sources it compiles) -> dotnet build tape-convert against the newest game build

The change is Base..Head (default: origin/main..HEAD), plus uncommitted changes when Head is HEAD. The checks run on
the working tree, so commit everything first. -All runs every check; for the engine that is the cairn-sim crate
(the one Playback uses) unless -AllCrates, which tests every crate in engine\sts2-rs (slow). The root
.githooks\pre-push calls this on a push to main (git config core.hooksPath .githooks turns it on).

  powershell -ExecutionPolicy Bypass -File tools\check-touched.ps1 [-Base REF] [-Head REF] [-All [-AllCrates]] [-List]

-List prints what would run and runs nothing. Exit code 1 if any check fails.
#>
param(
    [string]$Base = 'origin/main',
    [string]$Head = 'HEAD',
    [switch]$All,
    [switch]$AllCrates,
    [switch]$List
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$total = [Diagnostics.Stopwatch]::StartNew()

$prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
$files = @()
if (-not $All) {
    $range = $Base
    if (-not (git -C $root rev-parse -q --verify "$Base^{commit}" 2>$null)) {
        # No such base (no origin yet, as before the first push): every component, the engine as cairn-sim only.
        Write-Host "check-touched: no $Base; checking every component (engine: cairn-sim)"
        $All = $true
    } else {
        $mb = (git -C $root merge-base $Base $Head 2>$null)
        if ($mb) { $range = $mb.Trim() }
        $files = @(git -C $root diff --name-only $range $Head)
        if ($Head -eq 'HEAD') { $files += @(git -C $root status --porcelain | ForEach-Object { $_.Substring(3) -replace '^.* -> ', '' }) }
    }
}
$ErrorActionPreference = $prev
$files = @($files | Where-Object { $_ } | ForEach-Object { $_ -replace '\\', '/' } | Sort-Object -Unique)
$touched = { param($dir) $All -or [bool]($files | Where-Object { $_ -like "$dir/*" }) }

# Engine crates touched: engine/sts2-rs/crates/<dir>/ -> the package name in its Cargo.toml.
$crates = @()
if (& $touched 'engine/sts2-rs') {
    $dirs = if ($AllCrates) { Get-ChildItem (Join-Path $root 'engine\sts2-rs\crates') -Directory | ForEach-Object Name }
            elseif ($All) { 'cairn-sim' }
            else { $files | Where-Object { $_ -match '^engine/sts2-rs/crates/([^/]+)/' } | ForEach-Object { ($_ -split '/')[3] } | Sort-Object -Unique }
    $crates = @($dirs | ForEach-Object {
        $toml = Join-Path $root "engine\sts2-rs\crates\$_\Cargo.toml"
        if (Test-Path $toml) { ((Get-Content $toml) -match '^name\s*=' | Select-Object -First 1) -replace '^name\s*=\s*"([^"]+)".*', '$1' } })
}

$checks = [ordered]@{}
if (& $touched 'recorder') { $checks.recorder = Join-Path $root 'recorder\tools\check-all-targets.ps1' }
if (& $touched 'playback') { $checks.playback = Join-Path $root 'playback\tools\check-all-targets.ps1' }
if (& $touched 'spec') { $checks.spec = Join-Path $root 'spec\tools\check-vectors.ps1' }
if ($crates.Count) { $checks.engine = "cargo nextest + doc tests: $($crates -join ', ')" }
if ((& $touched 'tape-convert') -or (& $touched 'playback')) { $checks.'tape-convert' = 'dotnet build tape-convert (newest game build)' }

if (-not $checks.Count) { Write-Host 'check-touched: no component touched; nothing to check'; exit 0 }
if ($List) { $checks.GetEnumerator() | ForEach-Object { Write-Host ("{0,-9} {1}" -f $_.Key, $_.Value) }; exit 0 }

$failed = @()
foreach ($name in $checks.Keys) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "== $name"
    if ($name -eq 'engine') {
        $pargs = @($crates | ForEach-Object { '-p', $_ })
        Push-Location (Join-Path $root 'engine\sts2-rs')
        $ErrorActionPreference = 'Continue'
        try {
            & cargo nextest run @pargs 2>&1 | ForEach-Object { "$_" } | Select-Object -Last 15
            $a = $LASTEXITCODE
            & cargo test --doc @pargs 2>&1 | ForEach-Object { "$_" } | Select-Object -Last 5
            $b = $LASTEXITCODE
        } finally { $ErrorActionPreference = 'Stop'; Pop-Location }
        $code = if ($a -eq 0 -and $b -eq 0) { 0 } else { 1 }
    } elseif ($name -eq 'tape-convert') {
        # The newest game copy in sts2-envs\builds (beside the main checkout), as the other checks find it.
        $builds = $env:STS2_BUILDS
        if (-not $builds) {
            $common = (git -C $root rev-parse --path-format=absolute --git-common-dir).Trim()
            $builds = Join-Path (Split-Path (Split-Path $common -Parent) -Parent) 'sts2-envs\builds'
        }
        $game = Get-ChildItem -LiteralPath $builds -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^v\d+\.\d+\.\d+$' -and (Test-Path (Join-Path $_.FullName 'data_sts2_windows_x86_64\sts2.dll')) } |
            Sort-Object { [version]$_.Name.Substring(1) } | Select-Object -Last 1
        if (-not $game) { Write-Host "no game build in $builds"; $code = 1 }
        else {
            $out = Join-Path ([IO.Path]::GetTempPath()) "cairn-check-tape-convert-$PID"
            & dotnet build (Join-Path $root 'tape-convert') -c Release -v q --nologo -o $out "-p:Sts2Path=$($game.FullName)" 2>&1 |
                ForEach-Object { "$_" } | Select-Object -Last 3
            $code = $LASTEXITCODE
        }
    } else {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $checks[$name]
        $code = $LASTEXITCODE
    }
    $status = if ($code -eq 0) { 'OK' } else { $failed += $name; 'FAIL' }
    Write-Host ("== {0} {1} ({2:n0} s)" -f $name, $status, $watch.Elapsed.TotalSeconds)
}
Write-Host ("check-touched: {0} ({1:n0} s){2}" -f $(if ($failed) { 'FAIL' } else { 'OK' }), $total.Elapsed.TotalSeconds,
    $(if ($failed) { ": $($failed -join ', ')" }))
exit $(if ($failed) { 1 } else { 0 })
