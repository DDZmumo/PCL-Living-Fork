#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Only PNGs and attribution are staged. No Qt runtime or Shimeji scripts are used.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Assets,
    [string]$CacheDirectory = (Join-Path $PSScriptRoot '../artifacts/NeuroTheme/Companions')
)
$ErrorActionPreference = 'Stop'
$cache = [IO.Path]::GetFullPath($CacheDirectory, $PWD.Path)
$target = Join-Path ([IO.Path]::GetFullPath($Assets, $PWD.Path)) 'Companions'
$release = 'https://github.com/qingchenyouforcc/NeurolingsCE-Mascots-Staging/releases/download/draft'
$packs = [ordered]@{
    neuron  = '285582167C205DE55B364C0EA7D50E22E9691DFBEE9BD0B3FB4D0D1121D85550'
    eviling = '8D3D92A3EA9D40EA2E217C8E2D43A8D6D5CCF6B1FF32DCAA1F76513FD2D5F3D7'
}
$common = @(
    'shime1','shime1pat','shime1a','shime1b','shime2','shime3','shime4','shime5',
    'shime18','shime19a','shime22','shime31','shime47','run1','run2','run3','run4'
)
$neuronOnly = 'shime29','shime29a'
$evilingOnly = 'tutel1','hug01','hug02','hug03','hug04','hug06','hug07','hug08','hug09','hug10'
$archives = @{}
try {
    # Verify both inputs before touching the preview. A failed download must not
    # replace an existing cache or leave one half of the pair in a new build.
    [IO.Directory]::CreateDirectory($cache) | Out-Null
    foreach ($id in $packs.Keys) {
        $file = Join-Path $cache "$id.mascot"
        if (-not [IO.File]::Exists($file)) {
            $temp = Join-Path $cache ([IO.Path]::GetRandomFileName())
            try {
                Invoke-WebRequest -Uri "$release/$id-1.0.0/$id-1.0.0.mascot" -OutFile $temp -TimeoutSec 25
                if ((Get-FileHash -LiteralPath $temp).Hash -ne $packs[$id]) { throw "Unexpected $id download." }
                [IO.File]::Move($temp, $file)
            } finally {
                if ([IO.File]::Exists($temp)) { Remove-Item -LiteralPath $temp -Force }
            }
        }
        $bytes = [IO.File]::ReadAllBytes($file)
        if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $packs[$id]) {
            throw "Cached $id.mascot does not match the pinned version."
        }
        $archives[$id] = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($bytes, $false))
    }
} catch {
    foreach ($archive in $archives.Values) { $archive.Dispose() }
    Write-Warning "Optional NeuroTheme companions could not be staged. $($_.Exception.Message)"
    return
}

try {
    [IO.Directory]::CreateDirectory($target) | Out-Null
    @"
Neuron and Eviling · NeurolingsCE mascot packs 1.0.0

Art by Paccha (https://linktr.ee/paccha_)
Original configuration by @promote. (https://z.ne1.co and https://neuro.us.to) and @dalekcraft.
The original per-pack credits are included in neuron/info.json and eviling/info.json.
Pack maintainer and catalog author: qingchenyouforcc
Project: https://github.com/qingchenyouforcc/NeurolingsCE-Qt
Catalog: https://blog.qingchenyou.asia/NeurolingsCE-Mascots-Staging/index-v1.json
Neuron: $release/neuron-1.0.0/neuron-1.0.0.mascot
Eviling: $release/eviling-1.0.0/eviling-1.0.0.mascot

The catalog marks both packs CC BY-NC-SA 4.0 (Attribution-NonCommercial-ShareAlike).
https://creativecommons.org/licenses/by-nc-sa/4.0/

This local PCL Living Fork theme uses a selection of the original PNG frames,
copied unchanged. The launcher supplies its own WPF interactions and timing.
No Qt program, Shimeji behavior scripts or upstream configuration run here.
This is an independent fan integration, without implied endorsement.
"@ | Set-Content -LiteralPath "$target/CREDITS.txt" -Encoding utf8
    foreach ($id in $packs.Keys) {
        $archive = $archives[$id]
        $folder = Join-Path $target $id
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        $frames = $common
        if ($id -eq 'neuron') { $frames += $neuronOnly } else { $frames += $evilingOnly }
        $paths = @('info.json') + @($frames | ForEach-Object { "img/$_.png" })
        foreach ($path in $paths) {
            $destination = Join-Path $folder ([IO.Path]::GetFileName($path))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($path), $destination, $true)
        }
        Write-Host "Staged $($paths.Count - 1) verified $id frames and credits."
    }
} finally {
    foreach ($archive in $archives.Values) { $archive.Dispose() }
}
