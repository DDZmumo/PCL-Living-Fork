# SPDX-License-Identifier: MPL-2.0
# Run only after the Release Windows test build. Never publish the WARP fixture.
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path
$fixture = [System.IO.Directory]::CreateTempSubdirectory('PCL-staging-')
Push-Location -LiteralPath $repo
try {
    & ./native/world_d3d11/Build.ps1 -TestWarp
    $dll = (Resolve-Path 'artifacts/world-preview/d3d/test-warp/world_d3d11.dll').Path
    $expected = (Get-FileHash -Algorithm SHA256 -LiteralPath $dll).Hash
    $targets = Join-Path $PSScriptRoot 'VoxelWarp.targets'
    $obj = Join-Path $fixture.FullName 'build'
    $output = Join-Path $fixture.FullName 'output'
    Copy-Item 'tests/Avalonia/Windows/bin/Release/net10.0' -Destination $output -Recurse
    dotnet build src/Avalonia/Windows --no-restore -c Release -v:q -o $output -p:RunAnalyzers=false -p:BuildProjectReferences=false "-p:IntermediateOutputPath=$obj/" "-p:CustomAfterMicrosoftCommonTargets=$targets"
    if ($LASTEXITCODE) { throw 'Could not build the private WARP host.' }
    & (Join-Path $output 'PCLLF.Desktop.Tests.exe') --sample-warp $expected
    if ($LASTEXITCODE) { throw 'WARP parity failed.' }
} finally {
    Pop-Location
    $fixture.Delete($true)
}
