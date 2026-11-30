param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\CairnPlayback\CairnPlayback.csproj'
dotnet build $project -c Release "-p:Sts2Path=$GamePath"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed.' }
$package = Join-Path $PSScriptRoot 'content\CairnPlayback'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src\CairnPlayback\bin\Release\net9.0\CairnPlayback.dll') -Destination $package
$version = (Get-Content -LiteralPath (Join-Path $package 'CairnPlayback.json') -Raw -Encoding utf8 | ConvertFrom-Json).version
$artifacts = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$zip = Join-Path $artifacts "CairnPlayback-$version.zip"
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
    Write-Host "Installed: $destination"
}
Write-Host "Package: $package"
Write-Host "ZIP: $zip"
