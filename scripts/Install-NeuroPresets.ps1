#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Local previews only. The package offsets below apply to these two verified revisions.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ScenePackage,
    [Parameter(Mandatory)][string]$Assets,
    [string]$MachineScenePackage,
    [switch]$Portable
)
$ErrorActionPreference = 'Stop'
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Assets)
$gallery = Join-Path $dest 'Presets'
[IO.Directory]::CreateDirectory($gallery) | Out-Null

function Install-ScenePreset {
    param([string]$Package, [string]$WorkshopId, [string]$Digest, [int]$Start, [int]$End,
          [string]$Name, [string]$Config)
    if ([string]::IsNullOrWhiteSpace($Package) -or !(Test-Path -LiteralPath $Package -PathType Leaf)) {
        throw "Missing Workshop $WorkshopId scene package: $Package"
    }
    $pkg = (Resolve-Path -LiteralPath $Package).ProviderPath
    if ((Get-FileHash -LiteralPath $pkg -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected Workshop $WorkshopId revision (SHA-256 mismatch): $pkg"
    }

    # Decode a single video frame from the embedded MP4. No track extraction or audio input/output.
    $source = "subfile,,start,$Start,end,$End,,:$pkg"
    $temp = Join-Path $gallery ("{0}-{1}.jpg" -f $Name, [Guid]::NewGuid().ToString('N'))
    try {
        & $ffmpeg.Source -nostdin -v error -n -threads 2 -ss 1.4 -an -sn -dn -i $source `
            -map 0:v:0 -an -sn -dn -map_metadata -1 -frames:v 1 -threads 2 `
            -vf 'scale=640:360:force_original_aspect_ratio=increase:flags=lanczos,crop=640:360,setsar=1' `
            -q:v 2 -update 1 $temp
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $temp -PathType Leaf) -or
            (Get-Item -LiteralPath $temp).Length -lt 1024) {
            throw "Could not create the $Name scene thumbnail from Workshop $WorkshopId."
        }
        [IO.File]::Move($temp, (Join-Path $gallery "$Name.jpg"), $true)
        if (!$Portable) {
            Set-Content -LiteralPath (Join-Path $dest $Config) -Value $pkg -Encoding utf8
        }
        Write-Host "Staged $Name from Workshop $WorkshopId."
    } finally {
        if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp -Force }
    }
}

# An incremental build must not advertise a missing or rejected second scene.
$machineReady = $false
try {
    $ffmpeg = Get-Command ffmpeg -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$ffmpeg) { throw 'FFmpeg is required to create the local scene thumbnails.' }
    Install-ScenePreset -Package $ScenePackage -WorkshopId 3853784226 -Name 'composition' -Config 'scene-path.txt' `
        -Digest '3C2B96E8D66FE446763D582F8663D272AFB7E404D3045F56F772DBA1C6452CB1' -Start 1278052 -End 19910401

    if (!$PSBoundParameters.ContainsKey('MachineScenePackage')) {
        $workshop = (Get-Item -LiteralPath $ScenePackage).Directory.Parent
        if ($workshop) { $MachineScenePackage = Join-Path $workshop.FullName '3523482736/scene.pkg' }
        if (!$workshop -or !(Test-Path -LiteralPath $MachineScenePackage)) {
            Write-Host 'Workshop 3523482736 not found. Staging only the composition preset.'
            return
        }
    }
    Install-ScenePreset -Package $MachineScenePackage -WorkshopId 3523482736 -Name 'machine-love' -Config 'scene-machine-love-path.txt' `
        -Digest '3C3D682C5F6D58F0707D9C04B734946ECEDFB762EE057DC22DA8146249F5E707' -Start 2628 -End 20006230
    $machineReady = $true
} finally {
    if (!$machineReady) {
        foreach ($file in 'scene-machine-love-path.txt','Presets/machine-love.jpg') {
            $stale = Join-Path $dest $file
            if (Test-Path -LiteralPath $stale -PathType Leaf) { Remove-Item -LiteralPath $stale -Force }
        }
    }
}
