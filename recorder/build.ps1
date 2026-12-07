param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    # Game build to compile against, from GameVersions.props (for example v0111); default the newest. An older target
    # builds a separate package for a copy of that game (GamePath must be one).
    [string]$GameTarget,
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\CairnRecorder\CairnRecorder.csproj'

# Known game builds, oldest first ("0.111;0.113"). Target names drop the dot: 0.113 is v0113.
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

# The target must match the game being compiled against: v0111 against the default (current Steam) install
# fails with CS0117 on members that only exist in v0.111. The game's release_info.json names its version; the
# matching target is the newest listed build at or below it (v0.114.0 builds as v0113).
$releaseInfo = Join-Path $GamePath 'release_info.json'
if (Test-Path $releaseInfo) {
    $gameVersion = (Get-Content $releaseInfo -Raw | ConvertFrom-Json).version
    $gameMinor = [version](($gameVersion.TrimStart('v', 'V') -split '\.')[0..1] -join '.')
    $matchingTarget = @($targets.Keys | Where-Object { [version]$targets[$_] -le $gameMinor })[-1]
    if ($GameTarget -ne $matchingTarget) {
        $hint = if ($matchingTarget) { "Pass -GameTarget $matchingTarget to build for it, or" } else { 'No target supports it;' }
        $needs = if ($GameTarget -eq $latestTarget) { "v$targetVersion or later" } else { "v$targetVersion" }
        throw "GameTarget $GameTarget needs a $needs game, but '$GamePath' is $gameVersion. $hint pass -GamePath with a v$targetVersion copy."
    }
    Write-Host "Building for $GameTarget against game $gameVersion."
} else {
    Write-Warning "No release_info.json in '$GamePath'; cannot check that the game matches GameTarget $GameTarget."
}

dotnet build $project -c Release "-p:Sts2Path=$GamePath" "-p:GameTarget=$GameTarget"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }

$source = Join-Path $PSScriptRoot 'content\CairnRecorder'
if ($GameTarget -eq $latestTarget) {
    $package = $source
    $binDir = 'Release'
    $minGame = (Get-Content -LiteralPath (Join-Path $source 'CairnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json).min_game_version
    if ($minGame -ne "$targetVersion.0") {
        throw "content\CairnRecorder\CairnRecorder.json has min_game_version $minGame; the newest GameTarget needs $targetVersion.0."
    }
} else {
    # An older target's package is generated: same DLL name and mod ID, manifest with min_game_version set to the
    # target (for v0111: 0.111.0).
    $package = Join-Path $PSScriptRoot "content\CairnRecorder-$GameTarget"
    $binDir = "Release-$GameTarget"
    New-Item -ItemType Directory -Path $package -Force | Out-Null
    $manifest = Get-Content -LiteralPath (Join-Path $source 'CairnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $manifest.min_game_version = "$targetVersion.0"
    $json = $manifest | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText((Join-Path $package 'CairnRecorder.json'), $json + "`n", (New-Object Text.UTF8Encoding $false))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "src\CairnRecorder\bin\$binDir\net9.0\CairnRecorder.dll") -Destination $package
# The mod's MIT license travels with every package.
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination (Join-Path $package 'LICENSE.txt')
$version = (Get-Content -LiteralPath (Join-Path $package 'CairnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$suffix = if ($GameTarget -eq $latestTarget) { '' } else { "-$GameTarget" }
$zip = Join-Path $artifacts "CairnRecorder-$version$suffix.zip"
Compress-Archive -LiteralPath $package -DestinationPath $zip -Force
if ($Install) {
    $destination = Join-Path $GamePath 'mods\CairnRecorder'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($file in 'CairnRecorder.dll', 'CairnRecorder.json', 'LICENSE.txt') {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $destination
    }
    foreach ($file in 'CairnRecorder.dll', 'CairnRecorder.json', 'LICENSE.txt') {
        $sourceHash = (Get-FileHash -LiteralPath (Join-Path $package $file)).Hash
        $installedHash = (Get-FileHash -LiteralPath (Join-Path $destination $file)).Hash
        if ($sourceHash -ne $installedHash) { throw "Installed file differs: $file" }
    }
    Write-Host "Installed: $destination (hashes match)"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
