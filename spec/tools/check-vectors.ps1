<#
The spec's fast check (T0 in sts2-envs\TESTING.md). Run it before merging to main.

1. Regenerates the golden vectors with tools/spgn-dump and fails if they differ from what is committed (git diff
   --exit-code vectors, plus any new untracked file there). The output is deterministic, so a diff means Vectors.cs
   or the dumper changed and the vectors were not regenerated and committed with it.
2. Reads every vector with Cairn Playback's reader (its SpecVectorTests: CRC validity, record count, each record's
   kind and anchor against the .json; bad-crc must fail) from the monorepo's playback\ beside spec\ (the same checkout
   or worktree), against a game build in sts2-envs\builds beside the main checkout. It reads this checkout's vectors
   (SPGN_SPEC_VECTORS) and builds into its own folder under %TEMP%, so playback\ is not touched. -NoPlayback skips it;
   a missing playback\ or game build skips it with a note.

  powershell -ExecutionPolicy Bypass -File tools\check-vectors.ps1 [-NoPlayback] [-PlaybackPath DIR] [-BuildsPath DIR]

Exit code 1 if a vector changed or Playback's reader disagrees.
#>
param(
    [switch]$NoPlayback,
    [string]$PlaybackPath,
    [string]$BuildsPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$total = [Diagnostics.Stopwatch]::StartNew()
$failed = $false

# The folder holding the main checkout (a worktree's git common dir is <main>\.git).
$common = (git -C $root rev-parse --path-format=absolute --git-common-dir).Trim()
$beside = Split-Path (Split-Path $common -Parent) -Parent

# 1. Regenerate and compare.
$watch = [Diagnostics.Stopwatch]::StartNew()
$vectors = Join-Path $root 'vectors'
$log = Join-Path ([IO.Path]::GetTempPath()) "spgn-check-vectors-$PID.log"
& dotnet run --project (Join-Path $root 'tools\spgn-dump') -c Release -- vectors $vectors *> $log
if ($LASTEXITCODE -ne 0) {
    Write-Host "vectors  FAIL     spgn-dump failed ($($watch.Elapsed.TotalSeconds.ToString('n0')) s); log: $log"
    $failed = $true
} else {
    & git -C $root diff --quiet --exit-code -- vectors
    $changed = $LASTEXITCODE -ne 0
    $untracked = @(git -C $root ls-files --others --exclude-standard -- vectors)
    if ($changed -or $untracked.Count -gt 0) {
        Write-Host ("vectors  FAIL     regenerated vectors differ from the committed ones ({0:n0} s):" -f $watch.Elapsed.TotalSeconds)
        git -C $root -c core.safecrlf=false diff --stat -- vectors | ForEach-Object { Write-Host "         $_" }
        $untracked | ForEach-Object { Write-Host "         new: $_" }
        Write-Host '         commit the regenerated vectors with the change that made them, or undo it'
        $failed = $true
    } else {
        $count = @(Get-ChildItem -LiteralPath $vectors -Filter *.spgn).Count
        Write-Host ("vectors  OK       {0} vectors regenerated, no diff ({1:n0} s)" -f $count, $watch.Elapsed.TotalSeconds)
    }
}

# 2. Playback's reader over every vector.
if (-not $NoPlayback) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    # Playback in this same checkout or worktree (the monorepo's playback\), so the spec and its reader are one commit.
    if (-not $PlaybackPath) { $PlaybackPath = Join-Path (Split-Path $root -Parent) 'playback' }
    if (-not $BuildsPath) { $BuildsPath = $env:STS2_BUILDS }
    if (-not $BuildsPath) { $BuildsPath = Join-Path $beside 'sts2-envs\builds' }
    $tests = Join-Path $PlaybackPath 'tests\CairnPlayback.Tests'
    $game = if (Test-Path -LiteralPath $BuildsPath) {
        Get-ChildItem -LiteralPath $BuildsPath -Directory |
            Where-Object { $_.Name -match '^v\d+\.\d+\.\d+$' -and (Test-Path (Join-Path $_.FullName 'data_sts2_windows_x86_64\sts2.dll')) } |
            Sort-Object { [version]$_.Name.Substring(1) } | Select-Object -Last 1
    }
    if (-not (Test-Path -LiteralPath $tests)) {
        Write-Host "playback SKIPPED  no cairn-playback checkout at $PlaybackPath"
    } elseif (-not $game) {
        Write-Host "playback SKIPPED  no game build in $BuildsPath"
    } else {
        $artifacts = Join-Path ([IO.Path]::GetTempPath()) 'spgn-check-vectors-playback'
        $env:SPGN_SPEC_VECTORS = $vectors
        & dotnet test $tests -c Release -v q --nologo --artifacts-path $artifacts "-p:Sts2Path=$($game.FullName)" `
            --filter 'FullyQualifiedName~SpecVectorTests' *> $log
        $code = $LASTEXITCODE
        Remove-Item Env:SPGN_SPEC_VECTORS
        $text = Get-Content -LiteralPath $log -Raw
        $summary = [regex]::Matches($text, '(?m)(Passed|Failed)!\s+-\s+Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+)') |
            Select-Object -Last 1
        $counts = if ($summary) { "failed $($summary.Groups[2].Value), passed $($summary.Groups[3].Value), skipped $($summary.Groups[4].Value)" }
                  else { 'build failed' }
        # Zero tests run means Playback has no SpecVectorTests yet, which is not a pass.
        if ($summary -and [int]$summary.Groups[3].Value -eq 0) { $code = 1; $counts += ' (no SpecVectorTests ran)' }
        $status = if ($code -eq 0) { 'OK' } else { 'FAIL'; $failed = $true }
        Write-Host ("playback {0,-8} {1}, reader of {2} on {3} ({4:n0} s)" -f $status, $counts, (Split-Path $PlaybackPath -Leaf), $game.Name, $watch.Elapsed.TotalSeconds)
        if ($code -ne 0) {
            $text -split "`r?`n" | Where-Object { $_ -match ' error |^\s+Failed |Assert' } | Select-Object -Unique -First 15 |
                ForEach-Object { Write-Host "         $($_.Trim())" }
            Write-Host "         full log: $log"
        }
    }
}

Write-Host ("check-vectors: {0} ({1:n0} s)" -f $(if ($failed) { 'FAIL' } else { 'OK' }), $total.Elapsed.TotalSeconds)
exit $(if ($failed) { 1 } else { 0 })
