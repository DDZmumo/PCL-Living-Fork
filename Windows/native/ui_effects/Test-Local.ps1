#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Run from a restored checkout. Use only test executables; never start an interactive user profile.
[CmdletBinding()]
param(
    [ValidateSet('Core', 'Gpu', 'Motion', 'Media', 'Idle', 'Sleep', 'GameMemory', 'FirstSwitch', 'Profile', 'Composition', 'Package')]
    [string] $Suite = 'Core',
    [switch] $Standard,
    [switch] $Build,
    [string] $Bundle,
    [ValidateRange(1, 5)] [int] $Rounds = 5,
    [switch] $OnScreen,
    [switch] $Upload,
    [switch] $Short
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$target = if ($Standard) { 'ui-standard' } else { 'ui-prototype' }
$output = Join-Path $root "artifacts/ui-rendering-local/checks/$target/$Suite"
if ($Upload -and $Suite -ne 'Composition') { throw '-Upload is only for Composition.' }
if ($Suite -eq 'Composition') { $OnScreen = $true }
if (($OnScreen -or $Short) -and $Suite -notin 'Profile','Composition') { throw 'Choose Profile or Composition.' }
if ($Upload) { $output += '-Upload' }
if ($OnScreen) { $output += '-OnScreen' }
if ($Short) { $output += '-Short' }
$native = Join-Path $root 'artifacts/ui-rendering-local/native'
$wpf = 'Windows/tests/PCLLF.Modern.Wpf.Tests'
$facade = 'Windows/tests/PCLLF.Native.Facade.Tests'
$main = Join-Path $root "Windows/modern/Main/bin/$target/Release/net10.0-windows/LivingPCL.dll"
$components = Join-Path $root "$wpf/bin/$target/Release/PCLLF.Modern.Wpf.Tests.exe"
$hostTests = Join-Path $root "$facade/bin/$target/Release/PCLLF.Native.Facade.Tests.exe"
if ($Standard -and $Suite -in 'Gpu','Profile','Composition') { throw 'This suite requires the experimental build.' }
if ($Suite -eq 'Package') {
    if (!$Bundle) { throw 'Supply -Bundle with the path of a local, uncompressed LF test package.' }
    $Bundle = (Get-Item -LiteralPath $Bundle).FullName
}
[void][IO.Directory]::CreateDirectory($output)

function Invoke-RenderCheck([string]$Name, [string]$Exe, [string[]]$Arguments, [hashtable]$Variables = @{}) {
    $config = [Diagnostics.ProcessStartInfo]::new($Exe)
    $config.WorkingDirectory = $root
    $config.UseShellExecute = $false
    $config.CreateNoWindow = $true
    $config.RedirectStandardOutput = $true
    $config.RedirectStandardError = $true
    # Do not accidentally enter an interactive preview or inherit another benchmark's flags.
    foreach ($key in @($config.Environment.Keys)) {
        if ($key -like 'PCLLF_*') { [void]$config.Environment.Remove($key) }
    }
    $config.Environment['PCL_NATIVE_REPOSITORY_ROOT'] = $root
    $config.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $config.Environment['DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE'] = '1'
    foreach ($item in $Variables.GetEnumerator()) { $config.Environment[$item.Key] = [string]$item.Value }
    foreach ($argument in $Arguments) { $config.ArgumentList.Add($argument) }
    $file = Join-Path $output "$Name.log"
    $process = [Diagnostics.Process]::Start($config)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        [IO.File]::WriteAllText($file, $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult())
        if ($process.ExitCode) { throw "$Name failed ($($process.ExitCode)). See $file" }
        Write-Output "PASS $Name"
    } finally { $process.Dispose() }
}

function Invoke-RenderGroup([string]$Name, [string]$Group, [hashtable]$Variables = @{}, [switch]$Cpu) {
    $arguments = @('--groups', $Group)
    if ($Cpu) { $arguments += '--ui-effects=cpu' }
    Invoke-RenderCheck $Name $hostTests $arguments $Variables
}

