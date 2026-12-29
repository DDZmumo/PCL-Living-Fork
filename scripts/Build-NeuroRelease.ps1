#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Build locally only. The ZIP carries the same framework-dependent EXE as the
# special-edition updater. No legacy bridge or files from a running installation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$OutputPath,
    [ValidateNotNullOrEmpty()][string]$DotNetPath = 'dotnet',
    [switch]$OfficialRelease
)

$ErrorActionPreference = 'Stop'
$output = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutputPath, $PWD.Path))
if (Test-Path -LiteralPath $output) { throw 'Choose a new directory for the Neuro-sama release.' }
$artifacts = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts'
$work = Join-Path $artifacts ('NeuroRelease-' + [Guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$inspector = Join-Path $work 'inspector'
$dotnet = (Get-Command -Name $DotNetPath -CommandType Application | Select-Object -First 1).Source
if (!$dotnet) { throw 'The .NET 10 SDK is required.' }

[IO.Directory]::CreateDirectory($artifacts) | Out-Null
if ([IO.File]::GetAttributes($artifacts) -band [IO.FileAttributes]::ReparsePoint) {
    throw 'The release staging root must not be a link.'
}
New-Item -ItemType Directory -Path $work | Out-Null
try {
    & (Join-Path $PSScriptRoot 'Build-ModernRelease.ps1') -Configuration Release -NeuroScene -Slim -OutputPath $publish -DotnetPath $dotnet -OfficialRelease:$OfficialRelease
    $files = @(Get-ChildItem -LiteralPath $publish -Force)
    # WebView2 adds XML API documentation. No sidecar binaries or directories
    # are permitted, since users must be able to run the single EXE.
    $unexpected = @($files | Where-Object {
        $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($_.Extension -notin '.exe', '.pdb' -and $_.Name -cnotmatch '\AMicrosoft\.Web\.WebView2\.(?:Core|WinForms|Wpf)\.xml\z')
    })
    $executables = @($files | Where-Object Extension -eq '.exe')
    if ($unexpected.Count -or $executables.Count -ne 1) { throw 'Unexpected Neuro single-file publish layout.' }
    $payload = $executables[0]

    $project = Join-Path $PSScriptRoot 'native-update-inspector/NativeUpdateInspector.csproj'
    & $dotnet build $project -c Release --output $inspector --artifacts-path (Join-Path $work 'build') --disable-build-servers -nodeReuse:false -m:1 -warnaserror -v:q
    if ($LASTEXITCODE) { throw 'The native update inspector failed to build.' }
    $result = & $dotnet (Join-Path $inspector 'NativeUpdateInspector.dll') --neuro-slim $payload.FullName
    if ($LASTEXITCODE) { throw 'The special-edition executable failed native bundle verification.' }
    $identity = ($result -join [Environment]::NewLine) | ConvertFrom-Json
    if ($identity.AssemblyName -cne 'LivingPCL' -or $identity.EntryPath -cne 'LivingPCL.dll' -or $identity.Product -cne 'PCL Living Fork') {
        throw 'Unexpected product or assembly identity.'
    }
    $tag = [string]$identity.ProductVersion
    if ($tag.Length -gt 30 -or $tag -cnotmatch '\Aneuro-v((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\z') {
        throw 'Expected a neuro-vX.Y product version.'
    }
    $number = $Matches[1]
    $parsed = $null
    if (![Version]::TryParse($number, [ref]$parsed)) { throw 'Invalid Neuro-sama release version.' }
    $stem = "PCL-Living-Fork-neurosamasp-$number"
    $fileName = "$stem.exe"
    if ($payload.Name -cne $fileName) { throw 'The executable name does not match its embedded version.' }
    $zipName = "$stem-win-x64.zip"
    $archive = Join-Path $work $zipName
    $exeHash = (Get-FileHash -LiteralPath $payload.FullName -Algorithm SHA256).Hash.ToLowerInvariant()

    $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $payload.FullName, $fileName, [IO.Compression.CompressionLevel]::SmallestSize) | Out-Null
    } finally { $zip.Dispose() }

    # Hash the uncompressed entry without staging another full copy on disk.
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        if ($zip.Entries.Count -ne 1 -or $zip.Entries[0].FullName -cne $fileName -or $zip.Entries[0].Length -ne $payload.Length) {
            throw 'The ZIP must contain exactly one matching root-level executable.'
        }
        $stream = $zip.Entries[0].Open()
        try {
            if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ine $exeHash) {
                throw 'ZIP content and standalone executable differ.'
            }
        } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
    $zipHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()

    New-Item -ItemType Directory -Path $output | Out-Null
    $hashes = foreach ($item in @($payload, (Get-Item -LiteralPath $archive))) {
        $path = Join-Path $output $item.Name
        [IO.File]::Copy($item.FullName, $path, $false)
        $expected = if ($item.Name -ceq $fileName) { $exeHash } else { $zipHash }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $expected) {
            throw "Release file verification failed: $($item.Name)"
        }
        "$expected  $($item.Name)"
    }
    [IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS.txt'), [string[]]$hashes, [Text.UTF8Encoding]::new($false))
    Write-Output "Verified $tag for Windows x64 (.NET 10 Desktop Runtime): $output"
} finally {
    # Only the per-build scratch directory is disposable. Never clean the
    # caller's output path or an existing launcher directory.
    if (Test-Path -LiteralPath $work -PathType Container) {
        $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
        if ([IO.Path]::GetDirectoryName($resolved) -ine $artifacts -or
            [IO.Path]::GetFileName($resolved) -cnotmatch '\ANeuroRelease-[0-9a-f]{32}\z' -or
            ([IO.File]::GetAttributes($resolved) -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected Neuro release cleanup path.'
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
