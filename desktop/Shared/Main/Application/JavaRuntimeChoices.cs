// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

internal static partial class JavaRuntimeDownloads
{
    internal static void StartInstall(JavaRuntimePackage package)
    {
        if (!CanManage) { ModMain.Hint(PackGuard.Reason(PackFeature.Java)); return; }
        string name = $"{JavaRuntimeCatalog.Distributions.GetValueOrDefault(package.Distribution, package.Distribution)} {package.Version} " +
            $"· {package.PackageType.ToUpperInvariant()} · {package.Architecture}";
        bool msi = JavaRuntimeCatalog.SupportsInstaller(package.Distribution);
        int pick = ModMain.MyMsgBox(name + "\n\n" + LauncherText.Get("ZIP 由启动器解压到 PCL\\Java，不更改系统 Java。") + "\n" +
            LauncherText.Get(msi ? "官方 MSI 会保存到桌面，可选择是否静默安装。仅下载与所选版本完全匹配的安装包。" :
                "此发行版不支持官方安装包，请改用 ZIP 安装。"),
            LauncherText.Get("选择 Java 安装方式"), LauncherText.Get("安装 ZIP"),
            msi ? LauncherText.Get("官方 MSI") : LauncherText.Get("取消"), msi ? LauncherText.Get("取消") : "");
        if (pick == 1) { StartPortableInstall(package); return; }
        if (pick != 2 || !msi || !CanManage) return;
        int action = ModMain.MyMsgBox(name + "\n\n" + LauncherText.Get(
            "静默安装会请求管理员权限，使用发行商的默认配置，可能更改系统环境变量。安装完成后启动器会重新搜索 Java，不会更改实例指定的 Java。") +
            "\n\n" + LauncherText.Get("如果只想保留安装包，请选择「仅下载」。"),
            LauncherText.Get("官方 Java 安装包"), LauncherText.Get("仅下载"), LauncherText.Get("静默安装"), LauncherText.Get("取消"));
        if (action is not (1 or 2) || !CanManage) return;
        bool silent = action == 2;
        if (silent && !CanUninstall()) { ModMain.Hint(LauncherText.Get("请在游戏退出、启动任务结束后再安装系统 Java。")); return; }
        // A machine-wide installation must not overlap another MSI request.
        Queue(silent ? "system-msi" : "save-msi:" + package.Id,
            LauncherText.Format(silent ? "静默安装 Java {0}" : "下载 Java {0} 安装包", package.Version),
            (work, token, commit) => {
                var result = new JavaWindowsInstaller(client, new WindowsJavaInstallerPlatform()).SaveAsync(package, silent, publish => commit(() => {
                    if (silent && !CanUninstall()) throw new IOException(LauncherText.Get("请在游戏退出、启动任务结束后再安装系统 Java。"));
                    publish();
                }), value => work.Progress = value, token).GetAwaiter().GetResult();
                ModBase.RunInUi(() => {
                    if (result.Installed) ModJava.ManuallySearchJava();
                    ModMain.Hint(result.RestartRequired ? LauncherText.Get("Java 已安装，请在方便时重启 Windows。") :
                        result.Installed ? LauncherText.Get("Java 已安装，正在刷新本机列表。") :
                        LauncherText.Format("已保存到桌面：{0}", Path.GetFileName(result.Path)), ModMain.HintType.Green);
                });
            });
    }

    internal static Task<JavaUpdateResult> CheckAsync(Java runtime, CancellationToken token) =>
        catalog.CheckUpdateAsync(runtime, token);
}

/// <summary>On-demand only. A new filter, a Java rescan or a detached page invalidates the previous response.</summary>
internal sealed class JavaUpdatePanel : StackPanel
{
    private readonly FrameworkElement _check, _cancel;
    private readonly TextBlock _summary = Text("");
    // Results belong to individual rows, including separate installations of the same version.
    private readonly Dictionary<Java, Border> _slots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Java, JavaUpdateResult?> _results = new(ReferenceEqualityComparer.Instance);
    private readonly Func<Java, CancellationToken, Task<JavaUpdateResult>> _query;
    private Java[] _rows = [];
    private bool _editable, _busy;
    private CancellationTokenSource? _request;

