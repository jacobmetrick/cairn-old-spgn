param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\SpgnRecorder\SpgnRecorder.csproj'
dotnet build $project -c Release "-p:Sts2Path=$GamePath"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }
$package = Join-Path $PSScriptRoot 'content\SpgnRecorder'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src\SpgnRecorder\bin\Release\net9.0\SpgnRecorder.dll') -Destination $package
$version = (Get-Content -LiteralPath (Join-Path $package 'SpgnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$zip = Join-Path $artifacts "SpgnRecorder-$version.zip"
Compress-Archive -LiteralPath $package -DestinationPath $zip -Force
if ($Install) {
    $destination = Join-Path $GamePath 'mods\SpgnRecorder'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($file in 'SpgnRecorder.dll', 'SpgnRecorder.json') {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $destination
    }
    foreach ($file in 'SpgnRecorder.dll', 'SpgnRecorder.json') {
        $sourceHash = (Get-FileHash -LiteralPath (Join-Path $package $file)).Hash
        $installedHash = (Get-FileHash -LiteralPath (Join-Path $destination $file)).Hash
        if ($sourceHash -ne $installedHash) { throw "Installed file differs: $file" }
    }
    Write-Host "Installed: $destination (hashes match)"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
