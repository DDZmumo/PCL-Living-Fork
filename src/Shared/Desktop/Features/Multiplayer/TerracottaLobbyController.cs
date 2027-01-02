// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;
using JsonException = System.Text.Json.JsonException;

namespace PCL;

/// <summary>Binds one lobby view to the host session and handles local diagnostics and update presentation.</summary>
internal sealed class TerracottaLobbyController : IDisposable
{
    internal enum LobbyStage { Setup, Lobby, Connecting, Room, Failed }
    internal enum LobbyFlow { Create, Join }
    internal enum LobbySection { Lobby, Updates }

    internal const string Attribution = "Terracotta | 陶瓦联机 © Burning_TNT 与贡献者";
    internal const string HelpUrl = "https://docs.hmcl.net/multiplayer/help.html";
    internal static string LicenseUrl => TerracottaComponent.ProjectUrl + "#许可";

    private readonly FormMain _owner;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly string _componentDirectory = Path.Combine(ModBase.PathTemp, "Terracotta");
    private readonly MultiplayerSession _session = LauncherApplicationServices.Session.Multiplayer;
    private TerracottaSnapshot _snapshot;
    private TerracottaRoom? Room => _snapshot.Room;
    private TerracottaFailure? _dismissed;
    private bool _observing, _disposed;
    private LobbyFlow _flow = LobbyFlow.Create;
    private LobbySection _section = LobbySection.Lobby;
    private TerracottaRelease? _selected;
    private TerracottaUpstream? _upstream;
    private TerracottaHealth? _health;
    private DateTime? _checkedAt;
    private string _updateError = string.Empty, _updateNotice = string.Empty;
    private string? _activeLabel;
    private CancellationTokenSource? _diagnosing;
    internal NetworkDiagnosis? Diagnosis { get; private set; }
    internal bool IsDiagnosing => _diagnosing is not null;
    private bool GuestConnected => Room?.State == "guest-ok";
    internal string DiagnosisAction => IsDiagnosing ? "取消检测" : GuestConnected ? "检测游戏端口" :
        Diagnosis is null ? "开始检测" : "重新检测";
    internal string DiagnosisHint => IsDiagnosing ? GuestConnected ? "正在通过本机转发查询 Minecraft 状态…" : "正在检测 IPv4、IPv6、UDP 和公共节点…" :
        Diagnosis?.Advice ?? (GuestConnected ? "通过陶瓦的本机转发地址查询游戏状态，不会登录游戏。" :
            "点击后访问陶瓦公共节点和多个公共 STUN 服务，使用 NatTypeTester 检测 NAT 类型。不修改网络设置。");

    internal static string DifficultyText(string? value) => value switch {
        "EASIEST" => "很容易", "SIMPLE" => "较容易", "MEDIUM" => "中等", "TOUGH" => "较困难", _ => "暂无法判断"
    };

    private void CancelDiagnosis() {
        var current = _diagnosing;
        _diagnosing = null;
        current?.Cancel();
    }

