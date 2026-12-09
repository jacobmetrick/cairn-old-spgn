<#
Builds Cairn Recorder and runs its tests against every game build in the builds folder, all at once, and prints
one line per game. Run it before merging to main (T0 in sts2-envs\TESTING.md): a change can compile for the newest
game and break an older one. Modelled on cairn-playback's tools\check-all-targets.ps1.

Each game build (v0.111.0, v0.113.1, v0.114.0, ...) is checked with the target build.ps1 would pick for it: the newest
in GameVersions.props at or below its version, so v0.114.0 is checked as v0113. Per game: `dotnet build` of the mod
for that target (nothing is packaged, copied to content\ or installed), then `dotnet test` of tests\CairnRecorder.Tests
against that game's assemblies. Never the Steam install.

  powershell -ExecutionPolicy Bypass -File tools\check-all-targets.ps1 [-BuildsPath DIR] [-Games v0.111.0,v0.114.0]

BuildsPath defaults to $env:STS2_BUILDS, else sts2-envs\builds beside the main checkout. Exit code 1 if any game fails,
or if a target in GameVersions.props has no game build to check it with.
#>
param(
    [string]$BuildsPath,
    [string[]]$Games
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
$targets = [ordered]@{}
foreach ($v in $versions.Split(';') | ForEach-Object { $_.Trim() } | Where-Object { $_ }) { $targets['v' + $v.Replace('.', '')] = [version]$v }

# Every game build with its matching target; builds older than the oldest target are not supported and are left out.
$checks = Get-ChildItem -LiteralPath $BuildsPath -Directory |
    Where-Object { $_.Name -match '^v\d+\.\d+\.\d+$' -and (Test-Path (Join-Path $_.FullName 'data_sts2_windows_x86_64\sts2.dll')) } |
    Sort-Object { [version]$_.Name.Substring(1) } |
    ForEach-Object {
        $v = [version]$_.Name.Substring(1)
        $minor = [version]"$($v.Major).$($v.Minor)"
        $target = @($targets.Keys | Where-Object { $targets[$_] -le $minor })[-1]
        if ($target) { [pscustomobject]@{ Game = $_; Target = $target } }
    }

$failed = $false
foreach ($target in $targets.Keys) {
    if (-not ($checks | Where-Object Target -eq $target)) {
        Write-Host ("{0,-6} MISSING  no game build for {0} (v{1}.x) in {2}" -f $target, $targets[$target], $BuildsPath)
        $failed = $true
    }
}

# One job per game, all at once: each builds into its own git-ignored folder (v0.113.1 and v0.114.0 share a target, so
# one shared bin/obj would rebuild everything on every switch), and most of a check's time is dotnet's own start-up.
$check1 = {
    param($root, $gameDir, $target, $log)
    $artifacts = Join-Path $root "artifacts\check\$(Split-Path $gameDir -Leaf)"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & dotnet build (Join-Path $root 'src\CairnRecorder\CairnRecorder.csproj') -c Release -v q --nologo `
        --artifacts-path $artifacts "-p:Sts2Path=$gameDir" "-p:GameTarget=$target" *> $log
    $code = $LASTEXITCODE
    if ($code -eq 0) {
        & dotnet test (Join-Path $root 'tests\CairnRecorder.Tests') -c Release -v q --nologo `
            --artifacts-path $artifacts "-p:Sts2Path=$gameDir" "-p:GameTarget=$target" *>> $log
        $code = $LASTEXITCODE
    }
    [pscustomobject]@{ Code = $code; Seconds = $watch.Elapsed.TotalSeconds }
}

$total = [Diagnostics.Stopwatch]::StartNew()
$runs = foreach ($check in $checks) {
    if ($Games -and $Games -notcontains $check.Game.Name) { continue }
    $log = Join-Path ([IO.Path]::GetTempPath()) "cairn-recorder-check-$($check.Game.Name)-$PID.log"
    [pscustomobject]@{
        Check = $check
        Log   = $log
        Job   = Start-Job -ScriptBlock $check1 -ArgumentList $root, $check.Game.FullName, $check.Target, $log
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
    Write-Host ("{0,-6} {1,-8} {2} on {3} ({4:n0} s)" -f $run.Check.Target, $status, $counts, $run.Check.Game.Name, $result.Seconds)
    if ($code -ne 0) {
        # Only the errors and failed tests, not the whole log.
        $text -split "`r?`n" | Where-Object { $_ -match ' error |^\s+Failed |\[FAIL\]\s*$' } | Select-Object -Unique -First 15 |
            ForEach-Object { Write-Host "         $($_.Trim())" }
        Write-Host "         full log: $($run.Log)"
    }
}
Write-Host ("all targets: {0} ({1:n0} s)" -f $(if ($failed) { 'FAIL' } else { 'OK' }), $total.Elapsed.TotalSeconds)
exit $(if ($failed) { 1 } else { 0 })
