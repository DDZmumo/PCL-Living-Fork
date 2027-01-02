# SPDX-License-Identifier: MPL-2.0
# Build an isolated probe and a separate Dev-only runtime. Neither DLL ships as a loose file.
$ErrorActionPreference = 'Stop'
$stage = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../artifacts/ui-rendering-local/native'))
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $locator -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'MSVC x64 build tools required.' }
$vc = (Get-ChildItem -LiteralPath "$vs/VC/Tools/MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10'
$ver = (Get-ChildItem -LiteralPath "$sdk/Include" -Directory | Where-Object {Test-Path "$sdk/bin/$($_.Name)/x64/fxc.exe"} |
    Sort-Object Name -Descending | Select-Object -First 1).Name
$inc = @("/I$vc/include","/I$sdk/Include/$ver/ucrt","/I$sdk/Include/$ver/um","/I$sdk/Include/$ver/shared","/I$sdk/Include/$ver/winrt","/I$stage")
$lib = @("/LIBPATH:$vc/lib/x64","/LIBPATH:$sdk/Lib/$ver/ucrt/x64","/LIBPATH:$sdk/Lib/$ver/um/x64")
[IO.Directory]::CreateDirectory($stage) | Out-Null
Push-Location -LiteralPath $stage
try {
    $shaders = @('GlassComposite','SceneBlur','SpectrumBars','SpectrumLine','AmbientGlow','RailReveal','MotionFade','BubbleDissolve','Tide','ClassicWater')
    $source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../src/WPF/Shared/ModernCore/Glass/Effects/GlassCompositeEffect.cs'))
    $assets = foreach ($shader in $shaders) {
        & "$sdk/bin/$ver/x64/fxc.exe" /nologo /O3 /Gec /WX /T ps_2_0 /E main /Fo "$shader.ps" "$PSScriptRoot/$shader.hlsl" | Out-Host
        if ($LASTEXITCODE) { throw "$shader compilation failed" }
        $digest = (Get-FileHash -LiteralPath "$stage/$shader.ps" -Algorithm SHA256).Hash
        $pattern = 'UiEffects\.Load\("' + [regex]::Escape($shader) + '",\s*"([A-F0-9]{64})"'
        $expected = [regex]::Match($source, $pattern).Groups[1].Value
        if ($expected -cne $digest) { throw "$shader bytecode differs from its approved SHA256 ($digest). Verify compiler and pixels before updating the loader." }
        [ordered]@{ name = "$shader.ps"; sha256 = $digest; profile = 'ps_2_0'; entry = 'main'; source = "$shader.hlsl" }
    }
    foreach ($entry in 'Fullscreen','Opaque','FrostDown','Blur') {
        $profile = if ($entry -eq 'Fullscreen') { 'vs_5_0' } else { 'ps_5_0' }
        & "$sdk/bin/$ver/x64/fxc.exe" /nologo /O3 /Ges /WX /T $profile /E $entry /Vn "code_$entry" /Fh "$entry.h" "$PSScriptRoot/Frost.hlsl"
        if ($LASTEXITCODE) { throw "Failed to compile $entry" }
    }
    foreach ($entry in 'Down','Up','Quad','Decor') {
        $profile = if ($entry -eq 'Quad') { 'vs_5_0' } else { 'ps_5_0' }
        & "$sdk/bin/$ver/x64/fxc.exe" /nologo /O3 /Ges /WX /T $profile /E $entry /Vn "code_$entry" /Fh "$entry.h" "$PSScriptRoot/Variants.hlsl"
        if ($LASTEXITCODE) { throw "Failed to compile $entry" }
    }
    & "$vc/bin/Hostx64/x64/cl.exe" /nologo /std:c++17 /LD /O2 /MT /EHsc /W4 /WX /utf-8 /DUNICODE /D_UNICODE @inc "$PSScriptRoot/bridge.cpp" /link /Brepro /OPT:REF /OPT:ICF /OUT:ui_effects.dll @lib user32.lib d3d11.lib d3d9.lib dxgi.lib dxguid.lib
    if ($LASTEXITCODE) { throw 'UI effect bridge failed to compile.' }
    # Only the Dev component is embedded. Leave readback, test kernels and probes out.
    & "$vc/bin/Hostx64/x64/cl.exe" /nologo /std:c++17 /LD /O2 /MT /EHsc /W4 /WX /utf-8 /DUNICODE /D_UNICODE /DPCLLF_UI_RUNTIME @inc "$PSScriptRoot/bridge.cpp" "$PSScriptRoot/page.cpp" /link /Brepro /OPT:REF /OPT:ICF /OUT:pcllf_composition.dll @lib user32.lib d3d11.lib d3d9.lib dxgi.lib dxguid.lib dcomp.lib mfplat.lib mfuuid.lib
    if ($LASTEXITCODE) { throw 'Dev composition component failed to compile.' }
    $runtime = Get-FileHash -LiteralPath "$stage/pcllf_composition.dll" -Algorithm SHA256
    $dll = Get-FileHash -LiteralPath "$stage/ui_effects.dll" -Algorithm SHA256
    $manifest = [ordered]@{
        sdk = $ver
        msvc = [IO.Path]::GetFileName($vc)
        target = 'win-x64'
        shaders = $assets
        composition = [ordered]@{ name = 'pcllf_composition.dll'; sha256 = $runtime.Hash; shipping = $false }
        probe = [ordered]@{ name = 'ui_effects.dll'; sha256 = $dll.Hash; abi = 'ui_v1'; shipping = $false }
    }
    [IO.File]::WriteAllText((Join-Path $stage 'manifest.json'), ($manifest | ConvertTo-Json -Depth 4))
    $dll
    foreach ($shader in $shaders) { Get-FileHash -LiteralPath "$stage/$shader.ps" -Algorithm SHA256 }
} finally { Pop-Location }