    internal async Task DiagnoseAsync() {
        if (_disposed) return;
        if (IsDiagnosing) {
            CancelDiagnosis();
            NotifyChanged();
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _diagnosing = request;
        Diagnosis = null;
        string? address = Room?.Address;
        bool game = GuestConnected;
        NotifyChanged();
        try {
            var result = await Task.Run(() => game ? TerracottaDiagnostics.CheckGameAsync(address, request.Token)
                : TerracottaDiagnostics.AssessAsync(request.Token), request.Token);
            if (ReferenceEquals(request, _diagnosing)) Diagnosis = result;
        } catch (OperationCanceledException) when (request.IsCancellationRequested) {
        } catch (Exception) {
            if (ReferenceEquals(request, _diagnosing))
                Diagnosis = new NetworkDiagnosis("暂无法判断", "无法完成网络检测，请检查网络连接后重试。");
        } finally {
            if (ReferenceEquals(request, _diagnosing)) {
                _diagnosing = null;
                NotifyChanged();
            }
        }
    }

    /// <summary>Raised whenever the lobby state changes, so the presentation can refresh without waiting for its tick.</summary>
    internal event Action? Changed;

    internal TerracottaLobbyController(FormMain owner)
    {
        _owner = owner;
        _snapshot = _session.ReadSnapshot();
    }

    // ---------- State read by the presentation ----------

    internal LobbyStage Stage => Room is null ? LobbyStage.Setup : Room.State switch
    {
        "waiting" => LobbyStage.Lobby,
        "host-ok" or "guest-ok" => LobbyStage.Room,
        "exception" => LobbyStage.Failed,
        _ => LobbyStage.Connecting
    };

    internal LobbyFlow Flow => _flow;
    internal bool IsHost => _snapshot.IsHost;
    internal string? ActivityLabel => CheckingUpdates ? LauncherText.Get(CheckLabel) : _activeLabel ?? (_snapshot.Operation switch
    {
        TerracottaOperation.Enable => LauncherText.Get("正在准备陶瓦联机组件…"),
        TerracottaOperation.Create => LauncherText.Get("正在发起建房…"),
        TerracottaOperation.Join => LauncherText.Get("正在加入房间…"),
        TerracottaOperation.Leave => Stage == LobbyStage.Room ? LauncherText.Get("正在退出房间…") : LauncherText.Get("正在返回大厅…"),
        TerracottaOperation.Repair => LauncherText.Get("正在修复陶瓦联机组件…"),
        TerracottaOperation.Install => LauncherText.Format("正在安装陶瓦联机 {0}…", _upstream?.Package?.Version ?? ""),
        TerracottaOperation.UseBundled => LauncherText.Format("正在改回陶瓦联机 {0}…", TerracottaComponent.Version),
        TerracottaOperation.Uninstall => LauncherText.Get("正在卸载陶瓦联机组件…"),
        _ => null
    });
    internal bool IsIdle => !_disposed && _activeLabel is null && _snapshot.IsIdle;
    private static bool IsUpdate(TerracottaOperation operation) =>
        operation is TerracottaOperation.Repair or TerracottaOperation.Install or TerracottaOperation.UseBundled;
    private string Failure(bool update) => _snapshot.Failure is { } error && !ReferenceEquals(error, _dismissed) &&
        IsUpdate(error.Operation) == update ? LauncherText.Get(error.Message) : "";
    internal string ErrorText => Failure(false);
    internal bool ComponentCached => TerracottaComponent.HasCachedComponent(_componentDirectory);
    internal IReadOnlyList<TerracottaPlayer> Players => Room?.Players ?? [];
    internal string? ShareValue => _snapshot.ShareValue;
    internal string Code { get; set; } = string.Empty;

    // ---------- State of the component page ----------

    internal LobbySection Section => _section;
    /// <summary>The release the lobby starts (a newer installed one, or the bundled one).</summary>
    internal TerracottaRelease SelectedRelease => _selected ??= TerracottaComponent.Selected(_componentDirectory);
    internal TerracottaUpstream? Upstream => _upstream;
    internal TerracottaHealth? Health => _health;
    internal DateTime? CheckedAt => _checkedAt;
    internal string UpdateError => _updateError.Length == 0 ? Failure(true) : _updateError;
    internal string UpdateNotice => _updateNotice;
    /// <summary>Changing the component stops the helper, so it is not offered while a room is open or forming.</summary>
    internal bool CanChangeComponent => IsIdle && _snapshot.CanChangeComponent;

    internal string? InstanceName => LauncherApplicationServices.Instances.ReadSnapshot().Instance?.Name;
    internal bool GameRunning => ModWatcher.IsGameActive;
    internal bool CanChooseInstance => !LauncherApplicationServices.IsLaunchActive();
    internal bool CanLaunch => InstanceName is not null && CanChooseInstance;

    /// <summary>One-line description of the current state, or of the operation in progress.</summary>
    internal string StatusText => ActivityLabel ?? (Room?.State switch
    {
        "waiting" => LauncherText.Get("陶瓦联机已就绪"),
        "host-scanning" => LauncherText.Get("正在查找已对局域网开放的 Minecraft 存档…"),
        "host-starting" => LauncherText.Get("已找到存档，正在创建房间…"),
        "host-ok" => LauncherText.Get("把房间码发给好友，对方在陶瓦、HMCL 或 PCL CE 中输入即可加入。"),
        "guest-connecting" => LauncherText.Get("正在联系房主，等待房间响应…"),
        "guest-starting" => LauncherText.Format("正在建立联机通道 · 直连难度：{0}", LauncherText.Get(DifficultyText(_snapshot.Difficulty))) +
            (_snapshot.Difficulty == "TOUGH" ? LauncherText.Get("。若连接超时，可尝试交换房主或更换网络。") : ""),
        "guest-ok" => (_snapshot.Difficulty is null ? "" : LauncherText.Format("直连难度：{0}。", LauncherText.Get(DifficultyText(_snapshot.Difficulty)))) +
            LauncherText.Get("在 Minecraft 的多人游戏中添加下面的地址，或直接从列表进入。"),
        "exception" => LauncherText.Get(Room.Error switch
        {
            0 => "无法联系房主。请确认房间码和房间状态，再检测公共节点是否可达。",
            1 => "与房主的连接已中断。请双方检查网络，必要时交换房主重试。",
            2 or 3 => "联机组网进程已退出。请在组件页校验本机组件并重试。",
            4 => "房主的游戏端口已断开。请重新对局域网开放存档。",
            5 => "房间未能完成协议协商。请双方核对陶瓦版本后重试。",
            _ => "陶瓦联机会话遇到异常。"
        }),
        null => ComponentCached ? LauncherText.Get("组件已在本机，启用后即可创建或加入房间。") : LauncherText.Get("陶瓦联机为可选组件，下载启用后即可创建或加入房间。"),
        _ => LauncherText.Get("正在等待陶瓦联机返回状态…")
    });

    // ---------- Navigation ----------

    internal bool CanChooseFlow => IsIdle && Stage == LobbyStage.Lobby;

    internal void ChooseFlow(LobbyFlow flow)
    {
        if (!CanChooseFlow || _flow == flow && _section == LobbySection.Lobby) return;
        _flow = flow;
        _section = LobbySection.Lobby;
        _dismissed = _snapshot.Failure;
        NotifyChanged();
        _owner.RefreshGlassShell();
    }

    internal void ShowSection(LobbySection section)
    {
        if (_disposed || _section == section) return;
        CancelDiagnosis();
        _section = section;
        NotifyChanged();
        _owner.RefreshGlassShell();
        // The first visit checks the installed files right away; upstream is only asked when the user checks.
        if (section == LobbySection.Updates && _health is null) _ = VerifyComponentAsync();
    }

    // ---------- Actions ----------

    internal Task EnableAsync()
    {
        if (!IsIdle) return Task.CompletedTask;
        string directory = _componentDirectory;
        return _session.EnableAsync(token => TerracottaComponent.ConnectAsync(directory, token, QueueDownloadAsync));
    }

    private static string? PlayerName() => LauncherApplicationServices.Accounts.ReadSnapshot().DisplayName;
    internal Task CreateAsync() => IsIdle ? _session.CreateAsync(PlayerName()) : Task.CompletedTask;
    internal Task JoinAsync() => IsIdle ? _session.JoinAsync(Code, PlayerName()) : Task.CompletedTask;
    internal Task LeaveAsync() => IsIdle ? _session.LeaveAsync() : Task.CompletedTask;

    internal void PasteCode()
    {
        if (ModBase.ClipboardGetText() is { Length: > 0 } value) Code = value.Trim();
        NotifyChanged();
    }

    internal bool CopyShare()
    {
        if (ShareValue is not { } value) return false;
        ModBase.ClipboardSet(value);
        return true;
    }

    internal void ChooseInstance() => _owner.PageChange(FormMain.PageType.InstanceSelect);

    internal void LaunchGame()
    {
        if (!CanLaunch) return;
        LauncherApplicationServices.Launch.Start(new ModLaunch.McLaunchOptions { KeepLauncherVisible = true });
    }

    internal static void OpenHelp() => ModBase.OpenWebsite(HelpUrl);
    internal static void OpenLicense() => ModBase.OpenWebsite(LicenseUrl);

    internal Task RequestUninstallAsync()
    {
        if (!IsIdle) return Task.CompletedTask;
        bool leaveRoom = !CanChangeComponent;
        if (leaveRoom && ModMain.MyMsgBox(LauncherText.Get("卸载组件会退出当前联机房间。"), LauncherText.Get("卸载陶瓦组件"), LauncherText.Get("卸载"), LauncherText.Get("取消"), IsWarn: true) != 1)
            return Task.CompletedTask;
        string directory = _componentDirectory;
        return _session.ChangeComponentAsync(TerracottaOperation.Uninstall,
            token => TerracottaComponent.UninstallAsync(directory, token), leaveRoom);
    }

    // ---------- Component page actions ----------

    internal const string CheckLabel = "正在检查陶瓦联机更新…";
    internal bool CheckingUpdates => _activeLabel == CheckLabel;

    internal Task CheckUpdatesAsync() => InspectAsync(CheckLabel, async token =>
    {
        _upstream = null;
        _upstream = await TerracottaUpdates.CheckAsync(token);
        _checkedAt = DateTime.Now;
    });

    internal Task VerifyComponentAsync() => InspectAsync(LauncherText.Get("正在校验组件文件…"), async token =>
        _health = await TerracottaComponent.VerifyAsync(_componentDirectory, token));

    internal Task RepairComponentAsync()
    {
        if (!CanChangeComponent) return Task.CompletedTask;
        string directory = _componentDirectory;
        return _session.ChangeComponentAsync(TerracottaOperation.Repair,
            token => TerracottaComponent.EnsureAsync(directory, token, QueueDownloadAsync));
    }

    internal Task InstallUpstreamAsync()
    {
        if (!CanChangeComponent || _upstream?.Package is not { } package) return Task.CompletedTask;
        if (ModMain.MyMsgBox(
                LauncherText.Format("陶瓦联机 {0} 尚未由启动器适配。安装包会按上游提供的 SHA-256 校验，但新版本的功能或接口可能有变化。", package.Version) +
                LauncherText.Format("\n\n安装后会停用当前的陶瓦联机；如果新版本无法正常启动，会自动改回 {0}。", TerracottaComponent.Version),
                LauncherText.Format("安装陶瓦联机 {0}", package.Version), LauncherText.Get("安装并使用"), LauncherText.Get("取消")) != 1)
            return Task.CompletedTask;
        string directory = _componentDirectory;
        return _session.ChangeComponentAsync(TerracottaOperation.Install,
            token => TerracottaComponent.InstallReleaseAsync(directory, package, token, QueueDownloadAsync));
    }

    internal Task UseBundledAsync()
    {
        if (!CanChangeComponent || SelectedRelease.IsBundled) return Task.CompletedTask;
        string directory = _componentDirectory;
        return _session.ChangeComponentAsync(TerracottaOperation.UseBundled,
            token => TerracottaComponent.UseBundledAsync(directory, removeSelected: true, token));
    }

    // Session work can outlive this view. Never capture the initiating window in a loader callback.
    private static Task QueueDownloadAsync(ModLoader.LoaderCombo<int> task, CancellationToken token) =>
        System.Windows.Application.Current.Dispatcher.InvokeAsync(() => {
            task.Start(1);
            ModLoader.LoaderTaskbarAdd(task);
            if (ModMain.FrmMain is not { IsLoaded: true } owner || !ReferenceEquals(System.Windows.Application.Current.MainWindow, owner)) return;
            owner.RefreshTaskButton(pulse: true);
            owner.PageChange(FormMain.PageType.TaskManager);
        }, DispatcherPriority.Normal, token).Task;

    // Read-only release/health checks and network probes are local to the current panel.
    private async Task InspectAsync(string label, Func<CancellationToken, Task> action)
    {
        if (!IsIdle) return;
        _activeLabel = label;
        _updateError = string.Empty;
        _updateNotice = string.Empty;
        if (_snapshot.Failure is { } failure && IsUpdate(failure.Operation)) _dismissed = failure;
        NotifyChanged();
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException error) when (_disposed || error.InnerException is not TimeoutException)
        {
            if (!_disposed) _updateError = LauncherText.Get("操作已取消，可以重试。");
        }
        catch (Exception error)
        {
            if (!_disposed) _updateError = error switch
            {
                HttpRequestException { StatusCode: null, InnerException: null } own => own.Message,
                HttpRequestException or JsonException or OperationCanceledException =>
                    LauncherText.Get("无法连接 GitHub，请检查网络后重试。"),
                _ => error.Message
            };
        }
        finally
        {
            _activeLabel = null;
            if (!_disposed) NotifyChanged();
        }
    }

