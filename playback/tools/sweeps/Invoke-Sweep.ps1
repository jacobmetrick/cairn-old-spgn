<#
.SYNOPSIS
Runs a combat-loader, step-back or Back sweep in one sts2-envs environment, headless and muted, and summarizes it
against the baseline in tools\sweeps\baselines. Start it through sts2-envs: .\sts2env.ps1 sweep ENV -Kind KIND.

.DESCRIPTION
Kinds (docs/UNDO-VIA-SIMULATOR.md section 8):
  loader    One replay per fight room of 0VSKKWZQY9D2, ER0ZY92QYFGU and LHDBKP9JATAT (89 start files), each jumping
            by an engine load to its fight's middle decision, with the load guard, and playing on to the next room
            (--cairn-measure-undo-load-jump=mid -notrials -guard). Row per room: jumped, checksum-equal at the target,
            clean to the room's end. With -WholeTape, the set's tapes in full\ replay instead, each from its first
            record to its end, jumping to the last decision of every fight (--cairn-measure-undo-load-jump=last, no
            guard): a row per fight (TAPE@FIRST DECISION), for fights a start file can't reach (loader-l865).
  stepback  19 rooms, two passes: 15 Backs after 8 fight decisions, and 8 Backs from the room's last reward
            decision (--cairn-measure-stepback[-from-rewards]); then on to the next room. Row per room and pass.
  back      The cases of back-cases.tsv: --cairn-check-back on a whole tape, then to its end. Row per case. With
            -Set SET (not loader-rooms), the cases of SET.tsv beside this script, on SET\full: back-v0111 (Fake
            Merchant, Tiny Mailbox; a v0.111.0 environment) and back-more (Crystal Sphere; v0.114.0).

Inputs (git-ignored copies, never the originals): sts2-envs\regression\tapes\sweeps\loader-rooms (the 89 start files
and full\ with the three tapes), stepback-rooms (19 start files and full\), loader-more and loader-v0111 (section
8.20's rooms). Each set holds undo-load-ref.tsv: the game's state checksum at every combat decision of its tapes in a
normal replay (the combat dumps of section 8.8), which the loader and step back compare against.

The environment's tapes folder is replaced by the sweep's inputs, so give the sweep an environment of its own (made
with .\sts2env.ps1 new NAME -Lean -ModsFrom DIR holding the CairnPlayback build to test). Its game must not be running.
Results: ENV\results\sweep\SET-TIME\ (rows.tsv, summary.txt, and the check's own files). Exit code 1 when a row is
worse than the baseline's.

  .\Invoke-Sweep.ps1 -Env NAME -Kind loader|stepback|back [-Set NAME] [-Sts2Envs DIR] [-Only PATTERN] [-Baseline FILE]
                    [-Trials] [-WholeTape]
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
    [int]$StallSeconds = 180,
    # loader: also load at each of the fight's decisions from its first (trials) and compare each with the reference
    # checksum: the trials and trials_equal columns. Its baseline is baselines\SET-trials.tsv.
    [switch]$Trials,
    # loader: replay the set's tapes in full\ whole instead of its start files, jumping in every fight (a row per
    # fight). Its baselines are baselines\SET-tape.tsv and SET-tape-trials.tsv.
    [switch]$WholeTape
)
$suffix = $(if ($WholeTape) { '-tape' } else { '' }) + $(if ($Trials) { '-trials' } else { '' })
if ($WholeTape -and $Kind -ne 'loader') { throw '-WholeTape is for -Kind loader.' }
$ErrorActionPreference = 'Stop'

if (-not $Sts2Envs) {
    $common = (git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir).Trim()
    $Sts2Envs = Join-Path (Split-Path (Split-Path $common -Parent) -Parent) 'sts2-envs'
}
$sts2env = Join-Path $Sts2Envs 'sts2env.ps1'
if (-not (Test-Path $sts2env)) { throw "No sts2env.ps1 in $Sts2Envs (pass -Sts2Envs)." }
if (-not $Inputs) { $Inputs = Join-Path $Sts2Envs 'regression\tapes\sweeps' }
if (-not $Set) { $Set = @{ loader = 'loader-rooms'; stepback = 'stepback-rooms'; back = 'loader-rooms' }[$Kind] }
# The Back cases: back-cases.tsv on loader-rooms, SET.tsv on another set.
$cases = if ($Set -eq 'loader-rooms') { 'back-cases' } else { $Set }
$setDir = Join-Path $Inputs $Set
if (-not (Test-Path $setDir)) { throw "No input set $setDir." }
if (-not $Baseline) { $Baseline = Join-Path $PSScriptRoot ('baselines\' + $(if ($Kind -eq 'back') { $cases } else { $Set }) + $suffix + '.tsv') }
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
    # Only files this check made (as cairnci.py's sweep_check): a time window also caught the files of a check that
    # ended within it (two short whole-tape sweeps back to back).
    $before = @(Get-ChildItem $games -File -ErrorAction SilentlyContinue | ForEach-Object Name)
    & $sts2env check $Env -NoSim -StallSeconds $StallSeconds -PlaybackArgs $flags | Out-Host
    $new = @(Get-ChildItem $games -File -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Name })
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
$out = Join-Path $envDir ('results\sweep\' + $(if ($Kind -eq 'back') { $cases } else { $Set }) + "$suffix-$stamp")
New-Item -ItemType Directory -Force $out | Out-Null
$sum = @()
$measure = @('--cairn-measure-undo', '--cairn-measure-undo-room')

switch ($Kind) {
    'loader' {
        $set = $setDir
        if ($WholeTape) {
            Set-Tapes @(Get-ChildItem (Join-Path $set 'full') -Filter '*.spgn' | Where-Object Name -like $Only | ForEach-Object FullName) $null
            $jump = @('--cairn-measure-undo-load-jump=last')
        } else {
            Set-Tapes @(Get-ChildItem $set -Filter '*.cairnstart.json' | Where-Object Name -like $Only | ForEach-Object FullName) (Join-Path $set 'full')
            $jump = @('--cairn-measure-undo-load-jump=mid', '--cairn-measure-undo-load-guard')
        }
        Copy-Ref
        $r = Invoke-Check ($measure + @('--cairn-measure-undo-load') + $jump +
            $(if ($Trials) { @() } else { @('--cairn-measure-undo-load-notrials') }))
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
        $caseFile = Join-Path $PSScriptRoot "$cases.tsv"
        if (-not (Test-Path $caseFile)) { throw "No Back cases $caseFile for set $Set." }
        $cases = Get-Content $caseFile | Where-Object { $_ -and -not $_.StartsWith('#') } |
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
