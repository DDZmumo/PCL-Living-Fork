# SPDX-License-Identifier: MPL-2.0
#requires -Version 7.2
# Run after the Windows build. Only opens an isolated worker and a generated,
# silent, two-colour test pattern. No desktop window, user profile or library.
param([ValidateSet('Release', 'Debug')][string]$Configuration = 'Release', [switch]$Large)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'This Media Foundation test requires Windows.' }
$bin = Join-Path $PSScriptRoot "../../../../src/Avalonia/Windows/bin/$Configuration/net10.0"
$app = (Resolve-Path -LiteralPath (Join-Path $bin 'PCLLF.Desktop.Windows.exe')).Path
$assembly = (Resolve-Path -LiteralPath (Join-Path $bin 'PCLLF.Desktop.Windows.dll')).Path
$switch = '--lf-avalonia-wallpaper-reader'
$metadata = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($assembly))
if (-not $metadata.Contains([Text.Encoding]::Latin1.GetString([Text.Encoding]::Unicode.GetBytes($switch)))) {
    throw 'The Windows entry point does not have the video worker switch. Build the current host first.'
}
$id = [Guid]::NewGuid()
$video = Join-Path ([IO.Path]::GetTempPath()) ("PCLLF-Video-$id.mp4")
$map = $view = $process = $writer = $null
try {
    $source = if ($Large) { '2560x1440' } else { '320x180' }
    $target = if ($Large) { '1280x720' } else { '320x180' }
    # The small clip is six locally generated red/blue frames with no
    # audio track. Regenerate the large variant on demand with local FFmpeg.
    if ($Large) {
        $ffmpeg = (Get-Command ffmpeg.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
        & $ffmpeg -nostdin -hide_banner -loglevel error -n -f lavfi -i "color=c=red:s=${source}:r=12:d=0.5" -vf 'drawbox=x=0:y=ih/2:w=iw:h=ih/2:color=blue:t=fill' -an -c:v libx264 -threads 1 -pix_fmt yuv420p -movflags +faststart $video
        if ($LASTEXITCODE -ne 0) { throw 'Failed to prepare the silent 6-frame test clip.' }
    }
    else {
        $fixture = Join-Path $PSScriptRoot '../../Fixtures/red-blue.mp4'
        Copy-Item -LiteralPath $fixture -Destination $video
    }
    $name = 'Local\PCLLF-Video-' + $id.ToString('N')
    $map = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew($name, 1920 * 1920 * 4)
    $view = $map.CreateViewAccessor()
    $start = [Diagnostics.ProcessStartInfo]::new($app)
    $start.ArgumentList.Add($switch)
    $start.UseShellExecute = $false
    $start.WindowStyle = 'Hidden'
    $start.CreateNoWindow = $true
    $start.Environment['DOTNET_DISABLE_GUI_ERRORS'] = '1'
    foreach ($root in @($env:DOTNET_ROOT, "$HOME/.dotnet", "$HOME/.codex/tools/dotnet10")) {
        if ($root -and (Test-Path "$root/shared/Microsoft.NETCore.App/10.0.*")) {
            $start.Environment['DOTNET_ROOT'] = $root
            break
        }
    }
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($start)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $writer = [IO.BinaryWriter]::new($process.StandardInput.BaseStream)
    $writer.Write($id.ToByteArray())
    $writer.Write([string]$video)
    $writer.Write([int]1280)
    $writer.Write([int]30)
    $writer.Flush()
    $pipe = $process.StandardOutput.BaseStream
    $header = [byte[]]::new(8)
    for ($frame = 1; $frame -le 9; $frame++) {
        $offset = 0
        while ($offset -lt $header.Length) {
            $pending = $pipe.ReadAsync($header, $offset, $header.Length - $offset)
            if (-not $pending.Wait(7000)) { throw "Timed out at frame $frame." }
            if ($pending.Result -le 0) { throw "Decoder returned EOF at frame $frame." }
            $offset += $pending.Result
        }
        if ($frame -eq 1) { $first = $clock.ElapsedMilliseconds }
        $width = [BitConverter]::ToInt32($header, 0)
        $height = [BitConverter]::ToInt32($header, 4)
        if ("${width}x${height}" -ne $target) { throw "Unexpected frame dimensions $width x $height." }
        $upper = [long](4 * (($height / 4) * $width + $width / 2))
        $lower = [long](4 * ((3 * $height / 4) * $width + $width / 2))
        if ($view.ReadByte($upper + 2) -lt 210 -or $view.ReadByte($upper) -gt 45 -or
            $view.ReadByte($lower) -lt 210 -or $view.ReadByte($lower + 2) -gt 45) {
            throw "Unexpected BGRX colours or orientation at frame $frame."
        }
        if ($frame -eq 4) {
            # Pause without acknowledging a borrowed frame. A decoder must
            # never race ahead and overwrite that frame or write another header.
            $cpu = $process.TotalProcessorTime
            Start-Sleep -Milliseconds 250
            if ($process.HasExited -or ($process.TotalProcessorTime - $cpu).TotalMilliseconds -gt 220) {
                throw 'Paused decoder unexpectedly exited or spun.'
            }
        }
        $writer.Write([byte]($frame -lt 9))
        $writer.Flush()
    }
    if (-not $process.WaitForExit(2500) -or $process.ExitCode -ne 0) { throw 'Worker did not exit cleanly.' }
    "PASS video worker · $source to $target · first frame $first ms · 9 frames (6 + loop) · red over blue · clean shutdown"
}
finally {
    if ($null -ne $process -and -not $process.HasExited) { $process.Kill(); $null = $process.WaitForExit(2500) }
    if ($null -ne $writer) { $writer.Dispose() }
    if ($null -ne $process) { $process.Dispose() }
    if ($null -ne $view) { $view.Dispose() }
    if ($null -ne $map) { $map.Dispose() }
    if ([IO.File]::Exists($video)) { Remove-Item -LiteralPath $video -Force }
}
