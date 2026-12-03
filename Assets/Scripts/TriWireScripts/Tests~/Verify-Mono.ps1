param([string]$UnityEditorData = 'C:/unity/UnityIN/2022.3.50f1c1/Editor/Data')
$ErrorActionPreference = 'Stop'
$pluginPath = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$targetPath = Join-Path $PSScriptRoot 'bin/mono'
[System.IO.Directory]::CreateDirectory($targetPath) | Out-Null
$compilerPath = Join-Path (Split-Path (Get-Command dotnet).Source) 'sdk/8.0.300/Roslyn/bincore/csc.dll'
$referencePath = Join-Path $UnityEditorData 'MonoBleedingEdge/lib/mono/unityjit-win32'
$arguments = @($compilerPath, '-noconfig', '-nostdlib+', '-langversion:9', '-target:exe', ('-out:' + (Join-Path $targetPath 'TriWire.Tests.exe')))
$arguments += Get-ChildItem -LiteralPath $referencePath -Filter '*.dll' | ForEach-Object { '-reference:' + $_.FullName }
$arguments += Get-ChildItem -LiteralPath (Join-Path $pluginPath 'Runtime/Core') -Filter '*.cs' | ForEach-Object FullName
$arguments += Get-ChildItem -LiteralPath (Join-Path $pluginPath 'Runtime/Transport') -Filter '*.cs' | ForEach-Object FullName
$arguments += Join-Path $PSScriptRoot 'Program.cs'
$arguments += Join-Path $PSScriptRoot 'Packaging.cs'
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw 'Mono test compilation failed.' }
& (Join-Path $UnityEditorData 'MonoBleedingEdge/bin/mono.exe') (Join-Path $targetPath 'TriWire.Tests.exe')
if ($LASTEXITCODE -ne 0) { throw 'Unity Mono networking tests failed.' }
