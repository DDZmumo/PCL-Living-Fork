#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Stage only the local visuals used by this release. Never copy a launcher
# directory, a user profile, a Workshop project directory, or machine path files.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Assets,
    [string]$ScenePackage,
    [string]$MachineScenePackage
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ScenePackage)) { $ScenePackage = $env:PCLLF_NEURO_PACKAGE }
if ([string]::IsNullOrWhiteSpace($MachineScenePackage)) { $MachineScenePackage = $env:PCLLF_NEURO_MACHINE_PACKAGE }
$root = Split-Path $PSScriptRoot -Parent
$cache = Join-Path $root 'artifacts/NeuroTheme'
$dest = [IO.Path]::GetFullPath($Assets, $PWD.Path)
if (Test-Path -LiteralPath $dest) {
    $dir = Get-Item -LiteralPath $dest -Force
    if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $dest -Force | Select-Object -First 1)) {
        throw "Choose a new, empty asset staging folder: $dest"
    }
}

$previews = @((Join-Path $cache 'Release/NeuroScene'), (Join-Path $cache 'WebWallGL/launcher/NeuroScene'))

function Test-LocalAssetPath([string]$Path) {
    if ($Path -notmatch '^[a-z]:[\\/]') { return $false }
    return [IO.DriveInfo]::new($Path.Substring(0, 3)).DriveType -in 'Fixed', 'Removable', 'Ram'
}

function Get-SteamLibraryRoots {
    $roots = @(
        Get-ItemPropertyValue -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue
        Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -Name InstallPath -ErrorAction SilentlyContinue
        Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Valve\Steam' -Name InstallPath -ErrorAction SilentlyContinue
        foreach ($drive in [IO.DriveInfo]::GetDrives()) {
            if ($drive.DriveType -notin 'Fixed', 'Removable' -or !$drive.IsReady) { continue }
            foreach ($folder in 'SteamLibrary', 'Steam', 'Program Files (x86)\Steam', 'Program Files\Steam') {
                Join-Path $drive.Name $folder
            }
        }
    )
    foreach ($path in ($roots | Select-Object -Unique)) {
        if (!(Test-LocalAssetPath $path)) { continue }
        $path
        $vdf = Join-Path $path 'steamapps/libraryfolders.vdf'
        if (![IO.File]::Exists($vdf)) { continue }
        foreach ($line in (Get-Content -LiteralPath $vdf -ErrorAction SilentlyContinue)) {
            if ($line -match '^\s*"(?:path|[0-9]+)"\s+"([^"]+)"') {
                $library = $Matches[1].Replace('\\', '\')
                if (Test-LocalAssetPath $library) { $library }
            }
        }
    }
}

function Resolve-VerifiedScene {
    param([string]$Path, [string]$Id, [string]$Hash, [string]$Marker, [string]$Argument)
    # Explicit paths are authoritative. A typo or a rejected revision must not
    # silently choose a package from some other installation.
    if (![string]::IsNullOrWhiteSpace($Path)) {
        $file = [IO.Path]::GetFullPath($Path, $PWD.Path)
        if (!(Test-LocalAssetPath $file) -or ![IO.File]::Exists($file)) {
            throw "Workshop $Id requires a local scene.pkg. Check -$Argument ($file)."
        }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Hash) {
            throw "Workshop $Id revision mismatch. -$Argument requires SHA256 $Hash."
        }
        return $file
    }
    foreach ($preview in $previews) {
        $list = Join-Path $preview $Marker
        if (![IO.File]::Exists($list)) { continue }
        $file = [IO.File]::ReadAllText($list).Trim()
        if ((Test-LocalAssetPath $file) -and [IO.File]::Exists($file) -and
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $Hash) { return $file }
    }
    foreach ($library in (Get-SteamLibraryRoots | Sort-Object -Unique)) {
        $file = [IO.Path]::Combine($library, "steamapps/workshop/content/431960/$Id/scene.pkg")
        if ([IO.File]::Exists($file) -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $Hash) { return $file }
    }
    throw "No supported Workshop $Id revision found. Pass -$Argument with a local scene.pkg (SHA256 $Hash)."
}

