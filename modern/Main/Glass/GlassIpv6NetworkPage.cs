// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PCL;

/// <summary>Beta configuration and truthful live status for IPv6 connection and segmented transport experiments.</summary>
internal sealed class GlassIpv6NetworkPage : GlassWorkspacePage
{
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 18) };
    private readonly DispatcherTimer _timer;
    private StackPanel? _downloadStatus;
    private TextBlock? _connectionStatus;
    private bool _open;

    internal GlassIpv6NetworkPage()
    {
        var scroll = GlassDialogControls.Scroll(); scroll.Content = _sections; Child = scroll; AttachScroll(scroll);
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => RefreshLiveState();
        Loaded += (_, _) => { _open = true; Refresh(); _timer.Start(); };
        Unloaded += (_, _) => { _open = false; _timer.Stop(); };
        Ipv6TcpConnectionService.Shared.StatusChanged += OnConnectionChanged;
    }

    private void OnConnectionChanged(Ipv6TcpStatus status) => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_open && _connectionStatus is not null) _connectionStatus.Text = Describe(status);
    }));

    internal void Open() { Refresh(); Scroll?.ScrollToTop(); }

    private void Refresh()
    {
        _sections.Children.Clear(); _downloadStatus = null; _connectionStatus = null;
        _sections.Children.Add(GlassDialogControls.Notice(
            "Beta 实验功能：IPv6 分片下载已实现独立网络层与多源绑定策略；IPv6 联机已实现直接 TCP 连接与状态机。开发环境无法提供真实的公网多 IPv6/对端环境，因此尚未完成真实公网下载、真实联机或运营商穿透验证，不能把本地构建通过视为联机成功。",
            DialogTone.Warning));
        BuildConnection();
        BuildDownloadStatus();
        BuildSources();
    }

    private void BuildConnection()
    {
        Ipv6ConnectionOptions saved = Ipv6SettingKeys.ReadConnectionOptions();
        var group = GlassSettingRows.Group(_sections, LauncherText.Get("IPv6 联机 · Beta"));
        var enabled = new CheckBox { Content = LauncherText.Get("启用 IPv6 联机配置"), IsChecked = saved.Enabled, Style = Theme.Style("GlassPresentationCheckBox"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(enabled, "启用 IPv6 联机");
        GlassSettingRows.Row(group, LauncherText.Get("启用"), LauncherText.Get("关闭时不会发起任何 TCP 连接。启用只表示允许配置连接，不代表运营商允许入站连接。"), enabled);
        var target = GlassDialogControls.TextBox(saved.TargetAddress); target.MaxLength = 100;
        var targetHost = GlassDialogControls.WithPlaceholder(target, "例如 [2408:8207::1234]:25565");
        GlassSettingRows.Row(group, LauncherText.Get("目标 IPv6 地址"), LauncherText.Get("纯 IPv6 字面量使用右侧端口；带端口的写法必须加方括号，如 [2408:8207::1234]:25565。已带端口时不会再重复拼接。"), targetHost);
        var port = GlassDialogControls.TextBox(saved.Port.ToString(CultureInfo.InvariantCulture)); port.MaxLength = 5;
        GlassSettingRows.Row(group, LauncherText.Get("端口"), LauncherText.Get("1–65535；若地址写成 [IPv6]:端口，以地址中的端口为准。"), GlassDialogControls.WithPlaceholder(port, "25565"));
        var timeout = new ComboBox { Style = Theme.Style("GlassPresentationComboBox") };
        foreach (int seconds in new[] { 5, 10, 20, 30, 60 }) timeout.Items.Add(new ComboBoxItem { Content = seconds + " 秒", Tag = seconds, Style = Theme.Style("GlassPresentationComboItem") });
        timeout.SelectedItem = timeout.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (int)item.Tag == saved.TimeoutSeconds) ?? timeout.Items[1];
        GlassSettingRows.Row(group, LauncherText.Get("连接超时"), LauncherText.Get("只作用于 TCP 握手；超时会报告连接失败。"), timeout);
        var reconnect = new CheckBox { Content = LauncherText.Get("断线后自动重连"), IsChecked = saved.AutoReconnect, Style = Theme.Style("GlassPresentationCheckBox"), VerticalAlignment = VerticalAlignment.Center };
        GlassSettingRows.Row(group, LauncherText.Get("自动重连"), LauncherText.Get("连接失败或对端关闭后按 1、2、4…秒退避重试，最长 15 秒；手动断开立即停止。"), reconnect);
        var statusText = Theme.Text(Describe(Ipv6TcpConnectionService.Shared.Status)); statusText.TextWrapping = TextWrapping.Wrap; _connectionStatus = statusText;
        var statusRow = GlassSettingRows.Row(group, LauncherText.Get("连接状态"), null, null, wide: true);
        statusRow.AddBelow(statusText);
        var actions = new WrapPanel();
        Button connect = GlassControls.Command("保存并连接", null, GlassControls.Tone.Primary); connect.Margin = new Thickness(0, 0, 8, 8);
        connect.Click += (_, _) =>
        {
            if (!int.TryParse(port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int portValue) || portValue is < 1 or > 65535)
            { ModMain.Hint("端口必须是 1 到 65535 的整数。", ModMain.HintType.Red); return; }
            Settings.Set(Ipv6SettingKeys.ConnectionEnabled, enabled.IsChecked == true); Settings.Set(Ipv6SettingKeys.ConnectionTarget, target.Text.Trim());
            Settings.Set(Ipv6SettingKeys.ConnectionPort, portValue); Settings.Set(Ipv6SettingKeys.ConnectionTimeout, (int)((ComboBoxItem)timeout.SelectedItem).Tag);
            Settings.Set(Ipv6SettingKeys.ConnectionAutoReconnect, reconnect.IsChecked == true);
            _ = Ipv6TcpConnectionService.Shared.ConnectAsync(Ipv6SettingKeys.ReadConnectionOptions());
        };
        actions.Children.Add(connect);
        Button disconnect = GlassControls.Command("断开", () => _ = Ipv6TcpConnectionService.Shared.DisconnectAsync(), GlassControls.Tone.Normal); disconnect.Margin = new Thickness(0, 0, 8, 8); actions.Children.Add(disconnect);
        Button save = GlassControls.Command("仅保存配置", () =>
        {
            if (!int.TryParse(port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int portValue) || portValue is < 1 or > 65535)
            { ModMain.Hint("端口必须是 1 到 65535 的整数。", ModMain.HintType.Red); return; }
            Settings.Set(Ipv6SettingKeys.ConnectionEnabled, enabled.IsChecked == true); Settings.Set(Ipv6SettingKeys.ConnectionTarget, target.Text.Trim());
            Settings.Set(Ipv6SettingKeys.ConnectionPort, portValue); Settings.Set(Ipv6SettingKeys.ConnectionTimeout, (int)((ComboBoxItem)timeout.SelectedItem).Tag);
            Settings.Set(Ipv6SettingKeys.ConnectionAutoReconnect, reconnect.IsChecked == true); ModMain.Hint("IPv6 联机配置已保存。", ModMain.HintType.Green);
        }); save.Margin = new Thickness(0, 0, 8, 8); actions.Children.Add(save);
        GlassSettingRows.Row(group, LauncherText.Get("操作"), LauncherText.Get("连接只代表 TCP 握手成功，不会自动修改 Minecraft 的联机目标，也不保证能穿透运营商 NAT、防火墙或入站限制。"), null, wide: true).AddBelow(actions);
    }

    private void BuildDownloadStatus()
    {
        var group = GlassSettingRows.Group(_sections, LauncherText.Get("IPv6 分片下载 · Beta"));
        GlassSettingRows.Row(group, "配置入口", "启用开关、分片数量、每连接超时、强制 IPv6 与是否允许回退 IPv4 位于“设置 → 个性化 → IPv6 分片下载 · Beta”。", null);
        _downloadStatus = new StackPanel();
        var statusRow = GlassSettingRows.Row(group, LauncherText.Get("当前下载状态"), LauncherText.Get("这里显示独立分片网络层的实时状态、不同公网源计数、各分片进度与仅针对失败分片的重试次数。"), null, wide: true);
        statusRow.AddBelow(_downloadStatus); RenderDownloadStatus();
    }

    private void BuildSources()
    {
        var group = GlassSettingRows.Group(_sections, LauncherText.Get("本机公网源地址 · Beta"));
        Ipv6DownloadOptions options = Ipv6NetworkOptionsStore.Read(); Ipv6SourceSnapshot found = Ipv6NetworkAddressResolver.Discover(Ipv6SettingKeys.ReadDownloadOptions());
        string summary = $"自动发现：公网 IPv6 {found.PublicIpv6.Count} 个" + (found.PublicIpv6.Count > 0 ? "（" + string.Join(", ", found.PublicIpv6) + "）" : "") +
            "；公网 IPv4 " + found.PublicIpv4.Count + " 个。" + (found.PublicIpv6.Count == 1 && found.PublicIpv4.Count == 0 ? " 只有一个公网 IPv6 时只能降级为同 IP 多线程，不是真正的多个不同公网 IP。" : "") +
            (found.DiscoveryWarning is null ? "" : " " + found.DiscoveryWarning);
        GlassSettingRows.Row(group, "自动发现结果", summary, null);
        var v6Box = GlassDialogControls.TextBox(string.Join(Environment.NewLine, options.ManualIpv6Addresses)); v6Box.AcceptsReturn = true; v6Box.MinHeight = 76; v6Box.MaxLength = 8000;
        var row6 = GlassSettingRows.Row(group, "手动添加 IPv6 源地址", Ipv6NetworkOptionsStore.RiskNotice + " 每行一个地址，不要填写目标服务器地址。", null, wide: true); row6.AddBelow(v6Box);
        var v4Box = GlassDialogControls.TextBox(string.Join(Environment.NewLine, options.ManualIpv4Addresses)); v4Box.AcceptsReturn = true; v4Box.MinHeight = 62; v4Box.MaxLength = 8000;
        var row4 = GlassSettingRows.Row(group, "手动添加 IPv4 源地址", "仅在确认网卡确实拥有公网 IPv4 时填写，每行一个。多数家庭宽带的 100.64/10、192.168/16 等地址会被拒绝。", null, wide: true); row4.AddBelow(v4Box);
        var save = GlassControls.Command("校验并保存手动地址", () =>
        {
            try { Ipv6NetworkOptionsStore.SaveManualAddresses(v6Box.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries), v4Box.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)); ModMain.Hint("已保存手动源地址；真正绑定时仍会验证该地址是否属于本机。", ModMain.HintType.Green); Refresh(); }
            catch (Exception error) { Logger.Warn(error, "保存手动公网源地址失败"); ModMain.Hint(error.Message, ModMain.HintType.Red); }
        }, GlassControls.Tone.Primary); save.Margin = new Thickness(0, 8, 0, 0); row4.AddBelow(save);
    }

    private void RefreshLiveState()
    {
        if (!_open) return;
        if (_connectionStatus is not null) _connectionStatus.Text = Describe(Ipv6TcpConnectionService.Shared.Status);
        RenderDownloadStatus();
    }

    private void RenderDownloadStatus()
    {
        if (_downloadStatus is null) return; _downloadStatus.Children.Clear();
        SegmentedDownloadStatus status = Ipv6SegmentedDownloadService.Current;
        TextBlock headline = Theme.Text($"{PhaseName(status.Phase)} · {status.Message}"); headline.TextWrapping = TextWrapping.Wrap; headline.Margin = new Thickness(0, 0, 0, 4); _downloadStatus.Children.Add(headline);
        if (status.Phase == SegmentedDownloadPhase.Idle) return;
        _downloadStatus.Children.Add(Theme.Note($"总进度 {status.Progress * 100:0.0}%（{FormatBytes(status.BytesDownloaded)} / {FormatBytes(status.TotalBytes)}）· 重试 {status.RetryCount} 次 · 实际不同公网源 {status.DistinctSources.Count} 个", 12));
        if (status.DegradedSingleSource) { TextBlock warning = Theme.Note("降级提示：当前只有一个可用公网源，多个分片共享同一公网 IP，不能宣传为多公网 IP 下载。", 12); warning.TextWrapping = TextWrapping.Wrap; warning.Foreground = (System.Windows.Media.Brush)Resources["GlassPresentationDangerText"]; _downloadStatus.Children.Add(warning); }
        else if (status.UsesMultiplePublicSources) _downloadStatus.Children.Add(Theme.Note("已在成功建立连接的分片中观察到多个不同公网源地址。", 12));
        foreach (SegmentedShardStatus shard in status.Shards ?? Array.Empty<SegmentedShardStatus>())
        {
            TextBlock row = Theme.Note($"分片 {shard.Index + 1} · {ShardName(shard.State)} · {FormatBytes(shard.BytesReceived)}/{FormatBytes(shard.Length)} · 源 {shard.SourceAddress} · 尝试 {shard.Attempts}（重试 {shard.RetryCount}）" + (shard.LastError is null ? "" : " · " + shard.LastError), 12);
            row.TextWrapping = TextWrapping.Wrap; row.Margin = new Thickness(0, 3, 0, 0); _downloadStatus.Children.Add(row);
        }
        if (status.Integrity is not null) _downloadStatus.Children.Add(Theme.Note("完整性：" + status.Integrity, 12));
    }

    private static string Describe(Ipv6TcpStatus status) => $"{ConnectionName(status.State)} · {status.Message}" + (status.Attempt > 1 ? $" · 第 {status.Attempt} 次尝试" : "");
    private static string ConnectionName(Ipv6TcpState state) => state switch { Ipv6TcpState.Disabled => "已停用", Ipv6TcpState.Unconnected => "未连接", Ipv6TcpState.Connecting => "连接中", Ipv6TcpState.Connected => "已连接", Ipv6TcpState.ReconnectWaiting => "等待自动重连", Ipv6TcpState.Failed => "连接失败", _ => "未知" };
    private static string PhaseName(SegmentedDownloadPhase phase) => phase switch { SegmentedDownloadPhase.Idle => "空闲", SegmentedDownloadPhase.Discovering => "发现源地址", SegmentedDownloadPhase.Probing => "探测范围支持", SegmentedDownloadPhase.Downloading => "下载中", SegmentedDownloadPhase.Verifying => "完整性校验", SegmentedDownloadPhase.Completed => "已完成", SegmentedDownloadPhase.Failed => "失败", SegmentedDownloadPhase.Canceled => "已取消", _ => "未知" };
    private static string ShardName(SegmentedShardState state) => state switch { SegmentedShardState.Pending => "等待", SegmentedShardState.Connecting => "连接中", SegmentedShardState.Downloading => "下载中", SegmentedShardState.Retrying => "重试中", SegmentedShardState.Completed => "完成", SegmentedShardState.Failed => "失败", SegmentedShardState.Canceled => "取消", _ => "未知" };
    private static string FormatBytes(long value) => value >= 1024 * 1024 ? $"{value / 1024d / 1024d:0.00} MB" : value >= 1024 ? $"{value / 1024d:0.0} KB" : value + " B";
}
