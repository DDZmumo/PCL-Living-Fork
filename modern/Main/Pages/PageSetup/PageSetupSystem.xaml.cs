// SPDX-License-Identifier: MPL-2.0
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MeloongCore;

namespace PCL;

public partial class PageSetupSystem : GlassWorkspacePage
{
    private bool _bindingMode;
    private bool _threadWarningQueued;
    private bool _multiPathReading;
    private readonly DispatcherTimer _multiPathTimer;

    public PageSetupSystem()
    {
        InitializeComponent();
        AttachScroll(PanBack);
        AttachPlaceholder(TextSystemCache, LauncherText.Get("默认"));
        SettingService.BindNativeControls(this);
        BindHint(SliderDownloadThread, value => (value + 1).ToString());
        BindHint(SliderDownloadSpeed, SpeedLimitText);
        BindHint(SliderDebugAnim, value => value == 30 ? "关闭" : $"{(value + 1) / 10.0:0.#}x");
        SliderDownloadThread.ValueChanged += (_, _) => QueueThreadWarning();
        SliderDownloadThread.LostMouseCapture += (_, _) => QueueThreadWarning();
        CheckDebugMode.Checked += DebugModeChanged;
        CheckDebugMode.Unchecked += DebugModeChanged;
        CheckModpackMode.Checked += ModeChanged;
        CheckModpackMode.Unchecked += ModeChanged;
        BtnSystemSettingExp.Click += (_, _) => ModMain.Hint(LauncherText.Get("该功能尚在开发中！"), Log: false);
        BtnSystemSettingImp.Click += (_, _) => ModMain.Hint(LauncherText.Get("该功能尚在开发中！"), Log: false);
        RefreshBackupRetention();
        _multiPathTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _multiPathTimer.Tick += (_, _) => { RefreshMultiPathLive(); RefreshLocalReuseLog(); };
        RefreshMultiPathControls();
        Loaded += (_, _) => {
            PanBack.ScrollToTop();
            Reload();
            RefreshBackupStorage();
            _multiPathTimer.Start();
            RefreshMultiPathLive();
            RefreshLocalReuseLog();
        };
        Unloaded += (_, _) => _multiPathTimer.Stop();
    }

    public void Reload()
    {
        ModAnimation.AniControlEnabled++;
        try
        {
            SettingService.RefreshSettings(this);
            RefreshModpackSwitch();
            RefreshBackupRetention();
            RefreshMultiPathControls();
        }
        finally { ModAnimation.AniControlEnabled--; }
    }

    internal void RefreshModpackSwitch()
    {
        _bindingMode = true;
        try
        {
            CheckModpackMode.IsChecked = ModModpackMode.Enabled;
            LabModpackMode.Visibility = CheckModpackMode.Visibility = ModModpackMode.CanEnable ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _bindingMode = false; }
    }