    private void NotifyChanged() => Changed?.Invoke();

    internal void BeginObserving()
    {
        if (_disposed || _observing) return;
        _observing = true;
        _session.Changed += OnSessionChanged;
        ModWatcher.GameActivityChanged += OnGameChanged;
        RefreshSession(force: true);
        _ = _session.RefreshAsync();
    }

    internal void EndObserving()
    {
        _observing = false;
        _session.Changed -= OnSessionChanged;
        ModWatcher.GameActivityChanged -= OnGameChanged;
        CancelDiagnosis();
    }

    private void OnSessionChanged() => ScheduleRefresh(force: false);
    private void OnGameChanged() => ScheduleRefresh(force: true);

    private void ScheduleRefresh(bool force)
    {
        if (_owner.Dispatcher.HasShutdownStarted) return;
        if (_owner.Dispatcher.CheckAccess()) RefreshSession(force);
        else _ = _owner.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => RefreshSession(force)));
    }

    private void RefreshSession(bool force)
    {
        if (_disposed || !_observing) return;
        var previous = _snapshot;
        _snapshot = _session.ReadSnapshot();
        if (!force && _snapshot.Revision == previous.Revision) return;
        if (previous.Room?.State != Room?.State || previous.Room?.Address != Room?.Address || previous.Room?.Code != Room?.Code)
        {
            CancelDiagnosis();
            Diagnosis = null;
        }
        if (_snapshot.Operation != previous.Operation)
        {
            if (IsUpdate(_snapshot.Operation)) _updateError = _updateNotice = "";
            if (previous.Operation is TerracottaOperation.Enable or TerracottaOperation.Uninstall || IsUpdate(previous.Operation))
            {
                _selected = null;
                _health = null;
                if (_snapshot.Failure is null && IsUpdate(previous.Operation) && _section == LobbySection.Updates)
                    _ = ShowComponentResultAsync(previous.Operation);
            }
        }
        NotifyChanged();
    }

    private async Task ShowComponentResultAsync(TerracottaOperation operation)
    {
        long revision = _snapshot.Revision;
        await VerifyComponentAsync();
        if (_disposed || _snapshot.Revision != revision || _updateError.Length != 0) return;
        _updateNotice = operation switch
        {
            TerracottaOperation.Repair => _health == TerracottaHealth.Intact ? LauncherText.Get("组件文件已修复。") : "",
            TerracottaOperation.Install => LauncherText.Format("已安装陶瓦联机 {0}，回到联机大厅启用即可使用。", SelectedRelease.Version),
            _ => LauncherText.Format("已改回启动器适配的 {0}。", TerracottaComponent.Version)
        };
        NotifyChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EndObserving();
        _lifetime.Cancel();
        _lifetime.Dispose();
        Changed = null;
    }
}
