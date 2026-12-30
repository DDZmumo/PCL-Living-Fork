// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

/// <summary>One composition root per launcher process. No window, dispatcher or control references.</summary>
public sealed class DesktopRuntime
{
    private readonly LauncherSession session;
    private readonly InstanceSelectionApplicationService<Instance> selection;
    private readonly IInstanceService instances;
    private readonly IJavaDiscoveryService java;
    private readonly IGameLaunchService launcher;

    public Preferences Settings { get; }
    public WorkspaceData Data { get; }
    public DesktopLogs? Logs { get; }
    public string Root => session.Selection.ReadSnapshot().Folder ?? Settings.GameRoot;
    public Instance? Selected => selection.Runtime.Instance;
    private long selectionRevision;
    public IReadOnlyList<Instance> Versions { get; private set; } = [];
    public bool HasActiveWork => session.Launching != null || session.HasRunningGames ||
        session.Tasks.HasActiveWork || session.Tasks.HasBlockingCommit;

    public static DesktopRuntime Load()
    {
        var data = WorkspaceData.Load();
        PCLCS.LauncherText.Initialize(data.Language);
        return new(Preferences.Load(), data, logs: new DesktopLogs(DesktopPaths.Logs));
    }

    public DesktopRuntime(Preferences settings, WorkspaceData data, LauncherSession? shared = null,
        IInstanceService? catalog = null, IJavaDiscoveryService? discovery = null, DesktopLogs? logs = null)
    {
        Settings = settings;
        Data = data;
        session = shared ?? new LauncherSession();
        instances = catalog ?? new InstanceService();
        java = discovery ?? new JavaDiscovery();
        Logs = logs;
        launcher = new GameLaunchService(session, java, logs);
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
        if (!selection.SelectFolder(folder)) return false;
        selectionRevision++;
        Versions = [];
        return true;
    }

    public bool Select(Instance game)
    {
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
        if (session.Launching != null || session.IsCleaning) return false;
        var scan = selection.BeginScan(folder);
        if (scan == null) return false;
        var last = Selected?.Id ?? Data.Selections.GetValueOrDefault(folder);
        IReadOnlyList<Instance> rows;
        try { rows = await Task.Run(() => instances.Scan(folder, token), token); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            if (!scan.Publish(() => { ApplySelection(null); Versions = []; })) return false;
            throw;
        }
        token.ThrowIfCancellationRequested();
        if (session.Launching != null || session.IsCleaning) return false;
        var next = InstanceService.InitialSelection(rows, stillSelecting?.Invoke() == false ? last : preferred ?? last);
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
        Data.ProfileName ??= player;
        Data.Expanded = expanded;
        Data.Save();
        (Settings with { GameRoot = Root, JavaPath = javaPath, Dark = dark, Player = Data.ProfileName ?? "Steve" }).Save();
    }

    public Task<JavaRuntime> ProbeJavaAsync(string path, CancellationToken token) => java.ProbeAsync(path, token);

    public async Task<IReadOnlyList<JavaRuntime>> DiscoverJavaAsync(CancellationToken token)
    {
        var result = await Task.Run(() => java.DiscoverAsync(token), token);
        Data.JavaPriority ??= [];
        return result.OrderBy(j => Data.JavaPriority.IndexOf(j.Path) is var rank && rank >= 0 ? rank : int.MaxValue).ToArray();
    }

    public string JavaPath(string fallback)
    {
        var path = Selected is { } game ? Data.For(game).Java : null;
        return string.IsNullOrWhiteSpace(path) ? fallback : path;
    }

    public Task<int> LaunchAsync(string javaPath, string player, MicrosoftSession? account, string? world,
        string? server, (int Width, int Height) size, IProgress<string> log, IProgress<LaunchProgress> status,
        CancellationToken token, PCLCS.LaunchAccess access = PCLCS.LaunchAccess.Demo)
    {
        token.ThrowIfCancellationRequested();
        if (access == PCLCS.LaunchAccess.Cancel) throw new OperationCanceledException(token);
        if (account == null && access != PCLCS.LaunchAccess.Demo && OfflineLoginPolicy.RequiresDemoDecision(Data.HintBuy))
            throw new InvalidOperationException("请先在启动器中完成正版验证或选择试玩。");
        var game = Selected ?? throw new IOException("请先选择实例。");
        if (game.Problem != null) throw new IOException(game.Problem);
        if (!selection.CanLaunchFromCurrentFolder(game.Folder) || !Versions.Any(row => ReferenceEquals(row, game)))
            throw new IOException("游戏目录或实例已更改，请重新选择。");
        var path = JavaPath(javaPath);
        if (string.IsNullOrWhiteSpace(path)) throw new IOException("请先选择 Java。");
        var local = Data.For(game);
        var (width, height) = Data.WindowMode switch
        {
            2 => size, 3 => (Data.WindowWidth, Data.WindowHeight), _ => (0, 0)
        };
        int memory = local.Memory != 0 ? local.Memory : !Data.AutomaticMemory ? Data.Memory :
            (int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (2 * 1024 * 1024), 768, 8192);
        var options = new LaunchOptions(memory, local.Fullscreen ?? Data.Fullscreen, account, world, server,
            Data.Information, Data.WindowTitle, Data.Priority, width, height,
            Data.Profiles.FirstOrDefault(p => p.Name == player)?.Uuid, Data.CheckMods, Data.AutoFill, access);
        return launcher.RunAsync(game, path, player, log, token, options, status);
    }
}
