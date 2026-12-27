#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Build-time only. Keep the sources and their original SHA-256 checks intact.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$modern = Join-Path $PSScriptRoot '../modern'
$dest = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if (Test-Path -LiteralPath $dest) { throw 'Expected an unused temporary directory.' }
[IO.Directory]::CreateDirectory($dest) | Out-Null

# Store the original byte count before the Brotli stream. Compress only the
# two resources which benefit; JPEGs, PNGs and the other MP4 are already dense.
foreach ($name in 'webwallgl.global.min.js', 'Presets/3853784226/scene.pkg') {
    $inputFile = Get-Item -LiteralPath (Join-Path $modern "NeuroAssets/Content/$name")
    $data = [IO.File]::ReadAllBytes($inputFile.FullName)
    if ($data.Length -gt 12MB) { throw "Oversized theme resource: $name" }
    $out = [IO.File]::Open((Join-Path $dest ($inputFile.Name + '.br')), [IO.FileMode]::CreateNew)
    try {
        $out.Write([BitConverter]::GetBytes([int]$data.Length))
        $br = [IO.Compression.BrotliStream]::new($out, [IO.Compression.CompressionLevel]::SmallestSize, $true)
        try { $br.Write($data) } finally { $br.Dispose() }
        Write-Host "$name $($data.Length) -> $($out.Length) bytes"
    } finally { $out.Dispose() }
}

# Match NeuroIntroVisual.Load exactly: these two images are always decoded
# at fixed widths. Bake the existing WPF pixels without a second lossy encode.
Add-Type -AssemblyName PresentationCore
function Save-IntroResource([string]$Source, [int]$Width, [string]$Name) {
    $stream = [IO.File]::OpenRead((Join-Path $modern $Source))
    try {
        $image = [System.Windows.Media.Imaging.BitmapImage]::new()
        $image.BeginInit()
        $image.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
        $image.DecodePixelWidth = $Width
        $image.StreamSource = $stream
        $image.EndInit()
        $image.Freeze()
    } finally { $stream.Dispose() }
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($image))
    $out = [IO.File]::Open((Join-Path $dest $Name), [IO.FileMode]::CreateNew)
    try { $encoder.Save($out) } finally { $out.Dispose() }
}
Save-IntroResource 'Main/NeuroScene/Drone.png' 384 'Drone.png'
Save-IntroResource 'Main/Images/Branding/PCLLF.png' 288 'PCLLogo.png'
