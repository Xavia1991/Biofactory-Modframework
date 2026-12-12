[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$GamePath,
    [string]$BepInExCorePath,
    [switch]$Package
)

$ErrorActionPreference = 'Stop'
$GamePath = (Resolve-Path -LiteralPath $GamePath).Path
if (-not $BepInExCorePath) {
    $BepInExCorePath = Join-Path $GamePath 'BepInEx/core'
}
$BepInExCorePath = (Resolve-Path -LiteralPath $BepInExCorePath).Path

$project = Join-Path $PSScriptRoot 'src/Biofactory.Modframework/Biofactory.Modframework.csproj'
dotnet build $project --configuration Release "-p:GamePath=$GamePath" "-p:BepInExCorePath=$BepInExCorePath"
if ($LASTEXITCODE -ne 0) { throw 'Framework build failed.' }
$startupProject = Join-Path $PSScriptRoot 'src/Biofactory.Modframework.Startup/Biofactory.Modframework.Startup.csproj'
dotnet build $startupProject --configuration Release "-p:GamePath=$GamePath" "-p:BepInExCorePath=$BepInExCorePath"
if ($LASTEXITCODE -ne 0) { throw 'Framework startup patcher build failed.' }
if (-not $Package) { return }

$props = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw)
$output = Join-Path $PSScriptRoot 'artifacts'
[System.IO.Directory]::CreateDirectory($output) | Out-Null
$zip = Join-Path $output "Biofactory-Modframework-$($props.Project.PropertyGroup.Version).zip"
$temporaryZip = "$zip.$([Guid]::NewGuid().ToString('N')).tmp"
$build = Join-Path (Split-Path $project) 'bin/Release/netstandard2.1'

try {
    $startupBuild = Join-Path (Split-Path $startupProject) 'bin/Release/netstandard2.1'
    $archive = [System.IO.Compression.ZipFile]::Open($temporaryZip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $pluginFolder = 'BepInEx/plugins/BiofactoryModframework'
        $files = [ordered]@{
            "$pluginFolder/Biofactory.Modframework.dll" = Join-Path $build 'Biofactory.Modframework.dll'
            "$pluginFolder/Biofactory.Modframework.Core.dll" = Join-Path $build 'Biofactory.Modframework.Core.dll'
            'BepInEx/patchers/Biofactory.Modframework.Startup.dll' = Join-Path $startupBuild 'Biofactory.Modframework.Startup.dll'
            'README.md' = Join-Path $PSScriptRoot 'README.md'
            'AUTHORING.md' = Join-Path $PSScriptRoot 'AUTHORING.md'
        }
        foreach ($file in Get-ChildItem -LiteralPath @((Join-Path $PSScriptRoot 'examples/product-pack'), (Join-Path $PSScriptRoot 'schema')) -File -Recurse) {
            $relative = [System.IO.Path]::GetRelativePath($PSScriptRoot, $file.FullName).Replace('\', '/')
            $files[$relative] = $file.FullName
        }
        foreach ($entry in $files.GetEnumerator()) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $entry.Value, $entry.Key) | Out-Null
        }
    }
    finally {
        $archive.Dispose()
    }
    if ([System.IO.File]::Exists($zip)) {
        [System.IO.File]::Replace($temporaryZip, $zip, [NullString]::Value)
    }
    else {
        [System.IO.File]::Move($temporaryZip, $zip)
    }
}
finally {
    if (Test-Path -LiteralPath $temporaryZip) {
        Remove-Item -LiteralPath $temporaryZip
    }
}
Write-Output $zip