function Install-WebWallGLRuntime {
    $fileName = 'webwallgl.global.min.js'
    $scriptHash = '9B963EF6D0BC8E53D6335C9F651CD4194D415BC50DDC64A22B62B320851284BF'
    $archiveHash = 'CF656D72D19EADD7AFE82E413EF7D96C549AF9962060A483A59C810E58E9DF65'
    $store = Join-Path $cache 'WebWallGL'
    $staged = Join-Path $dest $fileName
    foreach ($folder in ($previews + (Join-Path $store 'package'))) {
        $js = Join-Path $folder $fileName
        if ([IO.File]::Exists($js) -and (Get-FileHash -LiteralPath $js).Hash -eq $scriptHash) {
            Copy-Item -LiteralPath $js -Destination $staged
            break
        }
    }
    if (![IO.File]::Exists($staged)) {
        [IO.Directory]::CreateDirectory($store) | Out-Null
        $archive = Join-Path $store 'webwallgl-3.5.1.tgz'
        if (![IO.File]::Exists($archive)) {
            $tmp = Join-Path $store ([IO.Path]::GetRandomFileName())
            try {
                Invoke-WebRequest -Uri 'https://registry.npmjs.org/webwallgl/-/webwallgl-3.5.1.tgz' -OutFile $tmp -TimeoutSec 40
                if ((Get-FileHash -LiteralPath $tmp).Hash -ne $archiveHash) { throw 'Unexpected WebWallGL 3.5.1 download.' }
                [IO.File]::Move($tmp, $archive)
            } finally {
                if ([IO.File]::Exists($tmp)) { Remove-Item -LiteralPath $tmp }
            }
        }
        if ((Get-FileHash -LiteralPath $archive).Hash -ne $archiveHash) { throw 'Unexpected cached WebWallGL archive.' }
        & tar -xf $archive -C $dest --strip-components=1 "package/$fileName"
        if ($LASTEXITCODE) { throw 'Failed to extract WebWallGL 3.5.1.' }
    }
    if ((Get-FileHash -LiteralPath $staged).Hash -ne $scriptHash) { throw 'WebWallGL runtime verification failed.' }
    foreach ($notice in 'WebWallGL-LICENSE.txt','WebView2-LICENSE.txt','WebView2-NOTICE.txt') {
        Copy-Item -LiteralPath (Join-Path $root "licenses/texts/$notice") -Destination (Join-Path $dest $notice)
    }
}

# Both verified revisions have one H.264 video stream per background and
# no audio tracks. Preserve their PKG indexes and the player's hash checks.
$composition = Resolve-VerifiedScene $ScenePackage '3853784226' '3C2B96E8D66FE446763D582F8663D272AFB7E404D3045F56F772DBA1C6452CB1' 'scene-path.txt' 'ScenePackage'
$machine = Resolve-VerifiedScene $MachineScenePackage '3523482736' '3C3D682C5F6D58F0707D9C04B734946ECEDFB762EE057DC22DA8146249F5E707' 'scene-machine-love-path.txt' 'MachineScenePackage'
$first = Join-Path $dest 'Presets/3853784226/scene.pkg'
$second = Join-Path $dest 'Presets/3523482736/scene.pkg'
foreach ($file in $first, $second) { [IO.Directory]::CreateDirectory((Split-Path $file -Parent)) | Out-Null }
[IO.File]::Copy($composition, $first)
[IO.File]::Copy($machine, $second)
# The thumbnail installer verifies the actual staged files again before decoding.
& "$PSScriptRoot/Install-NeuroPresets.ps1" -ScenePackage $first -MachineScenePackage $second -Assets $dest -Portable
& "$PSScriptRoot/New-NeuroSceneVideo.ps1" -ScenePackage $first -Assets $dest
$video = Join-Path $dest '3853784226-3C2B96E8-900p.mp4'
if (![IO.File]::Exists("$video.sha256") -or [IO.File]::ReadAllText("$video.sha256").Trim() -ne (Get-FileHash -LiteralPath $video).Hash) {
    throw 'Missing or invalid silent 900p cache. Install FFmpeg with libx264 and retry in a new staging folder.'
}

Install-WebWallGLRuntime
& "$PSScriptRoot/Install-NeuroPostcards.ps1" -Assets $dest
& "$PSScriptRoot/Install-NeuroCompanions.ps1" -Assets $dest
foreach ($name in 'neuron','eviling') {
    if (![IO.File]::Exists((Join-Path $dest "Companions/$name/info.json"))) {
        throw "Missing verified $name frames. Check the NeurolingsCE cache or connection and retry."
    }
}
# Remove only the absolute After Effects project path from the XMP in the
# verified source copies. Preserve lengths, PKG offsets, attribution and media.
function Clear-SceneProjectPath([string]$File, [int]$Offset, [int]$Length) {
    $marker = 'creatorAtom:fullPath="'
    $data = [IO.File]::ReadAllBytes($File)
    if ([Text.Encoding]::ASCII.GetString($data, $Offset - $marker.Length, $marker.Length) -cne $marker -or
        $data[$Offset + $Length] -ne 34 -or
        [Text.Encoding]::ASCII.GetString($data, $Offset, $Length) -notmatch '^[A-Za-z]:[\\/].*\.aep$') {
        throw 'Unexpected project-path metadata in the staged wallpaper.'
    }
    [Text.Encoding]::ASCII.GetBytes(' ' * $Length).CopyTo($data, $Offset)
    [IO.File]::WriteAllBytes($File, $data)
}
Clear-SceneProjectPath $first 1284354 41
Clear-SceneProjectPath $second 7726 37
Write-Host "Staged both verified wallpapers, their silent video cache, artwork and notices."
