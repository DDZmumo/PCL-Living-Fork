// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLCS;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

/// <summary>One composition root per launcher process. No window, dispatcher or control references.</summary>
public sealed class DesktopRuntime
{
    private readonly LauncherSession session;
    public MultiplayerSession Multiplayer => session.Multiplayer;
    private readonly InstanceSelectionApplicationService<Instance> selection;
    private readonly IInstanceService instances;
    private readonly IJavaDiscoveryService java;
    private readonly IGameLaunchService launcher;

    public LaunchScriptExport? LaunchScripts { get; }
    public DesktopTerracotta Rooms { get; }
    public DesktopHostServices Services { get; }
    public Preferences Settings { get; }
    public WorkspaceData Data { get; }
    public DesktopLogs? Logs { get; }
    public string Root => session.Selection.ReadSnapshot().Folder ?? Settings.GameRoot;
    public Instance? Selected => selection.Runtime.Instance;
    private long selectionRevision;
    public IReadOnlyList<Instance> Versions { get; private set; } = [];
    public bool HasActiveWork => session.Launching != null || session.HasRunningGames ||
        session.Tasks.HasActiveWork || session.Tasks.HasBlockingCommit;

    // Only a ready, ordinary Windows game can outlive this UI. MMC requires
    // live session finalization and other tasks must keep their own leases.
    public bool CanExitForGame => Services.Capabilities.CanExitForGame && Selected is { HasDataDirectory: true } game &&
        session.Games is [{ Ready: true, Crashed: false, ProcessesExited: false, ExitCode: null } current] &&
        string.Equals(current.InstancePath, game.Folder, StringComparison.OrdinalIgnoreCase) &&
        !session.Tasks.HasActiveWork && !session.Tasks.HasBlockingCommit &&
        Multiplayer.ReadSnapshot().CanChangeComponent;

    public static DesktopRuntime Load(DesktopHostServices? services = null)
    {
        if (DesktopBundle.Current is { } bundle) services = (services ?? new()) with { Bundle = bundle };
        var data = WorkspaceData.Load();
        DesktopPaths.ConfigureCache(data.CacheFolder);
        data.ApplyDownloadSettings();
        PCLCS.LauncherText.Initialize(data.Language);
        return new(Preferences.Load(), data, logs: new DesktopLogs(DesktopPaths.Logs), services: services);
    }

    public DesktopRuntime(Preferences settings, WorkspaceData data, LauncherSession? shared = null,
        IInstanceService? catalog = null, IJavaDiscoveryService? discovery = null, DesktopLogs? logs = null,
        DesktopHostServices? services = null)
    {
        Services = services ?? new();
        Rooms = new(Services.Rooms);
        LaunchScripts = Services.LaunchScripts == null ? null : new(Services.LaunchScripts, Services);
        Settings = Services.Bundle is { } bundle && (bundle.PinsInstance || !bundle.Prepared)
            ? settings with { GameRoot = bundle.GameDirectory } : settings;
        Data = data;
        session = shared ?? new LauncherSession();
        data.BindPackSettings();
        data.PersonalBusy = () => HasActiveWork;
        instances = catalog ?? new InstanceService();
        java = discovery ?? new JavaDiscovery(Services.Java);
        Logs = logs;
        launcher = new GameLaunchService(session, java, logs, Services);
        selection = new(new InstanceSelectionApplicationCommands<Instance>
        {
            Session = () => session,
            Shell = () => ShellKind.Modern,
            ReadFolder = () => Root,
            SetFolder = ApplyRoot,
            ApplySelection = ApplySelection,
            CanSelect = item => item == null || ReferenceEquals(item, Selected) || Versions.Any(row => ReferenceEquals(row, item)),
            Capture = item => new(item.Folder),
            Restore = Restore
        });
        // Initialize a fresh session from preferences, preserving a host's existing selection.
        _ = selection.ReadSnapshot();
    }

    private void ApplyRoot(string path) => selection.Runtime.FolderCache = path;
    private void ApplySelection(Instance? game) => selection.Runtime.Instance = game;

