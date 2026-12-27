#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Build-time only. The source is a local, hash-pinned Workshop package.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ScenePackage,
    [Parameter(Mandatory)][string]$Assets
)
$ErrorActionPreference = 'Stop'
$target = Join-Path $Assets '3853784226-3C2B96E8-900p.mp4'
$sum = "$target.sha256"
$temp = Join-Path $Assets ("scene-{0}.mp4" -f [Guid]::NewGuid().ToString('N'))
try {
    $pkg = (Resolve-Path -LiteralPath $ScenePackage).Path
    if ((Get-FileHash -LiteralPath $pkg).Hash -ne '3C2B96E8D66FE446763D582F8663D272AFB7E404D3045F56F772DBA1C6452CB1') {
        throw 'Unexpected Workshop revision.'
    }
    if ((Test-Path -LiteralPath $target -PathType Leaf) -and (Test-Path -LiteralPath $sum -PathType Leaf) -and
        (Get-Item -LiteralPath $sum).Length -le 68 -and
        (Get-FileHash -LiteralPath $target).Hash -eq (Get-Content -LiteralPath $sum -Raw).Trim()) {
        Write-Host 'Reusing verified 900p scene video.'
        return
    }
    $ffmpeg = Get-Command ffmpeg -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$ffmpeg) { throw 'FFmpeg unavailable.' }

    # For this SHA-256, materials/壁纸背景.tex begins at 1277961 and its only
    # mip contains a 18632349-byte MP4 at +91. Restrict reads to this subfile.
    $source = "subfile,,start,1278052,end,19910401,,:$pkg"
    & $ffmpeg.Source -nostdin -v error -n -threads 3 -i $source -map 0:v:0 -an -sn -dn -vf 'scale=1762:900:flags=lanczos,setsar=1' -pix_fmt yuv420p -color_range tv -colorspace bt709 -color_trc bt709 -color_primaries bt709 -c:v libx264 -threads 4 -crf 16 -preset veryfast -movflags +faststart $temp
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $temp -PathType Leaf)) { throw 'Video encoding failed.' }
    $size = (Get-Item -LiteralPath $temp).Length
    if ($size -lt 1024 -or $size -gt 18632349) { throw 'Unexpected preview video size.' }
    $digest = (Get-FileHash -LiteralPath $temp).Hash
    [IO.File]::Move($temp, $target, $true)
    Set-Content -LiteralPath $sum -Value $digest -Encoding ascii -NoNewline
    Write-Host "Created 1762x900 scene video ($size bytes)."
} catch {
    Write-Warning "Cannot prepare the 900p scene cache. The original video remains available. $($_.Exception.Message)"
} finally {
    if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp -Force }
}
