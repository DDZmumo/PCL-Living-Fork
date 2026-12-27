#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Produce display-size assets with WPF's own decoder. The original gallery
# remains available to artists and maintainers under Content/Postcards.
[CmdletBinding()]
param(
    [string]$Source = (Join-Path $PSScriptRoot '../modern/NeuroAssets/Content/Postcards'),
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
$destination = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if (Test-Path -LiteralPath $destination) { throw 'Choose a new output directory.' }
[IO.Directory]::CreateDirectory($destination) | Out-Null
foreach ($image in (Get-ChildItem -LiteralPath $Source -File | Sort-Object Name)) {
    # Twice the present decode widths. Do not change the pose, the transparent
    # standee margins, or the coordinate system used for the cat-ear crop.
    $width = switch -CaseSensitive -Regex ($image.Name) {
        '^(neuro|evil)-(happy|smug)-look-(left|right)\.png$' { 1360 }
        '^neuro_bg3\.png$|^[A-Z][a-zA-Z0-9_-]{14}\.jpg$' { 768 }
        default { 0 }
    }
    if (!$width) { continue }
    $inputFile = $image.OpenRead()
    try {
        $bitmap = [System.Windows.Media.Imaging.BitmapImage]::new()
        $bitmap.BeginInit()
        $bitmap.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
        $bitmap.DecodePixelWidth = $width
        $bitmap.StreamSource = $inputFile
        $bitmap.EndInit()
        $bitmap.Freeze()
    } finally { $inputFile.Dispose() }
    if ($image.Extension -eq '.png') {
        $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    } else {
        $encoder = [System.Windows.Media.Imaging.JpegBitmapEncoder]::new()
        $encoder.QualityLevel = 93
    }
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $out = [IO.File]::Open((Join-Path $destination $image.Name), [IO.FileMode]::CreateNew)
    try {
        $encoder.Save($out)
        Write-Output "$($image.Name) $($bitmap.PixelWidth)x$($bitmap.PixelHeight) $($image.Length) -> $($out.Length)"
    } finally { $out.Dispose() }
}
