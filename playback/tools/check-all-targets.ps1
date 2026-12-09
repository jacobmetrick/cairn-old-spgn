<#
Builds Cairn Playback and runs its tests for every game build in GameVersions.props, all at once, and prints one
line per target. Run it before merging to main: a change can compile for the newest game and break an older target.
Nothing is packaged or installed; each target compiles against a copy of that game build (sts2-envs builds folder:
v0.111.0, v0.113.1, v0.114.0, ...), never the Steam install.

  powershell -ExecutionPolicy Bypass -File tools\check-all-targets.ps1 [-BuildsPath DIR] [-Targets v0111,v0114]

BuildsPath defaults to $env:STS2_BUILDS, else sts2-envs\builds beside the main checkout. Exit code 1 if any target
fails or has no game build.
#>
param(
    [string]$BuildsPath,
    [string[]]$Targets
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

if (-not $BuildsPath) { $BuildsPath = $env:STS2_BUILDS }
if (-not $BuildsPath) {
    # The main checkout (a worktree's git common dir is <main>\.git), then its sibling sts2-envs.
    $common = (git -C $root rev-parse --path-format=absolute --git-common-dir).Trim()
    $BuildsPath = Join-Path (Split-Path (Split-Path $common -Parent) -Parent) 'sts2-envs\builds'
}
if (-not (Test-Path -LiteralPath $BuildsPath)) { throw "No game builds folder at $BuildsPath (pass -BuildsPath or set STS2_BUILDS)." }

$versions = ([xml](Get-Content -LiteralPath (Join-Path $root 'GameVersions.props') -Raw)).Project.PropertyGroup |
    ForEach-Object { $_.Sts2GameVersions } | Where-Object { $_ } | Select-Object -First 1
$all = $versions.Split(';') | ForEach-Object { $_.Trim() } | Where-Object { $_ }

$failed = $false
$total = [Diagnostics.Stopwatch]::StartNew()
$tests = Join-Path $root 'tests\CairnPlayback.Tests'

# Restore once (the packages are the same for every target), then test every target at once: each target builds into
# its own bin and obj folders (GameVersions.props), and most of a check's time is the build and dotnet's start-up.
$restoreLog = Join-Path ([IO.Path]::GetTempPath()) "cairn-check-restore-$PID.log"
& dotnet restore $tests -v q --nologo *> $restoreLog
if ($LASTEXITCODE -ne 0) { Write-Host "restore failed; log: $restoreLog"; exit 1 }

$check1 = {
    param($tests, $gameDir, $target, $log)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & dotnet test $tests -c Release -v q --nologo --no-restore "-p:Sts2Path=$gameDir" "-p:GameTarget=$target" *> $log
    [pscustomobject]@{ Code = $LASTEXITCODE; Seconds = $watch.Elapsed.TotalSeconds }
}
$runs = foreach ($version in $all) {
    $target = 'v' + $version.Replace('.', '')
    if ($Targets -and $Targets -notcontains $target) { continue }
    # The newest patch of that build in the folder (v0.113.1 for 0.113).
    $game = Get-ChildItem -LiteralPath $BuildsPath -Directory |
        Where-Object { $_.Name -like "v$version.*" -and (Test-Path (Join-Path $_.FullName 'data_sts2_windows_x86_64\sts2.dll')) } |
        Sort-Object { [version]$_.Name.Substring(1) } | Select-Object -Last 1
    if (-not $game) {
        Write-Host ("{0,-6} MISSING  no v{1}.x game build in {2}" -f $target, $version, $BuildsPath)
        $failed = $true
        continue
    }
    $log = Join-Path ([IO.Path]::GetTempPath()) "cairn-check-$target-$PID.log"
    [pscustomobject]@{
        Target = $target; Game = $game; Log = $log
        Job = Start-Job -ScriptBlock $check1 -ArgumentList $tests, $game.FullName, $target, $log
    }
}
foreach ($run in $runs) {
    $result = Receive-Job -Job $run.Job -Wait
    # Not -AutoRemoveJob: in Windows PowerShell 5.1 it can fail with "cannot remove the job" while the job is still
    # shutting down, which aborted a run whose tests had passed. A job that cannot be removed is harmless here.
    try { Remove-Job -Job $run.Job -Force -ErrorAction Stop } catch { }
    $code = if ($result) { $result.Code } else { 1 }
    $text = if (Test-Path -LiteralPath $run.Log) { Get-Content -LiteralPath $run.Log -Raw } else { '' }
    $summary = [regex]::Matches($text, '(?m)(Passed|Failed)!\s+-\s+Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+)') |
        Select-Object -Last 1
    $counts = if ($summary) { "failed $($summary.Groups[2].Value), passed $($summary.Groups[3].Value), skipped $($summary.Groups[4].Value)" }
              else { 'build failed' }
    $status = if ($code -eq 0) { 'OK' } else { 'FAIL'; $failed = $true }
    Write-Host ("{0,-6} {1,-8} {2} on {3} ({4:n0} s)" -f $run.Target, $status, $counts, $run.Game.Name, $result.Seconds)
    if ($code -ne 0) {
        # Only the errors and failed tests, not the whole log.
        $text -split "`r?`n" | Where-Object { $_ -match ' error |^\s+Failed |\[FAIL\]\s*$' } | Select-Object -Unique -First 15 |
            ForEach-Object { Write-Host "         $($_.Trim())" }
        Write-Host "         full log: $($run.Log)"
    }
}
Write-Host ("all targets: {0} ({1:n0} s)" -f $(if ($failed) { 'FAIL' } else { 'OK' }), $total.Elapsed.TotalSeconds)
exit $(if ($failed) { 1 } else { 0 })