    private Instance Restore(LauncherInstance item)
    {
        var path = Path.TrimEndingDirectorySeparator(item.Path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Versions.FirstOrDefault(game => string.Equals(game.Folder, path, comparison))
            ?? new Instance(Root, Path.GetFileName(path), "", "请刷新实例列表。");
    }

    public bool ChangeRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("请填写游戏目录的绝对路径。");
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Root == folder) return true;
        if (PackGuard.Locked(PackFeature.Switch) || Services.Bundle is { Preparing: true } or { Prepared: false, Enabled: true }) return false;
        if (!selection.SelectFolder(folder)) return false;
        selectionRevision++;
        Versions = [];
        return true;
    }

    public bool Select(Instance game)
    {
        if (!PackGuard.CanSelectInstance(Selected?.Folder, game.Folder) || Services.Bundle?.Preparing == true) return false;
        if (Services.Bundle?.Accepts(game) == false) return false;
        if (!Versions.Any(row => ReferenceEquals(row, game)) || !selection.Select(game)) return false;
        selectionRevision++;
        Data.Selections[Root] = game.Id;
        return true;
    }

    // A job may finish after the user has changed folders or explicitly reselected the same version.
    public Func<bool> CaptureSelection()
    {
        var revision = selectionRevision;
        var root = Root;
        var folder = Selected?.Folder;
        return () => revision == selectionRevision && Root == root && Selected?.Folder == folder;
    }

    public async Task<bool> RefreshAsync(CancellationToken token, string? preferred = null,
        Func<bool>? stillSelecting = null)
    {
        token.ThrowIfCancellationRequested();
        var folder = Root;
        if (session.Launching != null || session.IsCleaning || Services.Bundle?.Preparing == true) return false;
        var scan = selection.BeginScan(folder);
        if (scan == null) return false;
        var previous = Selected;
        var last = previous?.Id ?? Data.Selections.GetValueOrDefault(folder);
        IReadOnlyList<Instance> rows;
        try { rows = await Task.Run(() => instances.Scan(folder, token), token); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            if (!scan.Publish(() => { ApplySelection(null); Versions = []; })) return false;
            throw;
        }
        token.ThrowIfCancellationRequested();
        if (session.Launching != null || session.IsCleaning || Services.Bundle?.Preparing == true) return false;
        var retainSelection = stillSelecting?.Invoke() == false || previous != null && PackGuard.Locked(PackFeature.Switch);
        // A locked pack must never fall back to the first playable sibling.
        Instance? next;
        if (Services.Bundle is { PinsInstance: true } bundle)
            next = bundle.RecheckPinnedReceipt() ? rows.FirstOrDefault(bundle.Matches) : null;
        else
            next = retainSelection && previous == null ? null :
                InstanceService.InitialSelection(rows, retainSelection ? last : preferred ?? last);
        // Editors use reference identity to reject obsolete actions. A refresh that only
        // discovers a new installation must not retire an unchanged editor's target.
        if (previous != null && next != null && !ReferenceEquals(previous, next) &&
            (previous == next || retainSelection && (previous with { SelectedByCore = next.SelectedByCore }) == next))
        {
            var snapshot = rows.ToArray();
            if (previous.SelectedByCore != next.SelectedByCore)
            {
                // Installing a sibling can change the catalog's suggested default purely
                // through sorting. Keep one consistent suggestion until the next full scan.
                var suggested = Versions.FirstOrDefault(row => row.SelectedByCore)?.Folder;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    bool isDefault = snapshot[i].Folder == suggested;
                    if (!ReferenceEquals(snapshot[i], next) && snapshot[i].SelectedByCore != isDefault)
                        snapshot[i] = snapshot[i] with { SelectedByCore = isDefault };
                }
            }
            snapshot[Array.IndexOf(snapshot, next)] = previous;
            rows = snapshot;
            next = previous;
        }
        // The core publishes only if neither the folder nor the selected row has
        // changed since this scan began. Late scans never overwrite a later choice.
        return scan.Publish(() =>
        {
            ApplySelection(next);
            Versions = rows;
            if (!Data.Folders.Contains(folder)) Data.Folders.Add(folder);
            if (next != null) Data.Selections[folder] = next.Id;
        });
    }

    public DesktopJob CreateJob(string title) => new(session, title);

    public void Save(string javaPath, string player, bool dark, bool expanded)
    {
        if (PackGuard.Locked(PackFeature.Java)) javaPath = Settings.JavaPath;
        if (PackGuard.Locked(PackFeature.Theme) && dark != Settings.Dark) throw new IOException(PackGuard.Reason(PackFeature.Theme));
        Data.ProfileName ??= player;
        Data.Expanded = expanded;
        Data.Save();
        (Settings with { GameRoot = Root, JavaPath = javaPath, Dark = dark, Player = Data.ProfileName ?? "Steve" }).Save();
    }

    public Task<JavaRuntime> ProbeJavaAsync(string path, CancellationToken token) => java.ProbeAsync(path, token);

    public Task<IReadOnlyList<JavaRuntime>> DiscoverJavaAsync(CancellationToken token, string? preferred = null)
    {
        var priority = Data.JavaPriority.ToArray();
        var suggestions = Data.JavaSuggestions.ToArray();
        return Task.Run(() => JavaDiscovery.DiscoverConfiguredAsync(java, preferred ?? Settings.JavaPath, priority, token, suggestions), token);
    }

    public string JavaPath(string fallback, IReadOnlyList<JavaRuntime>? candidates = null)
    {
        return Selected is { } game ? Data.For(game).ResolveJava(game, fallback, candidates ?? []) : fallback;
    }

    public Task<int> LaunchAsync(string javaPath, string player, MicrosoftSession? account, string? world,
        string? server, (int Width, int Height) size, IProgress<string> log, IProgress<LaunchProgress> status,
        CancellationToken token, PCLCS.LaunchAccess access = PCLCS.LaunchAccess.Demo, ExternalSession? external = null,
        IReadOnlyList<JavaRuntime>? javaCandidates = null,
        Func<DependencyReport, CancellationToken, Task<DependencyAction>>? reviewMods = null,
        Func<Instance, PCLCS.MmcCommandReview, CancellationToken, Task<bool>>? reviewManaged = null)
    {
        token.ThrowIfCancellationRequested();
        Data.CheckPackSettings();
        if (access == PCLCS.LaunchAccess.Cancel) throw new OperationCanceledException(token);
        if (account == null && access != PCLCS.LaunchAccess.Demo && OfflineLoginPolicy.RequiresDemoDecision(Data.HintBuy))
            throw new InvalidOperationException("请先在启动器中完成正版验证或选择试玩。");
        var game = Selected ?? throw new IOException("请先选择实例。");
        if (Services.Bundle?.Accepts(game) == false)
            throw new IOException("随包实例已变化，请刷新并重新准备整合包。");
        if (game.Problem != null) throw new IOException(game.Problem);
        if (!selection.CanLaunchFromCurrentFolder(game.Folder) || !Versions.Any(row => ReferenceEquals(row, game)))
            throw new IOException("游戏目录或实例已更改，请重新选择。");
        var path = JavaPath(javaPath, javaCandidates);
        if (string.IsNullOrWhiteSpace(path)) throw new IOException("请先选择 Java。");
        var local = Data.For(game);
        if (!local.AllowsLogin(account, external))
            throw new IOException("此实例已固定登录方式，请选择匹配的账号或角色。");
        var (width, height) = Data.WindowMode switch
        {
            2 => size, 3 => (Data.WindowWidth, Data.WindowHeight), _ => (0, 0)
        };
        int memory = Data.ResolveMemory(local);
        // Explicit Quick Play targets take precedence, including "continue world".
        if (world == null && server == null && account != null && !string.IsNullOrWhiteSpace(local.AutoServer) &&
            PCLCS.QuickPlayWorldRules.Supported(new PCLCS.McVersion(game.Version)))
            server = GameSettings.ValidateServer(local.AutoServer);
        var options = new LaunchOptions(memory, local.Fullscreen ?? Data.Fullscreen, account, world, server,
            string.IsNullOrWhiteSpace(local.Information) ? Data.Information : local.Information,
            string.IsNullOrWhiteSpace(local.WindowTitle) ? Data.WindowTitle : local.WindowTitle,
            Data.Priority, width, height,
            account == null && external == null ? Data.Profiles.FirstOrDefault(p => p.Name == player)?.Uuid : null,
            Data.CheckMods, Data.AutoFill, access, external)
        {
            ReviewMods = reviewMods,
            ReviewManaged = reviewManaged,
            DefaultChinese = Data.DefaultChinese,
            AllowJavaReselection = local.EffectiveJavaMode is 0 or 1,
            CloseOnReady = Services.Capabilities.CanExitForGame && Data.Visibility == 0,
            Advanced = Data.LaunchSettings(local, memory),
            JavaRange = local.EffectiveJavaMode == 1 ? local.JavaRange : null,
            InstanceFolderJava = local.EffectiveJavaMode == 2,
            FastPrepare = Data.FastPrepare,
            MaximizeWindow = Services.Capabilities.CanMaximize && Data.WindowMode == 4 && !(local.Fullscreen ?? Data.Fullscreen),
            CompleteGameFiles = true,
            DownloadWorkers = Data.Parallelism,
            Backups = Data.BackupPolicy(local),
            Personal = Data.PersonalSync && !local.PersonalIndependent ? new DesktopPersonalSettings(Data, game) : null
        };
        if (local.CompactBeforeLaunch ?? Data.CompactBeforeLaunch)
            return StartAfterCompaction();
        return launcher.RunAsync(game, path, player, log, token, options, status);

        async Task<int> StartAfterCompaction()
        {
            var selectionUnchanged = CaptureSelection();
            await Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive,
                blocking: true, compacting: true), token);
            token.ThrowIfCancellationRequested();
            if (!selectionUnchanged()) throw new IOException("实例已切换，请重新启动。");
            return await launcher.RunAsync(game, path, player, log, token, options, status);
        }
    }
}
