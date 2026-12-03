$ErrorActionPreference = 'Stop'
$pluginPath = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$samplePath = Join-Path $PSScriptRoot 'UnityValidationProject/Assets/TriWire/Samples'
$result = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'UnityValidation.result') -Raw
if (!$result.StartsWith('PASS')) { throw $result }
$destination = Join-Path $pluginPath 'Samples'
foreach ($file in @('TriWireDemo.unity', 'TriWireDemo.unity.meta', 'Prefabs.meta')) {
    Copy-Item -LiteralPath (Join-Path $samplePath $file) -Destination $destination -Force
}
Copy-Item -LiteralPath (Join-Path $samplePath 'Prefabs') -Destination $destination -Recurse -Force
$validationAssets = Join-Path $PSScriptRoot 'UnityValidationProject/Assets/TriWire'
foreach ($metadata in (Get-ChildItem -LiteralPath $validationAssets -Filter '*.meta' -Recurse -File)) {
    $relative = $metadata.FullName.Substring($validationAssets.Length).TrimStart('\', '/')
    $target = Join-Path $pluginPath $relative
    if (!(Test-Path -LiteralPath $target)) {
        Copy-Item -LiteralPath $metadata.FullName -Destination $target -Force
    } else {
        $sourceGuid = (Select-String -LiteralPath $metadata.FullName -Pattern '^guid: ').Line
        $targetGuid = (Select-String -LiteralPath $target -Pattern '^guid: ').Line
        if ($sourceGuid -ne $targetGuid) { throw ('GUID mismatch; rerun preparation and export with the source metadata: ' + $relative) }
    }
}
Write-Output $result
Get-Item -LiteralPath (Join-Path $pluginPath 'Distribution~/TriWire-1.0.0.unitypackage') | Select-Object Name,Length