    internal JavaUpdatePanel() : this(JavaRuntimeDownloads.CheckAsync) { }
    internal JavaUpdatePanel(Func<Java, CancellationToken, Task<JavaUpdateResult>> query)
    {
        _query = query;
        var bar = new DockPanel();
        _check = Command(LauncherText.Get("检查更新"), () => _ = CheckAsync());
        _check.IsEnabled = false;
        AutomationProperties.SetAutomationId(_check, "Java.CheckUpdates");
        _check.ToolTip = LauncherText.Get("检查列表中同一发行版、Java 主版本、架构和包类型的更新。不会自动安装。");
        DockPanel.SetDock(_check, Dock.Right);
        bar.Children.Add(_check);
        _cancel = Command(LauncherText.Get("取消检查"), Reset);
        AutomationProperties.SetAutomationId(_cancel, "Java.CancelCheck");
        _cancel.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_cancel, Dock.Right);
        bar.Children.Add(_cancel);
        _summary.Margin = new Thickness(0, 0, 8, 0);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        bar.Children.Add(_summary);
        Children.Add(bar);
        IsVisibleChanged += (_, _) => { if (!IsVisible && _request != null) Reset(); };
        Unloaded += (_, _) => Reset();
    }

    private static TextBlock Text(string text)
    {
        var item = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
#if PCLLF_CLASSIC
        item.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1");
#else
        item.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
#endif
        return item;
    }

    private static FrameworkElement Command(string label, Action action)
    {
#if PCLLF_CLASSIC
        var button = new MyButton { Text = label, Height = 30, Padding = new Thickness(12, 0, 12, 0) };
        button.Click += (_, _) => action();
        return button;
#else
        return GlassControls.Command(label, action, size: GlassControls.Size.Inline);
#endif
    }

    internal bool SetEntries(IReadOnlyList<Java> rows, bool busy, bool editable)
    {
        bool changed = !rows.SequenceEqual(_rows, ReferenceEqualityComparer.Instance);
        if (!changed && _busy == busy && _editable == editable) return false;
        _rows = rows.ToArray();
        _busy = busy;
        _editable = editable;
        Reset();
        if (changed) _slots.Clear();
        return changed;
    }

    internal FrameworkElement Header(Java java, TextBlock title)
    {
        var header = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        var slot = new Border { Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(slot, "Java.UpdateStatus");
        DockPanel.SetDock(slot, Dock.Right);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(slot);
        header.Children.Add(title);
        _slots[java] = slot;
        if (_results.TryGetValue(java, out var result)) Display(java, result);
        return header;
    }

    private void ClearResults()
    {
        _results.Clear();
        foreach (var slot in _slots.Values) {
            slot.Child = null;
            slot.Visibility = Visibility.Collapsed;
        }
    }

    private void Display(Java java, JavaUpdateResult? result)
    {
        if (!_slots.TryGetValue(java, out var slot)) return;
        FrameworkElement status;
        if (result is { State: JavaUpdateState.Available, Package: { } package }) {
            status = Command(LauncherText.Format("更新至 {0}", package.Version), () => {
                if (IsVisible && slot.IsVisible && _editable && !_busy && !ModJava.JavaListRefreshWorker.Running &&
                    _results.TryGetValue(java, out var latest) && ReferenceEquals(latest, result))
                    JavaRuntimeDownloads.StartInstall(package);
            });
            AutomationProperties.SetAutomationId(status, "Java.DownloadUpdate");
            status.ToolTip = LauncherText.Get("下载更新") + " · " + package.PackageType.ToUpperInvariant() + " · " + package.Architecture;
        } else {
            var (label, detail) = result?.State switch {
                JavaUpdateState.Current => ("已是最新", "已是最新版本"),
                JavaUpdateState.NoPackage => ("无匹配包", "没有匹配的安装包"),
                JavaUpdateState.Unknown => ("未确认", "版本或发行版信息不足，请重新搜索"),
                _ => ("查询失败", "查询失败，请重试")
            };
            string text = LauncherText.Get(label);
#if PCLLF_CLASSIC
            var badge = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1) };
            badge.SetResourceReference(Border.BackgroundProperty, "ColorBrush7");
            var caption = Text(text);
            caption.FontSize = 11.5;
            badge.Child = caption;
            status = badge;
#else
            status = GlassHeroCard.Chip(text, accent: false);
#endif
            status.ToolTip = LauncherText.Get(detail);
            AutomationProperties.SetName(status, text);
        }
        slot.Child = status;
        slot.Visibility = Visibility.Visible;
    }

    private void Reset()
    {
        var previous = _request;
        _request = null;
        previous?.Cancel();
        ClearResults();
        _summary.Text = LauncherText.Get("检查同一 Java 主版本的更新");
        ShowBusy(false);
    }

    private void ShowBusy(bool running)
    {
        _cancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _check.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        _check.IsEnabled = !running && _rows.Length > 0 && _editable && !_busy;
    }

    internal async Task CheckAsync()
    {
        if (!_check.IsEnabled || _request != null || !IsVisible || !JavaRuntimeDownloads.CanManage) return;
        var rows = _rows;
        using var request = _request = new CancellationTokenSource();
        ShowBusy(true);
        ClearResults();
        _summary.Text = LauncherText.Get("正在检查 Java 更新…");
        try {
            using var gate = new SemaphoreSlim(3);
            async Task<JavaUpdateResult?> Fetch(Java java) {
                await gate.WaitAsync(request.Token).ConfigureAwait(false);
                try {
                    return await _query(java, request.Token).ConfigureAwait(false);
                } catch (OperationCanceledException) when (request.IsCancellationRequested) { throw; }
                catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or TimeoutException or OperationCanceledException or ArgumentException) {
                    return null;
                } finally { gate.Release(); }
            }
            var results = await Task.Run(() => Task.WhenAll(rows.Select(Fetch)), request.Token);
            if (!ReferenceEquals(_request, request) || request.IsCancellationRequested || !IsVisible) return;
            if (!JavaRuntimeDownloads.CanManage || ModJava.JavaListRefreshWorker.Running) {
                SetEntries(rows, ModJava.JavaListRefreshWorker.Running, JavaRuntimeDownloads.CanManage);
                return;
            }
            int available = 0, current = 0;
            for (int i = 0; i < rows.Length; i++) {
                var result = results[i];
                if (result?.State == JavaUpdateState.Current) current++;
                if (result is { State: JavaUpdateState.Available, Package: not null }) available++;
                _results[rows[i]] = result;
                Display(rows[i], result);
            }
            _summary.Text = LauncherText.Format("可更新 {0} · 已是最新 {1} · 未确认 {2}", available, current, rows.Length - available - current);
        } catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e) {
            if (ReferenceEquals(_request, request)) {
                _summary.Text = LauncherText.Get("查询失败，请重试");
                MeloongCore.Logger.Warn(e, "检查 Java 更新失败", MeloongCore.LogBehavior.None);
            }
        } finally {
            if (ReferenceEquals(_request, request)) { _request = null; ShowBusy(false); }
        }
    }
}
