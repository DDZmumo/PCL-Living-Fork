// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using PCLLF.MMCC.Core;

namespace PCLCS.Applications;

public sealed partial class InstalledGameService {
    private async Task<LaunchSummary> LaunchManagedAsync(InstalledGameOptions options, MmcInstanceInspection inspection,
        bool planOnly, CancellationToken cancellationToken) {
        var target = ManagedTarget(inspection);
        var version = new McVersion(inspection.Manifest!.Components);
        var player = OfflineLoginPolicy.Authorize(options.Player, version.Vanilla, false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = cancellation.Token;
        var lifetime = session.TryBeginLaunch(target) ?? throw new IOException("实例正在使用。");
        try {
            lifetime.ArmCancellation(cancellation.Cancel);
            var instance = DirectoryBinding.Capture(target.Version);
            var game = DirectoryBinding.Capture(target.Game);
            var saved = await MmcSavedSourceStore.LoadAsync(inspection.Paths!, inspection.Definition!, token).ConfigureAwait(false);
            var preferences = ManagedPreferences.Read(inspection, saved.PackageConfiguration, token);
            if (preferences.RequiresCommandConfirmation)
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Commands);
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("受管会话需要 Windows Java 入口和进程身份检查。");

            var javaPreference = preferences.JavaPreference(options.JavaPath);
            // Do not probe JavaPath from an untrusted package or an old computer.
            var candidates = javaPreference.Force ? [] : JavaCatalog.LocalCandidates()
                .Where(path => Path.IsPathFullyQualified(path) && File.Exists(path))
                .Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(folder => new Java(folder)).ToArray();
            var selected = await MmcJavaRuntimeSelector.SelectAsync(target.Version, inspection.Definition!,
                saved.Resolved.Resolution.Profile!, javaPreference, candidates, token).ConfigureAwait(false);
            if (selected.RequiresVariantAdoption)
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Variant);
            string java = selected.RuntimeJava.ExecutablePath;
            // Desktop runtime maintenance consults the desktop's durable pin store. Keep this
            // isolated host out of that pool instead of creating an invisible workspace pin for it.
            string desktopRuntime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ".minecraft", "runtime") + Path.DirectorySeparatorChar;
            if (java.StartsWith(desktopRuntime, StringComparison.OrdinalIgnoreCase))
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Java);
            var extra = ManagedGameArguments(preferences.Game, selected.CompiledProfile, options, target, version);
            var settings = preferences.Settings(options, extra, selected.RuntimeJava.Bitness);
            instance.Validate();
            game.Validate();
            workspace.Validate();
            preferences.Revalidate();
            var request = new LaunchRequest(target, workspace.Root, new(AccountProvider.Offline, player.Uuid), new(3, java),
                settings.MaximumMemoryMiB, new(settings.ResolutionWidth, settings.ResolutionHeight),
                settings.ExtraGameTokens, options.Server, options.World);
            lifetime.Capture(request);
            CheckDependencies(target.Game, version, selected.Java.Version!, options.Decision, token);
            var result = await PrepareManagedAsync(inspection, saved, selected.Environment,
                MmcRuntimeLaunchBuilder.SupportInputs(settings.WrapperMode), token).ConfigureAwait(false);

            var authority = MmcMutableRuntimeAuthority.ForWorkspace(workspace);
            // Match the LF legacy login's access/client values. An offline account
            // supplies neither an Xbox identifier nor a Microsoft client identity.
            var account = new MmcRuntimeAccountSnapshot(player.Name, player.Uuid, player.Uuid,
                "token:" + player.Uuid + ":" + player.Uuid, "legacy", "{}", clientToken: player.Uuid);
            var runtime = MmcRuntimeLaunchBuilder.CreateRequest(result.Snapshot!, selected.RuntimeJava, settings,
                account, result.Support, authority);
            var (summary, running) = StartManaged(result.Snapshot!, request, preferences, inspection, version,
                selected.Java.Version!, saved.Resolved.Resolution.Profile!, runtime, planOnly, token);
            if (running == null) return summary;
            var observed = await GameProcessRunner.MonitorManagedAsync(session, lifetime, running, token).ConfigureAwait(false);
            return summary with {
                Started = true, Ready = observed.Ready, ProcessId = observed.ProcessId, ExitCode = observed.ExitCode
            };
        } finally {
            lifetime.EndLaunch();
        }
    }

    private ImmutableArray<string> ManagedGameArguments(ImmutableArray<string> arguments, MmcCompiledProfile profile,
        InstalledGameOptions options, LaunchLocation target, McVersion version) {
        if (options.Server == null && options.World == null) return arguments;
        var game = arguments.ToList();
        QuickPlayWorldRules.ApplyManagedTarget(game, profile.GameArguments.Select(arg => arg.Value), version,
            options.World, options.Server, world => VerifyWorld(target.Game, world));
        return game.ToImmutableArray();
    }

    // Admission uses a thread-affine mutex. Never await, publish events or prompt while holding it.
    private (LaunchSummary Summary, MmcRunningSession? Running) StartManaged(MmcPreparedInstanceLaunch prepared,
        LaunchRequest request, ManagedPreferences preferences, MmcInstanceInspection inspection, McVersion version,
        Version javaVersion, MmcResolvedProfile profile, MmcRuntimeLaunchRequest input, bool planOnly, CancellationToken token) {
        var paths = prepared.Paths;
        var definition = prepared.Definition;
        var id = input.Settings.SessionId;
        using var quiet = MmcConfigurationCoordinator.Quiesce(paths.InstanceRoot, token);
        using var lease = MmcAdmissionGate.Acquire(paths.InstanceRoot, definition.InstanceId, TimeSpan.Zero, token);
        void ValidateTarget() {
            token.ThrowIfCancellationRequested();
            workspace.Validate();
            request.Validate(new(paths.InstanceRoot, paths.GameRoot));
            if (request.QuickPlayWorld is { } world) VerifyWorld(paths.GameRoot, world);
            preferences.Revalidate();
        }
        ValidateTarget();
        var runtime = MmcRuntimeLaunchBuilder.BuildPreparedAsync(lease, prepared, input, token).GetAwaiter().GetResult();
        MmcRunningSession? running = null;
        MmcJavaPinStore? pins = null;
        try {
            var classes = MmcClasspathInspector.ObserveAsync(runtime, token).GetAwaiter().GetResult();
            var authority = MmcRuntimeLaunchBuilder.CheckAuthority(runtime, profile, classes);
            preferences.CheckRetainedJava(version, inspection, authority, javaVersion, prepared);
            var plan = Describe(prepared, classes, false);
            var summary = new LaunchSummary(input.Settings.DisplayName, plan.MainClass, javaVersion,
                plan.Libraries, request.MemoryMiB, false, false) { Managed = plan };
            var start = runtime.CreateStartInfo(out int noncePosition);
            void ValidateFinal() {
                ValidateTarget();
                MmcRuntimeLaunchBuilder.ValidateFinalInputs(lease, prepared, runtime, token);
                MmcClasspathInspector.RevalidateManifestInputs(runtime, classes, token);
                token.ThrowIfCancellationRequested();
            }
            if (planOnly) {
                ValidateFinal();
                return (summary, null);
            }
            pins = new MmcJavaPinStore(workspace.Resolve("runtime", ".pcllf-mmc-pins"));
            running = MmcSessions.Launch(lease, new(definition.InstanceId, definition.Generation, runtime.RuntimeInputFingerprint,
                MmcSessions.ObserveExecutable(input.Java.ExecutablePath), MmcSessions.ObserveExecutable(Environment.ProcessPath!),
                start, paths.GameRootLeaf) {
                SessionId = id, RuntimeBinding = runtime.RuntimeBinding, RuntimeAuthority = input.RuntimeAuthority,
                NonceArgumentIndex = noncePosition
            }, ValidateFinal, (sessionId, identity) => pins.Acquire(sessionId, identity, definition.InstanceId, paths.InstanceRoot, token));
            return (summary, running);
        } finally {
            // A durable intent may already represent a live process. Keep its pin and directory until positive exit proof.
            if (running == null) {
                string directory = paths.ResolveRelative(MmcPathRole.Instance, "PCL/MmcSessions/" + id.ToString("N"));
                if (MmcInstancePaths.Attributes(directory) == null)
                    MmcSessionRuntimeDirectories.AbandonUnlaunched(lease, id, runtime.RuntimeBinding, input.RuntimeAuthority);
                else if (pins != null)
                    MmcSessions.Reconcile(lease, id, new MmcSessionProcessInspector(MmcSessionProcessInspector.TryProcessCommandLineNonce),
                        pins.ReleaseVerified, input.RuntimeAuthority);
            }
        }
    }
}
