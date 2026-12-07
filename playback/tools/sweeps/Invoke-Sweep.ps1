<#
.SYNOPSIS
Runs a combat-loader, step-back or Back sweep in one sts2-envs environment, headless and muted, and summarizes it
against the baseline in tools\sweeps\baselines. Start it through sts2-envs: .\sts2env.ps1 sweep ENV -Kind KIND.

.DESCRIPTION
Kinds (docs/UNDO-VIA-SIMULATOR.md section 8):
  loader    One replay per fight room of 0VSKKWZQY9D2, ER0ZY92QYFGU and LHDBKP9JATAT (89 start files), each jumping
            by an engine load to its fight's middle decision, with the load guard, and playing on to the next room
            (--cairn-measure-undo-load-jump=mid -notrials -guard). Row per room: jumped, checksum-equal at the target,
            clean to the room's end.
  stepback  19 rooms, two passes: 15 Backs after 8 fight decisions, and 8 Backs from the room's last reward
            decision (--cairn-measure-stepback[-from-rewards]); then on to the next room. Row per room and pass.
  back      The cases of back-cases.tsv: --cairn-check-back on a whole tape, then to its end. Row per case.

Inputs (git-ignored copies, never the originals): sts2-envs\regression\tapes\sweeps\loader-rooms (the 89 start files
and full\ with the three tapes), stepback-rooms (19 start files and full\), loader-more and loader-v0111 (section
8.20's rooms). Each set holds undo-load-ref.tsv: the game's state checksum at every combat decision of its tapes in a
normal replay (the combat dumps of section 8.8), which the loader and step back compare against.

The environment's tapes folder is replaced by the sweep's inputs, so give the sweep an environment of its own (made
with .\sts2env.ps1 new NAME -Lean -ModsFrom DIR holding the CairnPlayback build to test). Its game must not be running.
Results: ENV\results\sweep\SET-TIME\ (rows.tsv, summary.txt, and the check's own files). Exit code 1 when a row is
worse than the baseline's.

-Trials (loader only): instead of the jump, load every later decision of that fight and compare it with the
reference (section 8.22's o111-trials). A row then has a trial count and how many trials were checksum-equal. The
baseline is baselines\SET-trials.tsv, and only its rooms run unless -Only is given. A row whose rate of equal trials
falls is worse; one whose rate rises is better.

  .\Invoke-Sweep.ps1 -Env NAME -Kind loader|stepback|back [-Set NAME] [-Trials] [-Sts2Envs DIR] [-Only PATTERN] [-Baseline FILE]
#>
param(
    [Parameter(Mandatory)][string]$Env,
    [Parameter(Mandatory)][ValidateSet('loader', 'stepback', 'back')][string]$Kind,
    # sts2-envs (default: beside the main checkout of this repository).
    [string]$Sts2Envs,
    # The sweep inputs (default: Sts2Envs\regression\tapes\sweeps).
    [string]$Inputs,
    # Only start files or case ids matching this wildcard (for a partial run; the baseline comparison lists the rest
    # as not run).
    [string]$Only = '*',
    # The input set, a folder of Inputs (default: loader-rooms for loader and back, stepback-rooms for stepback). Other
    # loader sets: loader-more (v0.114.0 rooms with a thief, an escape, a Gremlin Merc), loader-v0111 (v0.111.0 rooms:
    # The Hunt, selects the game settles, Shuriken and more; needs a v0.111.0 environment and a Playback built for it).
    [string]$Set,
    # The baseline to compare with (default: baselines\SET.tsv beside this script; back-cases.tsv for back).
    [string]$Baseline,
    # loader: run the trials too (every later decision of the fight loaded and compared), against SET-trials.tsv.
    [switch]$Trials,
    [int]$StallSeconds = 180
)
$ErrorActionPreference = 'Stop'

if (-not $Sts2Envs) {
    $common = (git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir).Trim()
    $Sts2Envs = Join-Path (Split-Path (Split-Path $common -Parent) -Parent) 'sts2-envs'
}
$sts2env = Join-Path $Sts2Envs 'sts2env.ps1'
if (-not (Test-Path $sts2env)) { throw "No sts2env.ps1 in $Sts2Envs (pass -Sts2Envs)." }
if (-not $Inputs) { $Inputs = Join-Path $Sts2Envs 'regression\tapes\sweeps' }
if (-not $Set) { $Set = @{ loader = 'loader-rooms'; stepback = 'stepback-rooms'; back = 'loader-rooms' }[$Kind] }
$setDir = Join-Path $Inputs $Set
if (-not (Test-Path $setDir)) { throw "No input set $setDir." }
if ($Trials -and $Kind -ne 'loader') { throw '-Trials is for -Kind loader only.' }
$setName = $(if ($Kind -eq 'back') { 'back-cases' } else { $Set }) + $(if ($Trials) { '-trials' } else { '' })
if (-not $Baseline) { $Baseline = Join-Path $PSScriptRoot "baselines\$setName.tsv" }
# With -Trials, only the rooms the baseline lists (a whole set's trials take long), unless -Only says otherwise.
$rooms = $null
if ($Trials -and $Only -eq '*' -and (Test-Path $Baseline)) {
    $rooms = @(Get-Content $Baseline | Where-Object { $_ -and -not $_.StartsWith('#') } | Select-Object -Skip 1 | ForEach-Object { ($_ -split "`t")[0] })
}
$envDir = Join-Path $Sts2Envs "envs\$Env"
if (-not (Test-Path (Join-Path $envDir 'env.json'))) { throw "No environment $Env in $Sts2Envs\envs (make one with sts2env.ps1 new)." }
$work = Join-Path $envDir 'host\AppData\Roaming\SlayTheSpire2\cairn-playback'
$tapes = Join-Path $envDir 'tapes'
$games = Join-Path $envDir 'results\game'

# Switches written in the work folder would be added to every launch, and a move table there replaces the mod's.
if (Test-Path (Join-Path $work 'undo-measure.txt')) { throw "$work\undo-measure.txt adds measurement switches to every launch; remove it first." }
if (Test-Path (Join-Path $work 'undo-load-moves.tsv')) { Write-Warning "$work\undo-load-moves.tsv replaces the mod's engine-moves.tsv in this environment." }

# The tapes folder holds the sweep's inputs only. One that holds anything else is not a sweep environment.
$marker = Join-Path $tapes '.sweep'
if ((Test-Path $tapes) -and -not (Test-Path $marker) -and (Get-ChildItem $tapes -Force | Select-Object -First 1)) {
    throw "$tapes holds tapes of its own; give the sweep an environment of its own."
}
function Set-Tapes([string[]]$files, [string]$full) {
    if (Test-Path $tapes) { Get-ChildItem $tapes -Force | Remove-Item -Recurse -Force }
    New-Item -ItemType Directory -Force $tapes | Out-Null
    Set-Content $marker "sweep inputs, replaced by Invoke-Sweep.ps1 on each run" -Encoding ascii
    foreach ($f in $files) { Copy-Item $f $tapes }
    if ($full) { Copy-Item -Recurse $full (Join-Path $tapes 'full') }
}

# One headless, muted check of the tapes folder. Returns the check and measurement files it wrote (one pair per launch:
# a stalled game is relaunched for what it hadn't finished).
function Invoke-Check([string[]]$flags) {
    $t0 = (Get-Date).AddSeconds(-1)
    & $sts2env check $Env -NoSim -StallSeconds $StallSeconds -PlaybackArgs $flags | Out-Host
    $new = @(Get-ChildItem $games -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $t0 })
    [pscustomobject]@{
        Checks   = @($new | Where-Object Name -like 'check-*.txt' | Sort-Object Name | ForEach-Object FullName)
        Measures = @($new | Where-Object Name -like 'undo-measure-*.tsv' | Sort-Object Name | ForEach-Object FullName)
    }
}

function Copy-Ref {
    $ref = Join-Path $setDir 'undo-load-ref.tsv'
    if (-not (Test-Path $ref)) { throw "No $ref (the reference checksums)." }
    New-Item -ItemType Directory -Force $work | Out-Null
    Copy-Item $ref $work
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $envDir "results\sweep\$setName-$stamp"
New-Item -ItemType Directory -Force $out | Out-Null
$sum = @()
$measure = @('--cairn-measure-undo', '--cairn-measure-undo-room')

switch ($Kind) {
    'loader' {
        $set = $setDir
        $starts = @(Get-ChildItem $set -Filter '*.cairnstart.json' | Where-Object Name -like $Only |
            Where-Object { -not $rooms -or $rooms -contains ($_.Name -replace '\.cairnstart\.json$', '') } | ForEach-Object FullName)
        if (-not $starts) { throw "No start files in $set for this run." }
        Set-Tapes $starts (Join-Path $set 'full')
        Copy-Ref
        # Trials load every later decision and restore the live state, then replay on without a jump (as section 8.22's
        # o111-trials): the jump is the plain loader sweep's job.
        $flags = if ($Trials) { @('--cairn-measure-undo-load', '--cairn-measure-undo-load-jump=none') }
                 else { @('--cairn-measure-undo-load', '--cairn-measure-undo-load-jump=mid', '--cairn-measure-undo-load-notrials', '--cairn-measure-undo-load-guard') }
        $r = Invoke-Check ($measure + $flags)
        if (-not $r.Checks) { throw 'The check wrote no results.' }
        foreach ($f in $r.Checks) { $sum += @('--check', $f) }
        foreach ($f in $r.Measures) { $sum += @('--measure', $f) }
        $files = $r.Checks + $r.Measures
    }
    'stepback' {
        $set = $setDir
        Set-Tapes @(Get-ChildItem $set -Filter '*.cairnstart.json' | Where-Object Name -like $Only | ForEach-Object FullName) (Join-Path $set 'full')
        Copy-Ref
        $files = @()
        $passes = [ordered]@{
            'in-fight' = @('--cairn-measure-stepback=15', '--cairn-measure-stepback-after=8')
            'rewards'  = @('--cairn-measure-stepback=8', '--cairn-measure-stepback-from-rewards')
        }
        foreach ($p in $passes.Keys) {
            $r = Invoke-Check ($measure + $passes[$p])
            if ($r.Checks.Count -ne $r.Measures.Count -or -not $r.Checks) { throw "Pass ${p}: $($r.Checks.Count) check file(s), $($r.Measures.Count) measurement file(s)." }
            for ($i = 0; $i -lt $r.Checks.Count; $i++) { $sum += @('--check', $r.Checks[$i], '--measure', $r.Measures[$i], '--pass', $p) }
            $files += $r.Checks + $r.Measures
        }
    }
    'back' {
        $full = Join-Path $setDir 'full'
        $cases = Get-Content (Join-Path $PSScriptRoot 'back-cases.tsv') | Where-Object { $_ -and -not $_.StartsWith('#') } |
            Select-Object -Skip 1 | ForEach-Object { $c = $_ -split "`t"; [pscustomobject]@{ Id = $c[0]; Tape = $c[1]; Back = $c[2]; Flags = $c[3] } } |
            Where-Object Id -like $Only
        $files = @()
        foreach ($c in $cases) {
            $tape = Get-ChildItem $full -Filter "$($c.Tape)*.spgn" | Select-Object -First 1
            if (-not $tape) { throw "No tape $($c.Tape) in $full." }
            Set-Tapes @($tape.FullName) $null
            $flags = @("--cairn-check-back=$($c.Back)") + @($c.Flags -split ' ' | Where-Object { $_ -and $_ -ne '-' })
            Write-Host "Case $($c.Id): $($tape.Name) $($flags -join ' ')"
            $r = Invoke-Check $flags
            $check = if ($r.Checks) { $r.Checks[-1] } else { Join-Path $out "missing-$($c.Id).txt" }
            if (-not $r.Checks) { Set-Content $check '' }
            $sum += @('--check', $check, '--case', $c.Id)
            $files += $r.Checks
        }
    }
}

foreach ($f in $files) { Copy-Item $f $out }
$py = Join-Path $PSScriptRoot 'summarize.py'
& uv run --no-project python $py $Kind $out @sum --baseline $Baseline
$code = $LASTEXITCODE
Write-Host "Sweep results in $out"
exit $code