    private void ModeChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || _bindingMode) return;
        _bindingMode = true;
        try { ModModpackMode.Toggle(CheckModpackMode); }
        finally { _bindingMode = false; }
    }

    // ---------- Sections ----------
    // The workbench's settings show this page as three entries, each with its own groups:
    // 下载与资源 (下载, 社区资源), 备份与还原 (世界备份与环境还原点) and 通用 (辅助功能, 启动器, 调试选项).
    // Without a section (the modpack mode's layout) every group shows.
    private FormMain.PageSubType? _section;

    private FrameworkElement[] SectionGroups(FormMain.PageSubType? section) => section switch {
        FormMain.PageSubType.SetupDownload => new FrameworkElement[] { GroupDownload, GroupMultiPath, GroupCommunity },
        FormMain.PageSubType.SetupBackup => new FrameworkElement[] { CardBackupSettings },
        FormMain.PageSubType.SetupSystem => new FrameworkElement[] { GroupAccessibility, GroupLauncher, CardDebug },
        _ => new FrameworkElement[] { GroupDownload, GroupMultiPath, CardBackupSettings, GroupCommunity, GroupAccessibility, GroupLauncher, CardDebug }
    };

    /// <summary>Shows only the groups of <paramref name="section"/> (SetupDownload, SetupBackup or SetupSystem).</summary>
    internal void ShowSection(FormMain.PageSubType section)
    {
        if (_section == section) return;
        _section = section;
        FrameworkElement[] shown = SectionGroups(section);
        bool first = true;
        foreach (FrameworkElement group in SectionGroups(null))
        {
            bool visible = Array.IndexOf(shown, group) >= 0;
            group.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;
            // The first group keeps the page's top spacing.
            group.Margin = new Thickness(group.Margin.Left, first ? 15 : 0, group.Margin.Right, group.Margin.Bottom);
            first = false;
        }
    }

    private string SectionName => _section switch {
        FormMain.PageSubType.SetupDownload => "下载与资源",
        FormMain.PageSubType.SetupBackup => "备份与还原",
        FormMain.PageSubType.SetupSystem => "通用",
        _ => "启动器"
    };

    /// <summary>Resets the settings of the groups shown (all of them without a section).</summary>
    public void Reset()
    {
        string name = SectionName;
        try
        {
            FrameworkElement[] groups = SectionGroups(_section);
            if (Array.IndexOf(groups, CardBackupSettings) >= 0)
            {
                Settings.Reset("LaunchWorldBackupKeepAll");
                Settings.Reset("LaunchEnvironmentHistoryAutoCleanup");
            }
            foreach (FrameworkElement group in groups) SettingService.ResetSettings(group);
            Logger.Info($"已初始化{name}设置");
            ModMain.Hint($"已初始化{name}设置！", ModMain.HintType.Green);
        }
        catch (Exception error) { Logger.Error(error, $"初始化{name}设置失败", LogBehavior.Alert); }
        Reload();
    }

    private static string SpeedLimitText(int value) => value switch {
        <= 14 => $"{(value + 1) * 0.1:0.#} M/s",
        <= 31 => $"{(value - 11) * 0.5:0.#} M/s",
        <= 41 => $"{value - 21} M/s",
        _ => "无限制"
    };

    private static void BindHint(Slider slider, Func<int, string> format)
    {
        var hint = new GlassPageResources.SliderDragHint(slider);
        hint.SetText(format((int)slider.Value));
        slider.ValueChanged += (_, _) => hint.SetText(format((int)slider.Value));
    }

    private void RefreshMultiPathControls()
    {
        _multiPathReading = true;
        try
        {
            SelectByTag(ComboMultiPathShards, Settings.Get<int>(Ipv6SettingKeys.DownloadShards));
            SelectByTag(ComboMultiPathTimeout, Settings.Get<int>(Ipv6SettingKeys.DownloadTimeout));
        }
        finally { _multiPathReading = false; }
        static void SelectByTag(ComboBox combo, int value)
        {
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => int.TryParse(item.Tag?.ToString(), out int tag) && tag == value) ?? combo.Items[0];
        }
    }

    private void MultiPathOptionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_multiPathReading || !IsLoaded || sender is not ComboBox { SelectedItem: ComboBoxItem item } || !int.TryParse(item.Tag?.ToString(), out int value)) return;
        Settings.Set(ReferenceEquals(sender, ComboMultiPathShards) ? Ipv6SettingKeys.DownloadShards : Ipv6SettingKeys.DownloadTimeout, value);
    }

    private async void MultiPathDiagnose_Click(object sender, RoutedEventArgs args)
    {
        if (!Uri.TryCreate(TextMultiPathDiagnosticUrl.Text.Trim(), UriKind.Absolute, out Uri? target) || target.Scheme is not ("http" or "https"))
        { LabMultiPathDiagnostic.Text = "请输入有效的 HTTP 或 HTTPS 文件地址。"; return; }
        BtnMultiPathDiagnose.IsEnabled = false; LabMultiPathDiagnostic.Text = "正在逐条绑定公网源并探测目标，请稍候…";
        try
        {
            MultiPathDiagnosticReport report = await MultiPathNetworkDiagnostics.RunAsync(target, Ipv6SettingKeys.ReadDownloadOptions());
            LabMultiPathDiagnostic.Text = report.Summary + Environment.NewLine + string.Join(Environment.NewLine,
                report.Paths.Select(path => $"{(path.Reachable ? "可达" : "失败")} · {path.Family} {path.SourceAddress} · 延迟 {path.AverageLatencyMs:0.0} ms · 抖动 {path.JitterMs:0.0} ms · 成功 {path.Successes}/{path.Samples} · 评分 {path.Score:0.0}" + (path.Error is null ? "" : " · " + path.Error)));
        }
        catch (Exception error) { Logger.Warn(error, "多路径网络诊断失败"); LabMultiPathDiagnostic.Text = "诊断失败：" + error.Message; }
        finally { BtnMultiPathDiagnose.IsEnabled = true; }
    }

    private void MultiPathNetworkDetails_Click(object sender, RoutedEventArgs args) => ModMain.FrmMain?.PageChange(FormMain.PageType.Other, FormMain.PageSubType.OtherIpv6);

    private void RefreshMultiPathLive()
    {
        if (LabMultiPathLive is null) return;
        SegmentedDownloadStatus status = Ipv6SegmentedDownloadService.Current;
        string header = $"{status.Phase} · {status.Message}";
        if (status.Phase == SegmentedDownloadPhase.Idle) { LabMultiPathLive.Text = header + "；当前没有多路径传输任务在运行。"; return; }
        string sources = status.DistinctSources.Count == 0 ? "尚无已绑定路径" : string.Join(" / ", status.DistinctSources);
        var lines = new System.Collections.Generic.List<string> {
            header,
            $"实际绑定 {status.DistinctSources.Count} 个不同公网源：{sources}；总速度 {status.BytesPerSecond / 1024d / 1024d:0.00} MiB/s；重试 {status.RetryCount} 次" + (status.DegradedSingleSource ? "；当前为同源多线程降级，不是多 IP 加速" : status.UsesMultiplePublicSources ? "；正在使用多 IP 多路径" : "")
        };
        foreach (SegmentedShardStatus shard in status.Shards ?? Array.Empty<SegmentedShardStatus>())
            lines.Add($"分片 {shard.Index + 1}: {shard.SourceAddress} -> {(status.Source?.Authority ?? "目标")} · {shard.State} · {shard.BytesReceived}/{shard.Length} 字节 · {shard.BytesPerSecond / 1024d / 1024d:0.00} MiB/s · 尝试 {shard.Attempts} · 绑定={shard.SourceBound}" + (shard.LastError is null ? "" : " · " + shard.LastError));
        LabMultiPathLive.Text = string.Join(Environment.NewLine, lines);
    }

    private void ClearLocalReuseLog_Click(object sender, RoutedEventArgs args) { LocalResourceReuseService.ClearReuseList(); RefreshLocalReuseLog(); }

    private void RefreshLocalReuseLog()
    {
        if (LabLocalReuseLog is null) return;
        var records = LocalResourceReuseService.CurrentReuseList;
        if (records.Count == 0) { LabLocalReuseLog.Text = "本次运行尚未复用本地资源（或开关已关闭）。"; return; }
        LabLocalReuseLog.Text = $"本次运行共复用 {records.Count} 项：" + Environment.NewLine + string.Join(Environment.NewLine, records.AsEnumerable().Reverse().Select(item =>
            $"[{item.TimeUtc.ToLocalTime():HH:mm:ss}] {item.Operation} · {Path.GetFileName(item.Source)} → {item.Destination} · {item.Hash} · {item.Bytes} 字节"));
    }

    private void QueueThreadWarning()
    {
        if (_threadWarningQueued || !IsLoaded || ModAnimation.AniControlEnabled != 0 ||
            SliderDownloadThread.IsMouseCaptureWithin || SliderDownloadThread.Value < 100 ||
            Settings.Get<bool>("HintDownloadThread")) return;
        _threadWarningQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            _threadWarningQueued = false;
            if (!IsLoaded || SliderDownloadThread.Value < 100 || Settings.Get<bool>("HintDownloadThread")) return;
            Settings.Set("HintDownloadThread", true);
            ModMain.MyMsgBox("如果设置过多的下载线程，可能会导致下载时出现严重的卡顿。\r\n一般设置 64 线程即可满足大多数下载需求。",
                LauncherText.Get("警告"), LauncherText.Get("我知道了"), IsWarn: true);
        }));
    }

    private void DebugModeChanged(object sender, RoutedEventArgs args)
    {
        if (IsLoaded && ModAnimation.AniControlEnabled == 0)
            ModMain.Hint(LauncherText.Get("部分调试信息将在刷新或启动器重启后切换显示！"));
    }
}
