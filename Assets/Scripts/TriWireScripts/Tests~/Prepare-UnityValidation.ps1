$ErrorActionPreference = 'Stop'
$pluginPath = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectPath = Join-Path $PSScriptRoot 'UnityValidationProject'
$assetPath = Join-Path $projectPath 'Assets/TriWire'
$validationEditorPath = Join-Path $projectPath 'Assets/Validation/Editor'
$settingsPath = Join-Path $projectPath 'ProjectSettings'
$packagesPath = Join-Path $projectPath 'Packages'
foreach ($directory in @($assetPath, $validationEditorPath, $settingsPath, $packagesPath, (Join-Path $pluginPath 'Distribution~'))) {
    [System.IO.Directory]::CreateDirectory($directory) | Out-Null
}
foreach ($directory in @('Runtime','Editor','Samples','Plugins','Documentation')) {
    Copy-Item -LiteralPath (Join-Path $pluginPath $directory) -Destination $assetPath -Recurse -Force
    $folderMeta = Join-Path $pluginPath ($directory + '.meta')
    if (Test-Path -LiteralPath $folderMeta) { Copy-Item -LiteralPath $folderMeta -Destination $assetPath -Force }
}
foreach ($file in @('README.md', 'THIRD_PARTY_NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $pluginPath $file) -Destination $assetPath -Force
    $fileMeta = Join-Path $pluginPath ($file + '.meta')
    if (Test-Path -LiteralPath $fileMeta) { Copy-Item -LiteralPath $fileMeta -Destination $assetPath -Force }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UnityValidation.cs') -Destination (Join-Path $validationEditorPath 'TriWireValidation.cs') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UnitySmoke.cs') -Destination (Join-Path $projectPath 'Assets/Validation/TriWireUnitySmoke.cs') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ValidationManifest.json') -Destination (Join-Path $packagesPath 'manifest.json') -Force
Copy-Item -LiteralPath (Join-Path $pluginPath '../../../ProjectSettings/ProjectVersion.txt') -Destination $settingsPath -Force
Write-Output $projectPath
