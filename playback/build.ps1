param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    # Game build to compile against. v0111 builds a separate package for a v0.111 game copy (GamePath must be one).
    [ValidateSet('v0114', 'v0111')]
    [string]$GameTarget = 'v0114',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\CairnPlayback\CairnPlayback.csproj'
dotnet build $project -c Release "-p:Sts2Path=$GamePath" "-p:GameTarget=$GameTarget"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }

$source = Join-Path $PSScriptRoot 'content\CairnPlayback'
if ($GameTarget -eq 'v0114') {
    $package = $source
    $binDir = 'Release'
} else {
    # The v0.111 package is generated: same DLL name and mod ID, manifest with min_game_version 0.111.0. The DLL itself
    # refuses to patch any game but v0.111.x (GameBuild.cs).
    $package = Join-Path $PSScriptRoot "content\CairnPlayback-$GameTarget"
    $binDir = "Release-$GameTarget"
    New-Item -ItemType Directory -Path $package -Force | Out-Null
    $manifest = Get-Content -LiteralPath (Join-Path $source 'CairnPlayback.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $manifest.min_game_version = '0.111.0'
    $manifest.description = $manifest.description + ' This build is for game v0.111 only.'
    $json = $manifest | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText((Join-Path $package 'CairnPlayback.json'), $json + "`n", (New-Object Text.UTF8Encoding $false))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "src\CairnPlayback\bin\$binDir\net9.0\CairnPlayback.dll") -Destination $package
$version = (Get-Content -LiteralPath (Join-Path $package 'CairnPlayback.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$suffix = if ($GameTarget -eq 'v0114') { '' } else { "-$GameTarget" }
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
    foreach ($file in 'CairnPlayback.dll', 'CairnPlayback.json') {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $destination
    }
    foreach ($file in 'CairnPlayback.dll', 'CairnPlayback.json') {
        $sourceHash = (Get-FileHash -LiteralPath (Join-Path $package $file)).Hash
        $installedHash = (Get-FileHash -LiteralPath (Join-Path $destination $file)).Hash
        if ($sourceHash -ne $installedHash) { throw "Installed file differs: $file" }
    }
    Write-Host "Installed: $destination (hashes match)"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
