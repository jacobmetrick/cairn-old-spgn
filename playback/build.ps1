param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\SpgnReplay\SpgnReplay.csproj'
dotnet build $project -c Release "-p:Sts2Path=$GamePath"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }
$package = Join-Path $PSScriptRoot 'content\SpgnReplay'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src\SpgnReplay\bin\Release\net9.0\SpgnReplay.dll') -Destination $package
$version = (Get-Content -LiteralPath (Join-Path $package 'SpgnReplay.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$zip = Join-Path $artifacts "SpgnReplay-$version.zip"
Compress-Archive -LiteralPath $package -DestinationPath $zip -Force
if ($Install) {
    $destination = Join-Path $GamePath 'mods\SpgnReplay'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($file in 'SpgnReplay.dll', 'SpgnReplay.json') {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $destination
    }
    Write-Host "Installed: $destination"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
