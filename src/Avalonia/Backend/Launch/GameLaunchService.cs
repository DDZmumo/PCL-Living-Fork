// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public interface IGameLaunchService
{
    Task<int> RunAsync(Instance instance, string javaPath, string player, IProgress<string> log,
        CancellationToken token, LaunchOptions? options = null, IProgress<LaunchProgress>? status = null);
}

// This specific result is emitted only at the first probe, before file repair,
// backup, user commands or game creation. Later launch failures must never retry.
public sealed class JavaReselectionRequiredException : IOException
{
    internal JavaReselectionRequiredException(Exception? reason = null)
        : base(PCLCS.LauncherText.Get("原先选择的 Java 已失效或不再兼容。"), reason) { }
}

public sealed partial class GameLaunchService(LauncherSession session, IJavaDiscoveryService discovery, DesktopLogs? logs = null,
    DesktopServices? services = null) : IGameLaunchService
{
    internal DesktopSkin Skins { get; init; } = new();
    internal string CacheDirectory { get; init; } = DesktopPaths.Cache;

    private async Task<JavaRuntime> ProbeForLaunchAsync(Instance game, string path, LaunchOptions options,
        CancellationToken token)
    {
        JavaRuntime java;
        try { java = await discovery.ProbeAsync(path, token).ConfigureAwait(false); }
        catch (Exception ex) when (options.AllowJavaReselection && ex is IOException or InvalidDataException or
            UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            throw new JavaReselectionRequiredException(ex);
        }
        token.ThrowIfCancellationRequested();
        if (options.AllowJavaReselection && (!game.Accepts(java) ||
            options.JavaRange is { } range && !GameSettings.JavaInRange(range, java)))
            throw new JavaReselectionRequiredException();
        return java;
    }

    public async Task<int> RunAsync(Instance instance, string javaPath, string player, IProgress<string> log,
        CancellationToken token, LaunchOptions? options = null, IProgress<LaunchProgress>? status = null)
    {
        options ??= new();
        LaunchPlan.ValidateAccount(options, token);
        if (instance.ManagedId != null)
            return await RunManagedAsync(instance, javaPath, player, log, token, options, status).ConfigureAwait(false);
        var target = new LaunchLocation(instance.Folder, instance.Data);
        var lifetime = session.TryBeginLaunch(target) ?? throw new IOException("实例正在使用，或有其他启动任务正在进行。");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            lifetime.ArmCancellation(stop.Cancel);
            var account = options.External is { } external ? new AccountReference(AccountProvider.Auth, external.Id)
                : options.Account == null ? new AccountReference(AccountProvider.Offline, options.OfflineUuid)
                : new AccountReference(AccountProvider.Microsoft, options.Account.Id);
            var window = options is { Width: > 0 and <= 99999, Height: > 0 and <= 99999 }
                ? new LaunchWindow(options.Width, options.Height) : new LaunchWindow(854, 480);
            // Capture identities before an asynchronous probe or dependency download.
            // The authenticated command line must never become part of a session snapshot.
            var request = new LaunchRequest(target, instance.Root, account, new(3, javaPath),
                Math.Clamp(options.Memory, WorkspaceData.MinimumMemoryMiB, WorkspaceData.MaximumMemoryMiB), window, [], options.Server, options.World);
            lifetime.Capture(request);
            void ValidateReservation()
            {
                stop.Token.ThrowIfCancellationRequested();
                request.Validate(target);
                InstalledGameService.VerifyOrdinaryInstance(instance.Folder, stop.Token);
            }
            void ValidateTarget()
            {
                ValidateReservation();
                // The version and game directories can both still exist after an
                // external isolation change. Never switch to a different lease.
                LaunchPlan.ValidateIsolation(instance);
            }
            status?.Report(new(LaunchPhase.Checking));
            await Task.Run(ValidateReservation, stop.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows())
            {
                try { DeferredNatives.Recover(CacheDirectory, target.Game, stop.Token); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                { log.Report("已保留上次启动的临时文件。"); }
            }
            log.Report("检查 Java 和实例依赖…");
            if (options.InstanceFolderJava)
                await Task.Run(() => GameSettings.CheckInstanceJava(instance, javaPath), stop.Token);
            var java = await ProbeForLaunchAsync(instance, javaPath, options, stop.Token).ConfigureAwait(false);
            if (options.JavaRange is { } range && !GameSettings.JavaInRange(range, java))
                throw new IOException("当前 Java 已不符合实例指定的版本范围，请重新选择。");
            ValidateTarget();
            if (options.CompleteGameFiles)
            {
                var files = new LaunchTransfer(status, LaunchPhase.Files);
                await Task.Run(() => GameFilePreparation.PrepareAsync(instance, options.DownloadWorkers,
                    files, stop.Token, javaSource: services?.Java), stop.Token);
                ValidateTarget();
            }
            if (options.External != null)
            {
                await options.External.ValidateAsync(stop.Token);
                ValidateTarget();
            }
            AutomaticBackups.RecoverBeforeLaunch(target.Game, DesktopPaths.Data, log, stop.Token);
            ValidateTarget();
            if (options.Backups.Enabled)
            {
                status?.Report(new(LaunchPhase.Backups));
                log.Report("正在创建启动前备份…");
                await Task.Run(() => AutomaticBackups.RunAsync(instance, options.Backups, log,
                    stop.Token, ValidateTarget), stop.Token);
                ValidateTarget();
            }
            if (options.CheckMods && instance.HasLoader)
            {
                status?.Report(new(LaunchPhase.Dependencies));
                if (options.AutoFill)
                {
                    var download = new LaunchTransfer(status, LaunchPhase.Dependencies);
                    await Catalog.Fill(instance, download, stop.Token, validateTarget: ValidateTarget);
                }
                var report = Dependencies.Review(instance, target.Game, stop.Token, java.ProbedVersion);
                log.Report(Dependencies.Describe(report));
                await Dependencies.RequireDecision(report, options.ReviewMods, stop.Token).ConfigureAwait(false);
                ValidateTarget();
            }
            status?.Report(new(LaunchPhase.Arguments));
            var appearance = await Task.Run(() => Skins.Capture(player, options, java.Major, log), stop.Token);
            bool localSupport = options.External != null || appearance != null || LaunchSupport.NeedsKeybind(instance, java.Major, options.Advanced) ||
                LaunchSupport.UsesWrapper(options.Advanced);
            var natives = LaunchNativeDirectory.Plan(target.Game, CacheDirectory, OperatingSystem.IsWindows(), localSupport);
            byte[]? bridge = null;
            var components = new Dictionary<string, byte[]>();
            IReadOnlyList<PCLCS.LegacyMinecraftLibrary> libraries = [];
            var start = await Task.Run(() => LaunchPlan.CreateAsync(instance, java, player, natives, stop.Token, options,
                supportJar: bytes => bridge = bytes, resolvedLibraries: files => libraries = files,
                runtimeComponent: components.Add, localSkin: appearance != null), stop.Token);
            ValidateTarget();
            var temporary = LaunchNativeDirectory.Create(natives);
            var held = new List<FileStream>();
            DeferredNatives? deferred = null;
            try
            {
                status?.Report(new(LaunchPhase.Natives));
                await InstalledGameService.ExtractNatives(natives, libraries, stop.Token);
                temporary.Validate();
                InstalledGameService.VerifyNativeOverrides(libraries, natives);
                if (bridge != null) held.Add(temporary.PublishVerified(InstalledGameService.BridgeName, bridge));
                bridge = null;
                foreach (var component in components) held.Add(temporary.PublishVerified(component.Key, component.Value));
                log.Report($"启动支持 · JLW {(components.ContainsKey(LaunchSupport.WrapperName) ? "开启" : "关闭")} · " +
                    $"键位保护 {(components.ContainsKey(PCLCS.ModKeybindPatch.FileName) ? "开启" : "关闭")} · " +
                    $"LWJGL 补丁 {(components.ContainsKey(LaunchSupport.LwjglName) ? "开启" : "关闭")}");
                components.Clear();
                libraries = [];
                using var skin = appearance == null ? null : await Skins.OpenAsync(appearance, log, stop.Token);
                using var injector = options.External != null || skin != null ? temporary.PublishInjector() : null;
                if (skin != null) DesktopSkin.Apply(start, natives, skin);
                ValidateTarget();
                LaunchPlan.ValidateAccount(options, stop.Token);
                temporary.Validate();
                status?.Report(new(LaunchPhase.Preparing));
                if (options.DefaultChinese)
                {
                    try { DesktopPersonalSettings.ApplyFirstLanguage(instance, stop.Token); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                        InvalidDataException or ArgumentException or FormatException)
                    { log.Report("已跳过游戏语言初始化：" + error.Message); }
                    ValidateTarget();
                }
                if (options.Personal != null)
                {
                    try
                    {
                        if (options.Personal.Prepare()) log.Report("已应用全局个人游戏设置。");
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { log.Report("已跳过个人游戏设置同步：" + error.GetBaseException().Message); }
                    ValidateTarget();
                    LaunchPlan.ValidateAccount(options, stop.Token);
                    temporary.Validate();
                }
                if (options.CloseOnReady)
                {
                    try { deferred = new DeferredNatives(CacheDirectory, target.Game, natives, stop.Token); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                    { log.Report("无法登记临时文件，启动器退出时将保留原生库。"); }
                }
                status?.Report(new(LaunchPhase.Starting));
                var exitCode = await RunProcess(lifetime, start, instance, player, java, options, log, status, stop.Token, deferred, skin);
                if (exitCode == 0 && !stop.IsCancellationRequested && options.Personal != null)
                {
                    try { options.Personal.Finish(); }
                    catch (Exception error) { log.Report("未能记录实例独立设置：" + error.GetBaseException().Message); }
                }
                return exitCode;
            }
            finally
            {
                foreach (var handle in held) handle.Dispose();
                // A detached Unix child can still own a pipe and use the native files.
                if (!lifetime.PreserveNativeDirectory)
                {
                    try { temporary.Remove(); deferred?.Forget(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Report(e.Message); }
                }
            }
        }
        finally { lifetime.EndLaunch(); }
    }

    private async Task<int> RunProcess(LaunchLifetime? lifetime, ProcessStartInfo? start, Instance instance,
        string player, JavaRuntime java, LaunchOptions options, IProgress<string> log,
        IProgress<LaunchProgress>? status, CancellationToken token, DeferredNatives? deferred = null,
        LocalSkinServiceProcess? skin = null)
    {
        using var titleStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var packet = start?.ArgumentList.Count >= 2 && start.ArgumentList[^2] == PCLCS.MmcRuntimeBridgeTransport.EntryPoint
            ? start.ArgumentList[^1] : null;
        using var output = new DesktopGameOutput(log, status, options.Account?.Token, options.External?.Token,
            options.External?.ClientId, options.External?.Server, options.External?.MetadataBase64, packet,
            skin?.Endpoint.Address.AbsoluteUri.TrimEnd('/'), skin?.Endpoint.Address.AbsolutePath.Trim('/'),
            skin == null ? null : DesktopSkin.EncodedMetadata(skin.Endpoint));
        Task rename = Task.CompletedTask;
        bool maximizeWindow = options.MaximizeWindow && !options.Fullscreen;
        void Changed(GameProcessSnapshot snapshot)
        {
            if (lifetime == null || snapshot.SessionId != lifetime.SessionId) return;
            if (snapshot.Change == GameProcessChange.Created && logs != null)
            {
                logs.Write("选择的 Java：" + java);
                output.Writer = logs.GameOutput();
            }
            if (snapshot.Change == GameProcessChange.Exited) output.Dispose();
            if (token.IsCancellationRequested) return;
            if (snapshot.Change == GameProcessChange.Ready)
            {
                // The UI may exit immediately on Ready. Publish the diagnostic
                // tail before reporting the transition, even for a very short game.
                try { output.Writer?.Flush(); } catch (IOException) { }
                try { deferred?.RecordReady(snapshot.ProcessId); }
                catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or
                    InvalidOperationException or System.ComponentModel.Win32Exception)
                { log.Report("无法登记游戏进程，启动器退出时将保留原生库。"); }
                status?.Report(new(LaunchPhase.Ready));
                return;
            }
            if (snapshot.Change is not (GameProcessChange.Created or GameProcessChange.Followed)) return;
            if (snapshot.Change == GameProcessChange.Created) status?.Report(new(LaunchPhase.Created));
            int pid = snapshot.ProcessId;
            log.Report($"Minecraft {instance.Version} · {java} · 进程 {pid}");
            if (options.Priority is 0 or 2)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.PriorityClass = options.Priority == 0 ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.BelowNormal;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                { log.Report("系统未能更改游戏优先级，保持当前值。" + e.Message); }
            }
            if (snapshot.Change == GameProcessChange.Created &&
                (maximizeWindow || !string.IsNullOrWhiteSpace(options.WindowTitle)))
                rename = GameWindow.SetTitle(services ?? new(), pid, options.WindowTitle.Replace("{version}", instance.Version)
                    .Replace("{name}", instance.Id).Replace("{user}", player), log, titleStop.Token, java.Path,
                    () => session.Games.Any(g => g.SessionId == lifetime.SessionId && g.ProcessId == pid && !g.ProcessesExited),
                    maximize: maximizeWindow);
        }
        Action<GameProcessSnapshot>? journal = null;
        void Bind(LaunchLifetime reserved)
        {
            lifetime = reserved;
            (log as GameLogBuffer)?.BindGame(reserved);
            journal = logs?.ObserveRun(session, reserved.SessionId, reserved.Target.Game, instance.Version, java.Path, token);
            session.GameChanged += Changed;
        }
        try
        {
            GameProcessResult result;
            if (start == null)
                result = await LaunchManagedAsync(instance, player, java, options, output, log, Bind, token,
                    value => maximizeWindow = value).ConfigureAwait(false);
            else
            {
                Bind(lifetime!);
                result = await GameProcessRunner.RunAsync(lifetime!, start, token, output.Receive, skin == null ? null :
                    process => skin.TryAttach(process, () => DesktopSkin.Unavailable(log), token)).ConfigureAwait(false);
            }
            if (output.DemoRejected && options.Account == null && options.Access == PCLCS.LaunchAccess.Demo &&
                (!result.Ready || result.ExitCode != 0))
                throw new IOException("此版本的 Forge 不支持试玩模式。请登录拥有 Minecraft 的正版账号后再启动。");
            if (!result.Ready && result.ExitCode == 0)
                throw new IOException("游戏在就绪前退出，请查看启动日志。");
            return result.ExitCode;
        }
        finally
        {
            session.GameChanged -= Changed;
            // No Exited event will arrive if the JVM could not be created.
            if (lifetime?.IsWatchingGame != true && journal != null) session.GameChanged -= journal;
            titleStop.Cancel();
            await rename.ConfigureAwait(false);
        }
    }
}
