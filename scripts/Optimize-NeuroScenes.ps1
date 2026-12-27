#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Compact copies only: preserve every scene entry and the original texture
# coordinate space. The decoder takes the display dimensions from the MP4.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][Alias('Output','OutputPath')][string]$OutputDirectory,
    [Parameter(Mandatory)][Alias('Assets')][string]$Source
)
$ErrorActionPreference = 'Stop'
$sourceRoot = (Resolve-Path -LiteralPath $Source).ProviderPath
$dest = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if (Test-Path -LiteralPath $dest) {
    $dir = Get-Item -LiteralPath $dest -Force
    if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $dest -Force | Select-Object -First 1)) {
        throw "Choose an empty output directory: $dest"
    }
}
$ffmpeg = (Get-Command ffmpeg -CommandType Application | Select-Object -First 1).Source
$ffprobe = (Get-Command ffprobe -CommandType Application | Select-Object -First 1).Source

function Read-SceneVideo {
    param([string]$Package, [string]$Texture)
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Package))
    try {
        function Read-SceneName {
            $length = $reader.ReadInt32()
            if ($length -lt 1 -or $length -gt 1024) { throw 'Invalid PKG entry name.' }
            [Text.Encoding]::UTF8.GetString($reader.ReadBytes($length))
        }
        if ((Read-SceneName) -cne 'PKGV0024') { throw 'Expected PKGV0024.' }
        $count = $reader.ReadInt32()
        if ($count -lt 1 -or $count -gt 1024) { throw 'Invalid PKG entry count.' }
        $entries = for ($i = 0; $i -lt $count; ++$i) {
            $name = Read-SceneName
            [pscustomobject]@{ Name=$name; Field=$reader.BaseStream.Position; Offset=$reader.ReadInt32(); Size=$reader.ReadInt32() }
        }
        $base = $reader.BaseStream.Position
        $video = @($entries | Where-Object Name -CEQ $Texture)
        if ($video.Count -ne 1) { throw "Missing or duplicate texture: $Texture" }
        $entry = $video[0]
        $start = $base + $entry.Offset + 91
        $reader.BaseStream.Position = $start - 4
        $length = $reader.ReadInt32()
        if ($length -ne $entry.Size - 91 -or $length -lt 1024) { throw "Invalid MP4 length in $Texture" }
        $reader.BaseStream.Position = $start + 4
        if ([Text.Encoding]::ASCII.GetString($reader.ReadBytes(4)) -cne 'ftyp') { throw "No MP4 in $Texture" }
        [pscustomobject]@{ Entries=$entries; Video=$entry; Start=$start; Length=$length; Base=$base }
    } finally { $reader.Dispose() }
}

function Write-CompactScene {
    param([string]$Id, [string]$Package, $Index, [string]$Video, [string]$Rate, [int]$Width, [int]$Height)
    $dir = [IO.Directory]::CreateDirectory((Join-Path $dest $Id))
    $output = Join-Path $dir.FullName 'scene.pkg'
    $movie = [IO.File]::ReadAllBytes($Video)
    $delta = $Index.Length - $movie.Length
    if ($delta -le 0) { throw "Video did not shrink: $Id" }
    $bytes = [IO.File]::ReadAllBytes($Package)
    # PKG offsets are relative to the end of the index, not to file start.
    $after = $Index.Start + $Index.Length
    [Array]::Copy($bytes, $after, $bytes, ($after - $delta), ($bytes.Length - $after))
    [Array]::Copy($movie, 0, $bytes, $Index.Start, $movie.Length)
    [BitConverter]::GetBytes([int]$movie.Length).CopyTo($bytes, [int]($Index.Start - 4))
    [BitConverter]::GetBytes([int]($movie.Length + 91)).CopyTo($bytes, [int]($Index.Video.Field + 4))
    foreach ($entry in $Index.Entries) {
        if ($entry.Offset -ge $Index.Video.Offset + $Index.Video.Size) {
            [BitConverter]::GetBytes([int]($entry.Offset - $delta)).CopyTo($bytes, [int]$entry.Field)
        }
    }
    $stream = [IO.File]::Open($output, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try { $stream.Write($bytes, 0, $bytes.Length - $delta) } finally { $stream.Dispose() }
    $packed = Read-SceneVideo $output $Index.Video.Name
    $slice = "subfile,,start,$($packed.Start),end,$($packed.Start + $packed.Length),,:$output"
    $metadata = & $ffprobe -v error -show_entries stream=codec_type,codec_name,width,height,avg_frame_rate,nb_frames -of json $slice | ConvertFrom-Json
    $track = $metadata.streams[0]
    if ($LASTEXITCODE -or $metadata.streams.Count -ne 1 -or $track.codec_type -ne 'video' -or
        $track.codec_name -ne 'h264' -or $track.width -ne $Width -or $track.height -ne $Height -or
        $track.avg_frame_rate -ne $Rate -or $track.nb_frames -ne '300') {
        throw "Unexpected stream layout for $Id. Expected one 300-frame H.264 video and no audio."
    }
    Write-Host "$Id PKG $($bytes.Length - $delta) bytes, video offset $($packed.Start), length $($packed.Length), SHA256 $((Get-FileHash -LiteralPath $output).Hash)"
}

$first = Join-Path $sourceRoot 'Presets/3853784226/scene.pkg'
$second = Join-Path $sourceRoot 'Presets/3523482736/scene.pkg'
$cached = Join-Path $sourceRoot '3853784226-3C2B96E8-900p.mp4'
if ((Get-FileHash -LiteralPath $first).Hash -ne 'A0BA4697DBBF3389194D18278B29636A2AC79636CAE4AEB4DD6EBD120BD545BD' -or
    (Get-FileHash -LiteralPath $second).Hash -ne '57C40B5A468140996885A6CAEC500B1DF46A79C7EFC14D06C25208A944A085F4') {
    throw 'Expected both reviewed, sanitized scene packages.'
}
$checksum = [IO.File]::ReadAllText("$cached.sha256").Trim()
if ($checksum -ne 'A600C9796B247B0A1F4866CEBBDAE877A6A7973F1F2FCC0C592E57205876CE09' -or
    (Get-FileHash -LiteralPath $cached).Hash -ne $checksum) { throw 'Unexpected 900p video cache.' }

$composition = Read-SceneVideo $first 'materials/壁纸背景.tex'
$machine = Read-SceneVideo $second 'materials/合成 1.tex'
Write-CompactScene '3853784226' $first $composition $cached '30/1' 1762 900
$tmp = Join-Path $dest ("machine-" + [guid]::NewGuid().ToString('N') + ".mp4")
try {
    $sourceVideo = "subfile,,start,$($machine.Start),end,$($machine.Start + $machine.Length),,:$second"
    # Keep the native 1080p frame cadence. Animation tuning preserves flat
    # colours and outlines, while four references fit H.264 level 4.1.
    & $ffmpeg -nostdin -v error -n -filter_threads 1 -threads 1 -i $sourceVideo -map 0:v:0 -an -sn -dn -map_metadata -1 -map_chapters -1 `
        -c:v libx264 -pix_fmt yuv420p -threads 3 -preset slow -crf 19.5 -tune animation -refs 4 -level:v 4.1 -movflags +faststart $tmp
    if ($LASTEXITCODE) { throw 'Machine Love video encoding failed.' }
    Write-CompactScene '3523482736' $second $machine $tmp '30000/1001' 1920 1080
} finally {
    if ([IO.File]::Exists($tmp)) { Remove-Item -LiteralPath $tmp }
}
