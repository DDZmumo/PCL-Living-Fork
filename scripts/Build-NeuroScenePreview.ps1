#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Experimental Windows x64 build. Workshop content stays on the user's computer.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ScenePackage,
    [string]$DotNetPath = 'dotnet',
    [string]$WebWallGLArchive,
    [switch]$Show,
    [string]$MachineScenePackage
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'artifacts/NeuroTheme/WebWallGL'
$pkg = (Resolve-Path -LiteralPath $ScenePackage).Path
if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'Windows x64 required.' }
$assets = Join-Path $out 'launcher/NeuroScene'
$hostDir = Join-Path $out 'host'
$evidence = Join-Path $out 'evidence'
$presetArgs = @{ ScenePackage = $pkg; Assets = $assets }
if ($PSBoundParameters.ContainsKey('MachineScenePackage')) { $presetArgs.MachineScenePackage = $MachineScenePackage }
try {
    & "$PSScriptRoot/Install-NeuroPresets.ps1" @presetArgs
} finally {
    # Incremental test-host staging only copies files and cannot prune a retired preset.
    foreach ($file in 'scene-machine-love-path.txt','Presets/machine-love.jpg') {
        $stale = Join-Path $hostDir "NeuroScene/$file"
        if (!(Test-Path -LiteralPath (Join-Path $assets $file)) -and (Test-Path -LiteralPath $stale -PathType Leaf)) {
            Remove-Item -LiteralPath $stale -Force
        }
    }
}
New-Item -ItemType Directory -Path $out,$evidence -Force | Out-Null
$archive = if ($WebWallGLArchive) { (Resolve-Path -LiteralPath $WebWallGLArchive).Path } else { Join-Path $out 'webwallgl-3.5.1.tgz' }
if (-not (Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -Uri 'https://registry.npmjs.org/webwallgl/-/webwallgl-3.5.1.tgz' -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne 'CF656D72D19EADD7AFE82E413EF7D96C549AF9962060A483A59C810E58E9DF65') {
    throw 'Unexpected WebWallGL archive.'
}
$dotnet = (Get-Command $DotNetPath -CommandType Application | Select-Object -First 1).Source
$saved = @{}
foreach ($key in 'DOTNET_ROOT','Path','PCL_NATIVE_REPOSITORY_ROOT','PCLLF_NEURO_PREVIEW','PCLLF_NEURO_EVIDENCE','PCLLF_NEURO_PACKAGE') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location $root
try {
    $env:DOTNET_ROOT = Split-Path $dotnet
    $env:Path = "$env:DOTNET_ROOT;$env:Path"
    & $dotnet publish modern/Main/PCL-Living-Fork.Modern.csproj -c Release -p:EnableNeuroScene=true -p:UseExternalNeuroAssets=true -nr:false -o "$out/launcher"
    if ($LASTEXITCODE) { throw 'Product publish failed.' }
    & tar -xf $archive -C $out package/webwallgl.global.min.js package/LICENSE
    if ($LASTEXITCODE) { throw 'Could not read WebWallGL archive.' }
    Copy-Item -LiteralPath "$out/package/webwallgl.global.min.js" -Destination $assets -Force
    Copy-Item -LiteralPath "$out/package/LICENSE" -Destination "$assets/WebWallGL-LICENSE.txt" -Force
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
    foreach ($name in 'LICENSE','NOTICE') {
        Copy-Item -LiteralPath "$cache/microsoft.web.webview2/1.0.4402.50/$name.txt" -Destination "$assets/WebView2-$name.txt" -Force
    }
    & "$PSScriptRoot/New-NeuroSceneVideo.ps1" -ScenePackage $pkg -Assets $assets
    & "$PSScriptRoot/Install-NeuroCompanions.ps1" -Assets $assets
    & "$PSScriptRoot/Install-NeuroPostcards.ps1" -Assets $assets
    & $dotnet build tests/PCLLF.Native.Facade.Tests/PCLLF.Native.Facade.Tests.csproj -c Release -nr:false "-p:LauncherMainAssembly=$out/launcher/LivingPCL.dll" "-p:BaseIntermediateOutputPath=$out/host-obj/" -o $hostDir
    if ($LASTEXITCODE) { throw 'Preview build failed.' }
    # The prebuilt-assembly test host does not inherit WebView2's native dependency.
    Copy-Item -LiteralPath "$hostDir/runtimes/win-x64/native/WebView2Loader.dll" -Destination $hostDir -Force
    $env:PCL_NATIVE_REPOSITORY_ROOT = $root
    $env:PCLLF_NEURO_PACKAGE = $pkg
    $env:PCLLF_NEURO_PREVIEW = '2'
    $env:PCLLF_NEURO_EVIDENCE = $evidence
    $exe = Join-Path $hostDir 'PCLLF.Native.Facade.Tests.exe'
    & $exe --groups glass-window
    if ($LASTEXITCODE) { throw 'Window verification failed.' }
    if ($Show) {
        $env:PCLLF_NEURO_PREVIEW = '1'
        $env:PCLLF_NEURO_EVIDENCE = Join-Path $out 'interactive'
        Start-Process -FilePath $exe -ArgumentList '--groups','glass-window' -WorkingDirectory $root -WindowStyle Hidden
    }
} finally {
    Pop-Location
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
}
