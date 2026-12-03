param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    # Game build to compile against. v0111 builds a separate package for a v0.111.0 game copy.
    [ValidateSet('v0113', 'v0111')]
    [string]$GameTarget = 'v0113',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\CairnRecorder\CairnRecorder.csproj'

# The target must match the game being compiled against: v0111 against the default (current Steam) install
# fails with CS0117 on members that only exist in v0.111. The game's release_info.json names its version.
$releaseInfo = Join-Path $GamePath 'release_info.json'
if (Test-Path $releaseInfo) {
    $gameVersion = (Get-Content $releaseInfo -Raw | ConvertFrom-Json).version
    $isV0111 = $gameVersion -like 'v0.111.*'
    if ($GameTarget -eq 'v0111' -and -not $isV0111) {
        throw "GameTarget v0111 needs a v0.111 game, but '$GamePath' is $gameVersion. Pass -GamePath with a v0.111.0 copy."
    }
    if ($GameTarget -eq 'v0113' -and $isV0111) {
        throw "'$GamePath' is $gameVersion. Pass -GameTarget v0111 to build for it."
    }
    Write-Host "Building for $GameTarget against game $gameVersion."
} else {
    Write-Warning "No release_info.json in '$GamePath'; cannot check that the game matches GameTarget $GameTarget."
}

dotnet build $project -c Release "-p:Sts2Path=$GamePath" "-p:GameTarget=$GameTarget"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }

$source = Join-Path $PSScriptRoot 'content\CairnRecorder'
if ($GameTarget -eq 'v0113') {
    $package = $source
    $binDir = 'Release'
} else {
    # The v0.111 package is generated: same DLL name and mod ID, manifest with min_game_version 0.111.0.
    $package = Join-Path $PSScriptRoot "content\CairnRecorder-$GameTarget"
    $binDir = "Release-$GameTarget"
    New-Item -ItemType Directory -Path $package -Force | Out-Null
    $manifest = Get-Content -LiteralPath (Join-Path $source 'CairnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $manifest.min_game_version = '0.111.0'
    $json = $manifest | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText((Join-Path $package 'CairnRecorder.json'), $json + "`n", (New-Object Text.UTF8Encoding $false))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "src\CairnRecorder\bin\$binDir\net9.0\CairnRecorder.dll") -Destination $package
$version = (Get-Content -LiteralPath (Join-Path $package 'CairnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$suffix = if ($GameTarget -eq 'v0113') { '' } else { "-$GameTarget" }
$zip = Join-Path $artifacts "CairnRecorder-$version$suffix.zip"
Compress-Archive -LiteralPath $package -DestinationPath $zip -Force
if ($Install) {
    $destination = Join-Path $GamePath 'mods\CairnRecorder'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($file in 'CairnRecorder.dll', 'CairnRecorder.json') {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $destination
    }
    foreach ($file in 'CairnRecorder.dll', 'CairnRecorder.json') {
        $sourceHash = (Get-FileHash -LiteralPath (Join-Path $package $file)).Hash
        $installedHash = (Get-FileHash -LiteralPath (Join-Path $destination $file)).Hash
        if ($sourceHash -ne $installedHash) { throw "Installed file differs: $file" }
    }
    Write-Host "Installed: $destination (hashes match)"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
