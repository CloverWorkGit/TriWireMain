param([string]$ProjectName = 'UnityImportProject')
$ErrorActionPreference = 'Stop'
$pluginPath = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectPath = Join-Path $PSScriptRoot $ProjectName
$editorPath = Join-Path $projectPath 'Assets/Validation/Editor'
$settingsPath = Join-Path $projectPath 'ProjectSettings'
$packagesPath = Join-Path $projectPath 'Packages'
foreach ($directory in @($editorPath, $settingsPath, $packagesPath)) { [System.IO.Directory]::CreateDirectory($directory) | Out-Null }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UnityImport.cs') -Destination (Join-Path $editorPath 'TriWireImport.cs') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ValidationManifest.json') -Destination (Join-Path $packagesPath 'manifest.json') -Force
Copy-Item -LiteralPath (Join-Path $pluginPath '../../../ProjectSettings/ProjectVersion.txt') -Destination $settingsPath -Force
Write-Output $projectPath
