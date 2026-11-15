param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    # Game build to compile against. v0111 builds a separate package for a v0.111.0 game copy.
    [ValidateSet('v0113', 'v0111')]
    [string]$GameTarget = 'v0113',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\SpgnRecorder\SpgnRecorder.csproj'
dotnet build $project -c Release "-p:Sts2Path=$GamePath" "-p:GameTarget=$GameTarget"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }

$source = Join-Path $PSScriptRoot 'content\SpgnRecorder'
if ($GameTarget -eq 'v0113') {
    $package = $source
    $binDir = 'Release'
} else {
    # The v0.111 package is generated: same DLL name and mod ID, manifest with min_game_version 0.111.0.
    $package = Join-Path $PSScriptRoot "content\SpgnRecorder-$GameTarget"
    $binDir = "Release-$GameTarget"
    New-Item -ItemType Directory -Path $package -Force | Out-Null
    $manifest = Get-Content -LiteralPath (Join-Path $source 'SpgnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $manifest.min_game_version = '0.111.0'
    $json = $manifest | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText((Join-Path $package 'SpgnRecorder.json'), $json + "`n", (New-Object Text.UTF8Encoding $false))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "src\SpgnRecorder\bin\$binDir\net9.0\SpgnRecorder.dll") -Destination $package
$version = (Get-Content -LiteralPath (Join-Path $package 'SpgnRecorder.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$suffix = if ($GameTarget -eq 'v0113') { '' } else { "-$GameTarget" }
$zip = Join-Path $artifacts "SpgnRecorder-$version$suffix.zip"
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
