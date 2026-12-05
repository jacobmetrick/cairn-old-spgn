param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    # Game build to compile against, from GameVersions.props (for example v0111); default the newest. An older target
    # builds a separate package for a copy of that game (GamePath must be one).
    [string]$GameTarget,
    [switch]$Install,
    # Fail when native\win-x64\cairn_sim.dll (tools\build-cairn-sim.ps1) is missing, instead of packaging without seek
    # by simulation. Use it for releases.
    [switch]$RequireSim
)
$ErrorActionPreference = 'Stop'
# Known game builds, oldest first ("0.111;0.114"). Target names drop the dot: 0.114 is v0114.
$gameVersions = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'GameVersions.props') -Raw)).Project.PropertyGroup |
    ForEach-Object { $_.Sts2GameVersions } | Where-Object { $_ } | Select-Object -First 1
$targets = [ordered]@{}
foreach ($v in $gameVersions.Split(';')) { $targets['v' + $v.Replace('.', '')] = $v }
$latestTarget = @($targets.Keys)[-1]
if (-not $GameTarget) { $GameTarget = $latestTarget }
if (-not $targets.Contains($GameTarget)) {
    throw "Unknown GameTarget '$GameTarget'. Known (GameVersions.props): $(@($targets.Keys) -join ', ')."
}
$targetVersion = $targets[$GameTarget]
$project = Join-Path $PSScriptRoot 'src\CairnPlayback\CairnPlayback.csproj'
dotnet build $project -c Release "-p:Sts2Path=$GamePath" "-p:GameTarget=$GameTarget"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }

$source = Join-Path $PSScriptRoot 'content\CairnPlayback'
if ($GameTarget -eq $latestTarget) {
    $package = $source
    $binDir = 'Release'
    $minGame = (Get-Content -LiteralPath (Join-Path $source 'CairnPlayback.json') -Raw -Encoding utf8 | ConvertFrom-Json).min_game_version
    if ($minGame -ne "$targetVersion.0") {
        throw "content\CairnPlayback\CairnPlayback.json has min_game_version $minGame; the newest GameTarget needs $targetVersion.0."
    }
} else {
    # An older target's package is generated: same DLL name and mod ID, manifest with min_game_version set to the
    # target (for v0111: 0.111.0). The DLL itself refuses to patch any game but that major.minor (GameBuild.cs).
    $package = Join-Path $PSScriptRoot "content\CairnPlayback-$GameTarget"
    $binDir = "Release-$GameTarget"
    New-Item -ItemType Directory -Path $package -Force | Out-Null
    $manifest = Get-Content -LiteralPath (Join-Path $source 'CairnPlayback.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $manifest.min_game_version = "$targetVersion.0"
    $manifest.description = $manifest.description + " This build is for game v$targetVersion only."
    $json = $manifest | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText((Join-Path $package 'CairnPlayback.json'), $json + "`n", (New-Object Text.UTF8Encoding $false))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "src\CairnPlayback\bin\$binDir\net9.0\CairnPlayback.dll") -Destination $package
# Seek by simulation: Spire Mentor's engine as a native library, with its MIT license text (SimSeek.cs).
$files = @('CairnPlayback.dll', 'CairnPlayback.json')
$simLib = Join-Path $PSScriptRoot 'native\win-x64\cairn_sim.dll'
if (Test-Path -LiteralPath $simLib) {
    Copy-Item -LiteralPath $simLib -Destination $package
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'native\LICENSE-spire-mentor.txt') -Destination $package
    $files += 'cairn_sim.dll', 'LICENSE-spire-mentor.txt'
    Write-Host "Seek by simulation: cairn_sim.dll from engine $((Get-Content (Join-Path $PSScriptRoot 'native\win-x64\commit.txt') -ErrorAction SilentlyContinue))"
} elseif ($RequireSim) {
    throw "No ${simLib}: run tools\build-cairn-sim.ps1 first."
} else {
    foreach ($f in 'cairn_sim.dll', 'LICENSE-spire-mentor.txt') { Remove-Item -LiteralPath (Join-Path $package $f) -ErrorAction SilentlyContinue }
    Write-Warning "No $simLib (tools\build-cairn-sim.ps1): this package seeks by fast-forwarding only."
}
$version = (Get-Content -LiteralPath (Join-Path $package 'CairnPlayback.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$suffix = if ($GameTarget -eq $latestTarget) { '' } else { "-$GameTarget" }
$zip = Join-Path $artifacts "CairnPlayback-$version$suffix.zip"
Compress-Archive -LiteralPath $package -DestinationPath $zip -Force
if ($Install) {
    # Before the rename this mod was SpgnReplay. Both loading at once would patch the game twice, so the old folder is
    # moved out of the scanned mods folder into mod-backups (kept, not deleted).
    $old = Join-Path $GamePath 'mods\SpgnReplay'
    if (Test-Path -LiteralPath $old) {
        $backup = Join-Path $GamePath ('mod-backups\SpgnReplay\' + (Get-Date -Format 'yyyyMMdd-HHmmssfff'))
        New-Item -ItemType Directory -Path (Split-Path $backup) -Force | Out-Null
        Move-Item -LiteralPath $old -Destination $backup
        Write-Host "Moved the pre-rename mods\SpgnReplay to $backup"
    }
    $destination = Join-Path $GamePath 'mods\CairnPlayback'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($file in $files) {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $destination
    }
    foreach ($file in $files) {
        $sourceHash = (Get-FileHash -LiteralPath (Join-Path $package $file)).Hash
        $installedHash = (Get-FileHash -LiteralPath (Join-Path $destination $file)).Hash
        if ($sourceHash -ne $installedHash) { throw "Installed file differs: $file" }
    }
    Write-Host "Installed: $destination (hashes match)"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