if ($Build) {
    if (!$Standard) { & (Join-Path $PSScriptRoot 'Build.ps1') }
    $opts = @('-c','Release','--no-restore','-m:1','-p:NuGetAudit=false',"-p:EnableUiEffectsPrototype=$(!$Standard)")
    Invoke-RenderCheck build-main dotnet (@('build','Windows/modern/Main/PCL-Living-Fork.Modern.csproj') + $opts +
        "-p:OutputPath=bin/$target/Release/net10.0-windows/")
    Invoke-RenderCheck build-wpf dotnet (@('build',"$wpf/PCLLF.Modern.Wpf.Tests.csproj") + $opts + "-p:OutputPath=bin/$target/Release/")
    Invoke-RenderCheck build-facade dotnet (@('build',"$facade/PCLLF.Native.Facade.Tests.csproj") + $opts +
        "-p:LauncherMainAssembly=$main" + "-p:OutputPath=bin/$target/Release/")
}
foreach ($path in $main, $components, $hostTests) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path. Run with -Build first." }
}
switch ($Suite) {
    Core {
        Invoke-RenderCheck components $components @($root)
        Invoke-RenderCheck static-plane $components @($root, '--ui-static') @{PCLLF_D3D='static'}
        Invoke-RenderCheck static-cpu $components @($root, '--ui-static', '--ui-effects=cpu') @{PCLLF_D3D='static'}
        Invoke-RenderCheck motion-planes $components @($root, '--ui-motion-planes') @{PCLLF_D3D='motion'}
        Invoke-RenderCheck motion-cpu $components @($root, '--ui-motion-planes', '--ui-effects=cpu') @{PCLLF_D3D='motion'}
        Invoke-RenderCheck composition $components @($root, '--ui-composition')
        Invoke-RenderCheck software $components @($root, '--ui-software')
        Invoke-RenderCheck safe $components @($root, '--ui-effects-session', '--ui-effects=cpu')
        foreach ($mode in 'scene','resize','B','decor','audio') {
            Invoke-RenderGroup $mode 'glass-modal-lifecycle' @{PCLLF_RENDER_BENCH=$mode}
        }
        Invoke-RenderGroup classic 'shell-switch-memory' @{PCLLF_CLASSIC_MATERIAL=1}
        Invoke-RenderGroup safe-shell 'glass-shell' -Cpu
    }
    Gpu {
        $digest = (Get-Content (Join-Path $native 'manifest.json') -Raw | ConvertFrom-Json).probe.sha256
        if (!$digest -or $digest -ne (Get-FileHash -LiteralPath (Join-Path $native 'ui_effects.dll')).Hash) {
            throw 'Rebuild the local probe before running GPU tests.'
        }
        Invoke-RenderCheck motion-hardware $components @($root, '--ui-motion-hardware') @{PCLLF_D3D='motion'}
        Invoke-RenderGroup motion-rail 'glass-rail-layout' @{PCLLF_D3D='rail';PCLLF_TEST_MOTION_GPU='1'}
        Invoke-RenderGroup motion-modal 'glass-modal-lifecycle' @{PCLLF_D3D='modal';PCLLF_TEST_MOTION_GPU='1'}
        Invoke-RenderCheck pixels $components @($root, '--ui-pixels')
        foreach ($value in 'cpu','missing','bad-hash') {
            Invoke-RenderCheck $value $components @($root, '--ui-effects-probe', $value)
        }
        Invoke-RenderCheck recovery $components @($root, '--ui-effects-probe', $digest) @{PCLLF_UI_RECOVERY=1}
        Invoke-RenderCheck variants $components @($root, '--ui-effects-probe', $digest) @{PCLLF_UI_VARIANTS=1}
        foreach ($mode in 'shader','palette','faults') {
            Invoke-RenderGroup $mode 'glass-modal-lifecycle' @{PCLLF_RENDER_BENCH=$mode}
        }
        Invoke-RenderGroup contrast 'glass-low-opacity-contrast' @{PCLLF_RENDER_PALETTE=1}
    }
    Motion {
        Invoke-RenderGroup motion 'shell-switch-memory' @{PCLLF_MOTION_REPLAY=1}
        Invoke-RenderGroup edges 'glass-window' @{PCLLF_MODAL_PROBE='edges'}
        Invoke-RenderGroup alloc 'glass-modal-lifecycle' @{PCLLF_RENDER_BENCH='alloc'}
        Invoke-RenderGroup page 'glass-modal-lifecycle' @{PCLLF_RENDER_BENCH='page'}
        Invoke-RenderGroup switches 'shell-switch-memory' @{PCLLF_RENDER_SWITCH_SOAK=1;PCLLF_SHELL_MEMORY=1}
        foreach ($group in 'glass-startup-rail','glass-rail-layout','glass-onboarding-tour','glass-favorite-note-motion') {
            Invoke-RenderGroup $group $group
        }
    }
    Media {
        foreach ($clip in 'perf-video','perf-uhd') {
            $sample = (Get-Item -LiteralPath (Join-Path $root "artifacts/idle-investigation/$clip.mp4")).FullName
            Invoke-RenderGroup $clip 'glass-window' @{PCLLF_VIDEO_WALLPAPER_SAMPLE=$sample;PCLLF_VIDEO_SOAK='matrix';PCLLF_CLOSE_REPLAY=1}
        }
        Invoke-RenderGroup handoff 'glass-window' @{PCLLF_RENDER_HANDOFF=(Join-Path $root 'artifacts/idle-investigation/perf-video.mp4')}
        Invoke-RenderGroup audio-device 'glass-modal-lifecycle' @{PCLLF_RENDER_BENCH='audio-device'}
    }
    Idle {
        Invoke-RenderGroup workbench 'glass-window' @{PCLLF_LAUNCHER_IDLE=1;PCLLF_IDLE_REPEAT=1}
    }
    GameMemory {
        # No game, credentials or external wallpaper required. Keep foreground/background
        # comparisons in separate processes so a previous working-set trim cannot bias them.
        Invoke-RenderGroup 'pending-transfer' 'glass-window' @{PCLLF_GAME_MEMORY_REPLAY='busy'}
        Invoke-RenderGroup 'sustained' 'glass-window' @{PCLLF_GAME_MEMORY_REPLAY='sustained'}
        for ($round=1; $round -le $Rounds; $round++) {
            foreach ($state in 'visible','hidden') {
                Invoke-RenderGroup "memory-$state-$round" 'glass-window' @{PCLLF_GAME_MEMORY_REPLAY=$state}
            }
        }
    }
    Sleep {
        $sample = (Get-Item -LiteralPath (Join-Path $root 'artifacts/idle-investigation/perf-uhd.mp4')).FullName
        for ($round=1; $round -le $Rounds; $round++) {
            Invoke-RenderGroup "suspend-$round" 'glass-window' @{PCLLF_BACKGROUND_REPLAY=$sample;PCLLF_BACKGROUND_BENCH=1}
        }
    }
    FirstSwitch {
        Invoke-RenderGroup return 'glass-window' @{PCLLF_SHELL_COST='classic';PCLLF_SHELL_VERIFY=1;PCLLF_HOT_SHELL=1}
        for ($round=1; $round -le $Rounds; $round++) {
            foreach ($targetShell in 'classic','modern') {
                foreach ($warm in @((($round+1)%2), ($round%2))) {
                    Invoke-RenderGroup "$targetShell-$round-$warm" 'glass-window' @{
                        PCLLF_SHELL_COST=$targetShell;PCLLF_HOT_SHELL=$warm;PCLLF_SWITCH_PREVIOUS=1
                    }
                }
            }
        }
    }
    Composition {
        Invoke-RenderCheck abi $components @($root, '--ui-composition')
        Invoke-RenderCheck interop $components @($root, '--ui-composition-hardware') @{PCLLF_D3D='both'}
        $order = 'ABCD','BCDA','CDAB','DABC','ACBD'
        $names = @{A='off'; B='video'; C='page'; D='both'}
        foreach ($clip in 'perf-video','perf-uhd') {
            $sample = (Get-Item -LiteralPath (Join-Path $root "artifacts/idle-investigation/$clip.mp4")).FullName
            for ($round=1; $round -le $Rounds; $round++) {
                foreach ($letter in $order[$round-1].ToCharArray()) {
                    $choice = $names[[string]$letter]
                    $variables = @{
                        PCLLF_RENDER_BENCH='stress'; PCLLF_PROFILE_MODE='C'; PCLLF_PROFILE_ONSCREEN='1'
                        PCLLF_D3D=$choice; PCLLF_PROFILE_VIDEO=$sample; PCLLF_D3D_TIMINGS='1'
                    }
                    if ($Short) { $variables.PCLLF_PROFILE_SHORT = '1' }
                    if ($Upload) { $variables.PCLLF_D3D_DECODE = 'upload' }
                    Invoke-RenderGroup "$clip-$round-$choice" 'glass-modal-lifecycle' $variables
                }
            }
        }
    }
    Profile {
        $order = 'ABCD','BCDA','CDAB','DABC','ACBD'
        for ($round=1; $round -le $Rounds; $round++) {
            foreach ($mode in $order[$round-1].ToCharArray()) {
                $variables = @{PCLLF_RENDER_BENCH='stress'; PCLLF_PROFILE_MODE=$mode}
                if ($OnScreen) { $variables.PCLLF_PROFILE_ONSCREEN = '1' }
                if ($Short) { $variables.PCLLF_PROFILE_SHORT = '1' }
                Invoke-RenderGroup "round-$round-$mode" 'glass-modal-lifecycle' $variables
            }
        }
    }
    Package {
        $kind = if ($Standard) { 'bundle-plain' } else { 'bundle' }
        Invoke-RenderGroup $kind 'glass-modal-lifecycle' @{PCLLF_RENDER_BENCH=$kind;PCLLF_UI_BUNDLE=$Bundle}
    }
}
Write-Output "Logs in $output"
