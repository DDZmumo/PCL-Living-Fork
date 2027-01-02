// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using PCLLF.MMCC.Core;

namespace PCLCS.Applications;

public sealed partial class InstalledGameService {
    private static async Task<LaunchSummary> LaunchManagedCoreAsync(LauncherSession session, ManagedScope scope,
        InstalledGameOptions options, MmcInstanceInspection inspection, bool planOnly, CancellationToken cancellationToken,
        DesktopManagedLogin? login = null) {
        var target = ManagedTarget(scope, inspection);
        var version = new McVersion(inspection.Manifest!.Components);
        var player = login == null ? OfflineLoginPolicy.Authorize(options.Player, version.Vanilla, false) : null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = cancellation.Token;
        var lifetime = session.TryBeginLaunch(target) ?? throw new IOException("实例正在使用。");
        try {
            lifetime.ArmCancellation(cancellation.Cancel);
            login?.OnReserved?.Invoke(lifetime);
            var instance = DirectoryBinding.Capture(target.Version);
            var game = DirectoryBinding.Capture(target.Game);
            var saved = await MmcSavedSourceStore.LoadAsync(inspection.Paths!, inspection.Definition!, token).ConfigureAwait(false);
            var preferences = ManagedPreferences.Read(inspection, saved.PackageConfiguration, token);
            // A legacy user command is not a package stage. It must never inherit
            // approval of the pack's command set. Headless and plan-only callers
            // cannot provide interactive approval or execute commands.
            if (preferences.RequiresCommandConfirmation && (preferences.HasUserCommand || planOnly || login?.ReviewPackageCommands == null))
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Commands);
            if (!OperatingSystem.IsWindows() && preferences.RequiresCommandConfirmation)
                throw new PlatformNotSupportedException("此平台不能安全执行 MMC 包内命令。请先核对并在启动偏好中禁用这些命令。");

            var javaPreference = preferences.JavaPreference(options.JavaPath);
            // Do not probe JavaPath from an untrusted package or an old computer.
            var candidates = javaPreference.Force ? [] : JavaCatalog.LocalCandidates()
                .Where(path => Path.IsPathFullyQualified(path) && File.Exists(path))
                .Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!)
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Select(folder => new Java(folder)).ToArray();
            var selected = await MmcJavaRuntimeSelector.SelectAsync(target.Version, inspection.Definition!,
                saved.Resolved.Resolution.Profile!, javaPreference, candidates, token).ConfigureAwait(false);
            if (selected.RequiresVariantAdoption)
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Variant);
            string java = selected.RuntimeJava.ExecutablePath;
            // Desktop runtime maintenance consults the desktop's durable pin store. Keep this
            // isolated host out of that pool instead of creating an invisible workspace pin for it.
            string desktopRuntime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ".minecraft", "runtime") + Path.DirectorySeparatorChar;
            if (!scope.Desktop && java.StartsWith(desktopRuntime, MmcJavaRuntimeSelector.PathComparison))
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Java);
            var extra = ManagedGameArguments(scope, preferences.Game.IsEmpty && login != null ? login.ExtraGame : preferences.Game,
                selected.CompiledProfile, options, target, version);
            if (login?.Access == LaunchAccess.Demo && !extra.Contains("--demo")) extra = extra.Add("--demo");
            var settings = preferences.Settings(options, extra, selected.RuntimeJava.Bitness, login);
            if (login != null) settings = settings with { UserJvmTokens = preferences.ResolveJvm(login.ExtraJvm) };
            instance.Validate();
            game.Validate();
            scope.Validate();
            preferences.Revalidate();
            var request = new LaunchRequest(target, scope.Root,
                new(login?.Provider ?? AccountProvider.Offline, login?.Account.Uuid ?? player!.Uuid), new(3, java),
                settings.MaximumMemoryMiB, new(settings.ResolutionWidth, settings.ResolutionHeight),
                settings.ExtraGameTokens, options.Server, options.World);
            lifetime.Capture(request);
            if (login?.ReviewBeforeLaunch != null) {
                await login.ReviewBeforeLaunch(target.Game, selected.Java.Version!, token).ConfigureAwait(false);
                request.Validate(target);
                preferences.Revalidate();
            } else if (login == null || options.Decision != DependencyAction.Continue) {
                CheckDependencies(target.Game, version, selected.Java.Version!, options.Decision, token, scope.Check);
            }
            ApprovedCommands? commands = null;
            if (preferences.RequiresCommandConfirmation) {
                commands = await ApprovedCommands.ReviewAsync(login!, inspection, saved.PackageConfiguration,
                    settings, preferences, request, scope, token).ConfigureAwait(false);
                settings = settings with { WrapperCommand = MmcRuntimeWrapperCommand.Read(saved.PackageConfiguration) };
                commands.PreLoad(token);
            }
            var support = MmcRuntimeLaunchBuilder.SupportInputs(settings.WrapperMode);
            using var skin = !planOnly && login?.OpenLocalSkin is { } open ? await open(token).ConfigureAwait(false) : null;
            if (skin != null && !skin.Matches(login!.Account)) throw new IOException("皮肤服务与本次离线角色不匹配。");
            string? server = skin?.Endpoint.Address.AbsoluteUri ?? login?.Server;
            if (server != null) support = support.Add(AuthenticationSupport());
            var result = await PrepareManagedAsync(scope, inspection, saved, selected.Environment,
                support, token).ConfigureAwait(false);
            MmcRuntimeAuthenticationSnapshot? authentication = null;
            if (server != null) {
                var agent = result.Support.Single(s => s.FileName == "authlib-injector.jar");
                authentication = new(MmcRuntimeAuthenticationKind.AuthlibInjector,
                    new(agent.ActualPath, agent.Sha256, agent.SizeBytes), server, skin?.Endpoint.Metadata ?? login?.Metadata);
            }

            // Match the LF legacy login's access/client values. An offline account
            // supplies neither an Xbox identifier nor a Microsoft client identity.
            var account = login?.Account ?? new MmcRuntimeAccountSnapshot(player!.Name, player.Uuid, player.Uuid,
                "token:" + player.Uuid + ":" + player.Uuid, "legacy", "{}", clientToken: player.Uuid);
            var runtime = MmcRuntimeLaunchBuilder.CreateRequest(result.Snapshot!, selected.RuntimeJava, settings,
                account, result.Support, scope.Authority, authentication);
            var (summary, running) = StartManaged(scope, login, result.Snapshot!, request, preferences, inspection, version,
                selected.Java.Version!, saved.Resolved.Resolution.Profile!, runtime, planOnly, token, commands);
            if (running == null) return summary;
            var observed = await GameProcessRunner.MonitorManagedAsync(session, lifetime, running, token, login?.Output,
                commands?.AfterExit, skin == null ? null : process =>
                    skin.TryAttach(process, login!.OnSkinUnavailable, token)).ConfigureAwait(false);
            return summary with {
                Started = true, Ready = observed.Ready, ProcessId = observed.ProcessId, ExitCode = observed.ExitCode
            };
        } finally {
            lifetime.EndLaunch();
        }
    }

    // Authority is the in-memory decision for this launch and digest-bound package.
    // No profile field or reusable boolean can grant permission to another launch.
    private sealed class ApprovedCommands(MmcRuntimeCommandContext context, Guid id, Action validate) {
        public Func<int>? AfterExit { get; private set; }
        public void Validate() => validate();

        public static async Task<ApprovedCommands> ReviewAsync(DesktopManagedLogin login, MmcInstanceInspection inspection,
            MmcConfiguration package, MmcRuntimeSettingsSnapshot settings, ManagedPreferences preferences,
            LaunchRequest request, ManagedScope scope, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var paths = inspection.Paths!;
            var account = login.Account;
            var secrets = new[] { account.AccessToken, account.Session, account.ClientToken, account.UserPropertiesJson,
                account.ClientId, account.Xuid, login.Metadata }.OfType<string>().Where(x => x.Length != 0).ToImmutableArray();
            var review = MmcPackageCommands.Capture(package, secrets);
            if (review == null || login.ReviewPackageCommands == null)
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Commands);
            if (!await login.ReviewPackageCommands(review, token).ConfigureAwait(false))
                throw new OperationCanceledException("已取消执行未经确认的整合包命令。", token);
            token.ThrowIfCancellationRequested();
            login.Revalidate();
            void ValidateCurrent() {
                token.ThrowIfCancellationRequested();
                scope.Validate();
                request.Validate(new(paths.InstanceRoot, paths.GameRoot));
                preferences.Revalidate();
                var current = MmcSavedSourceStore.ReadPrimary(paths, token);
                if (current.Sha256 != inspection.PrimarySha256 ||
                    MmcPackageCommands.Capture(MmcInstanceLaunchPreferences.ReadPackage(paths, current.Definition), secrets)?.Fingerprint != review.Fingerprint)
                    throw new IOException("整合包命令或实例定义已变化，请重新确认。");
            }
            ValidateCurrent();
            return new(new(paths.InstanceRoot, paths.GameRoot, settings.SessionId, settings.LauncherName,
                settings.LauncherVersion, settings.ResolutionWidth, settings.ResolutionHeight) {
                    PackageConfiguration = package, RedactionSecrets = secrets
                }, inspection.Definition!.InstanceId, ValidateCurrent);
        }

        public void PreLoad(CancellationToken token) {
            if (MmcRuntimeCommandExecution.Read(context, MmcRuntimeCommandStage.PreLoad) is not { } command) return;
            Run(MmcRuntimeCommandStage.PreLoad, context, null, null, command, token);
            Validate();
        }

        public void PreLaunch(MmcRuntimeLaunchPlan plan, CancellationToken token) {
            var active = context with { TemporaryDirectory = plan.MutableDirectories.TemporaryDirectory };
            var binding = plan.RuntimeBinding;
            var variables = MmcRuntimeLaunchBuilder.CommandVariables(plan);
            if (MmcRuntimeCommandExecution.Read(active, MmcRuntimeCommandStage.PreLaunch) is { } command) {
                Run(MmcRuntimeCommandStage.PreLaunch, active, binding, variables, command, token);
                MmcRuntimeLaunchBuilder.RevalidateFilesAsync(plan, token).GetAwaiter().GetResult();
                if (MmcRuntimeLaunchBuilder.ConfirmInputFingerprint(plan) != plan.RuntimeInputFingerprint)
                    throw new IOException("包内命令改变了本次启动的输入，请检查组件后重新启动。");
            }
            if (MmcRuntimeCommandExecution.Read(active, MmcRuntimeCommandStage.PostExit) is { } exit)
                AfterExit = () => Run(MmcRuntimeCommandStage.PostExit, active, binding, variables, exit, token);
        }

        private int Run(MmcRuntimeCommandStage stage, MmcRuntimeCommandContext active, MmcSessionRuntimeBinding? binding,
            IReadOnlyDictionary<string, string>? variables, string command, CancellationToken token) {
            return MmcPackageCommands.RunTracked(stage, binding == null ? null : active.SessionId, binding, active,
                variables, command, ct => {
                    var admission = MmcQuiescedAdmission.Acquire(active.InstanceRoot, id, ct);
                    return (admission, admission.Lease);
                }, _ => { }, token, Validate);
        }
    }

    private static ImmutableArray<string> ManagedGameArguments(ManagedScope scope, ImmutableArray<string> arguments, MmcCompiledProfile profile,
        InstalledGameOptions options, LaunchLocation target, McVersion version) {
        if (options.Server == null && options.World == null) return arguments;
        var game = arguments.ToList();
        QuickPlayWorldRules.ApplyManagedTarget(game, profile.GameArguments.Select(arg => arg.Value), version,
            options.World, options.Server, world => scope.VerifyWorld(target.Game, world));
        return game.ToImmutableArray();
    }

    // Admission uses a thread-affine mutex. Never await, publish events or prompt while holding it.
    private static (LaunchSummary Summary, MmcRunningSession? Running) StartManaged(ManagedScope scope,
        DesktopManagedLogin? login, MmcPreparedInstanceLaunch prepared,
        LaunchRequest request, ManagedPreferences preferences, MmcInstanceInspection inspection, McVersion version,
        Version javaVersion, MmcResolvedProfile profile, MmcRuntimeLaunchRequest input, bool planOnly, CancellationToken token,
        ApprovedCommands? commands) {
        var paths = prepared.Paths;
        var definition = prepared.Definition;
        var id = input.Settings.SessionId;
        login?.Revalidate();
        MmcQuiescedAdmission? admission = MmcQuiescedAdmission.Acquire(paths.InstanceRoot, definition.InstanceId, token);
        MmcRuntimeLaunchPlan? runtime = null;
        void ValidateTarget() {
            token.ThrowIfCancellationRequested();
            scope.Validate();
            request.Validate(new(paths.InstanceRoot, paths.GameRoot));
            if (request.QuickPlayWorld is { } world) scope.VerifyWorld(paths.GameRoot, world);
            preferences.Revalidate();
        }
        MmcRunningSession? running = null;
        MmcJavaPinStore? pins = null;
        try {
            ValidateTarget();
            runtime = MmcRuntimeLaunchBuilder.BuildPreparedAsync(admission.Lease, prepared, input, token).GetAwaiter().GetResult();
            var classes = MmcClasspathInspector.ObserveAsync(runtime, token).GetAwaiter().GetResult();
            var authority = MmcRuntimeLaunchBuilder.CheckAuthority(runtime, profile, classes);
            preferences.CheckRetainedJava(version, inspection, authority, javaVersion, prepared);
            var plan = Describe(prepared, classes, false);
            var summary = new LaunchSummary(input.Settings.DisplayName, plan.MainClass, javaVersion,
                plan.Libraries, request.MemoryMiB, false, false) { Managed = plan };
            if (commands != null) {
                admission.Dispose();
                admission = null;
                commands.PreLaunch(runtime, token);
                login!.Revalidate();
                admission = MmcQuiescedAdmission.Acquire(paths.InstanceRoot, definition.InstanceId, token);
                ValidateTarget();
                commands.Validate();
            }
            var lease = admission.Lease;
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
            if (login != null) login.Redact = runtime.LogRedactor;
            pins = scope.Pins;
            bool wrapped = input.Settings.HasWrapperCommand;
            var wrapper = wrapped ? MmcSessions.ObserveExecutable(MmcSessions.ResolveExecutablePath(
                start.FileName, start.WorkingDirectory)) : null;
            running = MmcSessions.Launch(lease, new(definition.InstanceId, definition.Generation, runtime.RuntimeInputFingerprint,
                MmcSessions.ObserveExecutable(input.Java.ExecutablePath), MmcSessions.ObserveExecutable(Environment.ProcessPath!),
                start, paths.GameRootLeaf) {
                SessionId = id, RuntimeBinding = runtime.RuntimeBinding, RuntimeAuthority = input.RuntimeAuthority,
                NonceArgumentIndex = noncePosition, IsWrapperManaged = wrapped, WrapperIdentity = wrapper
            }, ValidateFinal, (sessionId, identity) => pins.Acquire(sessionId, identity, definition.InstanceId, paths.InstanceRoot, token));
            return (summary, running);
        } finally {
            // A durable intent may already represent a live process. Keep its pin and directory until positive exit proof.
            try {
                if (running == null && runtime != null) {
                    admission ??= MmcQuiescedAdmission.Acquire(paths.InstanceRoot, definition.InstanceId, CancellationToken.None);
                    var cleanup = admission.Lease;
                    var status = MmcCommandOperations.ReconcileForSession(cleanup, id, input.RuntimeAuthority);
                    if (!status.Clear) throw new IOException("MMC 包内命令进程组尚待恢复确认。");
                    string directory = paths.ResolveRelative(MmcPathRole.Instance, "PCL/MmcSessions/" + id.ToString("N"));
                    if (MmcInstancePaths.Attributes(directory) == null)
                        MmcSessionRuntimeDirectories.AbandonUnlaunched(cleanup, id, runtime.RuntimeBinding, input.RuntimeAuthority);
                    else if (pins != null)
                        MmcSessions.Reconcile(cleanup, id, new MmcSessionProcessInspector(MmcSessionProcessInspector.TryProcessCommandLineNonce),
                            pins.ReleaseVerified, input.RuntimeAuthority);
                }
            } finally { admission?.Dispose(); }
        }
    }
}
