#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# No restore, build targets or product code execution.
param([string]$DotNet, [switch]$ExistingRelease)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$main = 'modern/Main/PCL-Living-Fork.Modern.csproj'
$output = if ($ExistingRelease) { 'bin/Release/net10.0-windows/' } else { 'bin/local-ci/Release/net10.0-windows/' }
$distribution = Join-Path $root "modern/Main/$output"
$reportDir = Join-Path $root 'artifacts/phase1/assemblies'
$reportName = if ($ExistingRelease) { 'inventory-release.json' } else { 'inventory.json' }

# Use the same SDK discovery order as Test-LocalCi.py.
if (!$DotNet -and $env:DOTNET_ROOT) {
    $DotNet = Join-Path $env:DOTNET_ROOT $(if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' })
}
if (!$DotNet -and $IsWindows) {
    foreach ($candidate in "$HOME/.dotnet", "$HOME/.codex/tools/dotnet10") {
        if ((Test-Path -LiteralPath "$candidate/dotnet.exe") -and (Test-Path "$candidate/sdk/10.0.*")) {
            $DotNet = "$candidate/dotnet.exe"
            break
        }
    }
}
if (!$DotNet) { $DotNet = 'dotnet' }

function Get-RepositoryPath([string]$file) {
    $path = [IO.Path]::GetRelativePath($root, $file).Replace('\', '/')
    if ($path.StartsWith('../') -or [IO.Path]::IsPathRooted($path)) {
        throw 'Unexpected source outside this checkout. Inspect a normal local-ci build without external inputs.'
    }
    $path
}

function Get-EvaluatedProject([string]$project) {
    $properties = 'AssemblyName,TargetFramework,OutputType,StartupObject,UseWPF,UseWindowsForms,DefineConstants,EnableDefaultCompileItems,EnableLegacyLink,EnableUiEffectsPrototype,LFOfficialRelease,ApplicationIcon,ApplicationManifest'
    $items = 'Compile,ProjectReference,Page,ApplicationDefinition,Resource,EmbeddedResource,CustomAdditionalCompileInputs,FrameworkReference,PackageReference,Reference,InternalsVisibleTo,OriginalClassicMarkup'
    $options = @('-nologo', '-nodeReuse:false', '-p:Configuration=Release', "-getProperty:$properties", "-getItem:$items")
    if (!$ExistingRelease) { $options += '-p:ContinuousIntegrationBuild=true', "-p:OutputPath=$output" }
    $json = & $DotNet msbuild $project @options
    if ($LASTEXITCODE) { throw "Could not evaluate $project" }
    $evaluation = $json | ConvertFrom-Json
    $result = [ordered]@{ Project = $project; Properties = $evaluation.Properties }
    foreach ($kind in $items.Split(',')) {
        $result[$kind] = @(foreach ($item in $evaluation.Items.$kind) {
            if ($kind -in 'FrameworkReference','PackageReference','Reference','InternalsVisibleTo') {
                $item.Identity
                continue
            }
            $entry = [ordered]@{ Path = Get-RepositoryPath $item.FullPath }
            foreach ($key in 'Link','LogicalName','Aliases','PrivateAssets') {
                if ($item.$key) { $entry[$key] = $item.$key }
            }
            $entry
        })
    }
    $result
}

function Get-ManifestInventory($pe, $reader) {
    foreach ($handle in $reader.ManifestResources) {
        $resource = $reader.GetManifestResource($handle)
        $name = $reader.GetString($resource.Name)
        $entry = [ordered]@{ Name = $name }
        if ($resource.Implementation.IsNil -and $name.EndsWith('.resources')) {
            # Enumerate keys only. Never request a resource value or instantiate a packaged type.
            $block = $pe.GetSectionData($pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
            $blob = $block.GetReader($resource.Offset, $block.Length - $resource.Offset)
            $bytes = $blob.ReadBytes($blob.ReadInt32())
            $resources = [Resources.ResourceReader]::new([IO.MemoryStream]::new($bytes, $false))
            try {
                $iterator = $resources.GetEnumerator()
                $keys = while ($iterator.MoveNext()) { $iterator.Key }
                $entry.Keys = @($keys | Sort-Object -CaseSensitive)
            } finally { $resources.Dispose() }
        }
        $entry
    }
}

function Get-BoundaryTypes($reader) {
    # Same namespace and type name can denote separate CLR types in the two frontends.
    $names = 'McInstance','ModLoader','LoaderTask','LauncherApplicationServices','ModLaunch',
        'LaunchApplicationService','AccountApplicationService','InstanceSelectionApplicationService',
        'TaskApplicationService','LegacyLaunchHost','ResourcePageController','LegacyModPage',
        'ClassicApplicationResources','MusicRuntime','LegacyMinecraftService','InstanceCatalogReader','InstanceCatalogService'
    foreach ($handle in $reader.TypeDefinitions) {
        $type = $reader.GetTypeDefinition($handle)
        $typeName = $reader.GetString($type.Name)
        if ($typeName.Split('`')[0] -notin $names) { continue }
        while ($type.IsNested) {
            $type = $reader.GetTypeDefinition($type.GetDeclaringType())
            $typeName = $reader.GetString($type.Name) + '+' + $typeName
        }
        $reader.GetString($type.Namespace) + '.' + $typeName
    }
}

function Get-BinaryInventory($project) {
    $name = $project.Properties.AssemblyName
    $file = Join-Path $distribution "$name.dll"
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($file))
    try {
        $reader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        if ($reader.GetString($reader.GetAssemblyDefinition().Name) -cne $name) { throw "Assembly identity mismatch in $file" }
        $references = foreach ($handle in $reader.AssemblyReferences) {
            $reader.GetString($reader.GetAssemblyReference($handle).Name)
        }
        $codeView = $pe.ReadDebugDirectory() | Where-Object Type -eq 'CodeView'
        $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream(
            [IO.File]::OpenRead([IO.Path]::ChangeExtension($file, '.pdb')))
        try {
            $pdb = $provider.GetMetadataReader()
            $id = [Reflection.Metadata.BlobContentId]::new($pdb.DebugMetadataHeader.Id)
            if ($pe.ReadCodeViewDebugDirectoryData($codeView).Guid -ne $id.Guid -or $codeView.Stamp -ne $id.Stamp) {
                throw "PDB does not belong to $file"
            }
            $sources = @{}
            $documents = foreach ($handle in $pdb.Documents) {
                $doc = $pdb.GetDocument($handle)
                $path = $pdb.GetString($doc.Name).Replace('\', '/')
                if ($path.StartsWith('/_/')) {
                    # Deterministic CI paths are rooted separately inside the pinned submodule.
                    $path = $path.Substring(3)
                    if ($name -eq 'MeloongCore') { $path = "MeloongCore/$path" }
                } else { $path = Get-RepositoryPath $path }
                if ($path.EndsWith('.cs') -and $path -notmatch '/obj/') {
                    if ($pdb.GetGuid($doc.HashAlgorithm) -ne [guid]'8829d00f-11b8-4213-878b-770e8597ac16') {
                        throw "Expected SHA-256 source checksums in $name.pdb"
                    }
                    $sources[$path] = [Convert]::ToHexString($pdb.GetBlobBytes($doc.Hash))
                }
                $path
            }
            # Hash only evaluated source files. Generated files can be virtual or rebuilt under obj.
            $changed = foreach ($item in $project.Compile) {
                if ($item.Path -match '/obj/') { continue }
                $hash = (Get-FileHash -LiteralPath (Join-Path $root $item.Path) -Algorithm SHA256).Hash
                if ($sources[$item.Path] -ne $hash) { $item.Path }
                $sources.Remove($item.Path)
            }
            [ordered]@{
                Mvid = $reader.GetGuid($reader.GetModuleDefinition().Mvid)
                AssemblyRef = @($references | Sort-Object)
                BoundaryTypes = @(Get-BoundaryTypes $reader)
                Manifest = @(Get-ManifestInventory $pe $reader)
                Documents = @($documents)
                ChangedOrMissingInPdb = @($changed)
                ExtraSourcesInPdb = @($sources.Keys | Sort-Object)
            }
        } finally { $provider.Dispose() }
    } finally { $pe.Dispose() }
}

Push-Location -LiteralPath $root
try {
    $sdk = & $DotNet --version
    if ($LASTEXITCODE -or $sdk -notlike '10.*') { throw 'Set -DotNet to the .NET 10 SDK executable.' }
    $pending = [Collections.Generic.Queue[string]]::new()
    $pending.Enqueue($main)
    $projects = [ordered]@{}
    $stale = @()
    while ($pending.Count) {
        $path = $pending.Dequeue()
        if ($projects.Contains($path)) { continue }
        $project = Get-EvaluatedProject $path
        foreach ($ref in $project.ProjectReference) { $pending.Enqueue($ref.Path) }
        $project.Binary = Get-BinaryInventory $project
        $projects[$path] = $project
        if ($project.Binary.ChangedOrMissingInPdb.Count -or $project.Binary.ExtraSourcesInPdb.Count) {
            $stale += $project.Properties.AssemblyName
        }
    }
    $productNames = $projects.Values.Properties.AssemblyName
    foreach ($project in $projects.Values) {
        foreach ($reference in $project.ProjectReference) {
            $reference.AssemblyName = $projects[$reference.Path].Properties.AssemblyName
        }
        $project.Binary.ProductReferences = @($project.Binary.AssemblyRef | Where-Object { $_ -in $productNames })
    }
    $report = [ordered]@{
        Head = git rev-parse HEAD
        Sdk = $sdk
        Distribution = Get-RepositoryPath $distribution
        Projects = @($projects.Values)
    }
    [void][IO.Directory]::CreateDirectory($reportDir)
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $reportDir $reportName) -Encoding utf8
    foreach ($project in $projects.Values) {
        [pscustomobject]@{
            Assembly = $project.Properties.AssemblyName
            Compile = $project.Compile.Count
            Link = @($project.Compile | Where-Object Link).Count
            Page = $project.Page.Count
            App = $project.ApplicationDefinition.Count
            Resource = $project.Resource.Count
            Manifest = $project.Binary.Manifest.Count
            GeneratedCs = @($project.Binary.Documents -match '/obj/.+\.cs$').Count
        }
    }
    if ($stale) { throw "Source/PDB mismatch in $($stale -join ', '). See $reportDir/$reportName and refresh the build." }
} finally { Pop-Location }
