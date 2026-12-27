// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;
using MeloongCore.Wpf;

namespace PCL;

internal sealed partial class GlassPersonalizationPage
{
    private Action? _refreshMusicCacheUsage;

    internal void RefreshMusicCacheUsage()
    {
        if (_active) _refreshMusicCacheUsage?.Invoke();
    }

    private void BuildMusicStorageSettings(GlassSettingRowStack playback, GlassSettingRowStack folders, GlassSettingRowStack visuals)
    {
        var library = NeuroMusicLibrary.Current;
        var rows = new GlassSettingRowStack();
        var limit = new ComboBox { Style = _resources.Style("GlassPresentationComboBox") };
        AutomationProperties.SetAutomationId(limit, "Neuro.Music.CacheLimit");
        foreach (int mib in NeuroMusicLibrary.CacheLimitsMiB)
            limit.Items.Add(new ComboBoxItem { Content = mib == 0 ? "关闭" : $"{mib} MiB",
                Tag = mib, Style = _resources.Style("GlassPresentationComboItem") });
        limit.ToolTip = "在线播放时按需缓存已听片段，切歌后释放。";
        limit.Width = 100;
        GlassPageLayout.SetKeepWidth(limit, true);
        limit.SelectionChanged += (_, _) => {
            if (!_active || _syncing || limit.SelectedItem is not ComboBoxItem { Tag: int mib }) return;
            library.SetCacheLimit(mib);
            ModMusic.MusicSetCacheLimit(mib);
            RefreshMusicCacheUsage();
        };

        var clear = ActionButton("清空缓存", () => ModMusic.MusicClearCache());
        clear.Margin = new Thickness();
        AutomationProperties.SetAutomationId(clear, "Neuro.Music.ClearCache");
        limit.Margin = new Thickness(0, 0, 8, 0);
        var cacheRow = GlassSettingRows.Row(rows, "回听缓存", "当前占用  0 B",
            new StackPanel { Orientation = Orientation.Horizontal, Children = { limit, clear } });
        var usage = cacheRow.Description;
        AutomationProperties.SetName(limit, "回听缓存上限");
        clear.ToolTip = "释放内存，不影响本地文件和当前播放";
        AutomationProperties.SetName(clear, "清空缓存");
        AutomationProperties.SetAutomationId(usage, "Neuro.Music.CacheUsage");
        long previousKiB = -1;
        _refreshMusicCacheUsage = () => {
            long bytes = ModMusic.MusicCacheBytes;
            long kib = bytes == 0 ? 0 : Math.Max(1, bytes / 1024);
            if (kib == previousKiB) return;
            previousKiB = kib;
            clear.IsEnabled = bytes > 0;
            usage.Text = kib switch {
                0 => "当前占用  0 B",
                < 1024 => $"当前占用  {kib} KiB",
                _ => $"当前占用  {kib / 1024d:0.00} MiB"
            };
        };

        var folderRow = GlassSettingRows.Row(folders, "歌曲下载位置", " ", null);
        folderRow.Title.ToolTip = "刷新曲库时会加入此文件夹内的歌曲。切换目录不会移动或删除已有文件。";
        var path = folderRow.Description;
        path.TextWrapping = TextWrapping.NoWrap;
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(path, "Neuro.Music.DownloadFolder");
        var choose = ActionButton("更改位置", () => {
            string? initial = NeuroMusicLibrary.TryDownloadFolder(library.DownloadFolder, false, out var current, out _)
                ? current : null;
            string? selected = Dialogs.SelectFolder("选择歌曲下载位置", false, initial).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(selected) && !library.SetDownloadFolder(selected, out var error))
                ModMain.Hint(error, ModMain.HintType.Red);
        });
        var open = ActionButton("打开", () => {
            if (NeuroMusicLibrary.TryDownloadFolder(library.DownloadFolder, true, out var folder, out var error))
                ModBase.OpenExplorer(folder + "\\");
            else ModMain.Hint(error, ModMain.HintType.Red);
        });
        var reset = ActionButton("恢复默认", () => library.SetDownloadFolder(null, out _));
        reset.ToolTip = NeuroMusicLibrary.DefaultDownloadFolder;
        AutomationProperties.SetAutomationId(choose, "Neuro.Music.ChooseDownloadFolder");
        AutomationProperties.SetAutomationId(open, "Neuro.Music.OpenDownloadFolder");
        AutomationProperties.SetAutomationId(reset, "Neuro.Music.ResetDownloadFolder");
        folderRow.AddBelow(new WrapPanel { Children = { open, choose, reset } });
        _readers.Add(() => {
            limit.SelectedIndex = NeuroMusicLibrary.CacheLimitsMiB.IndexOf(library.CacheLimitMiB);
            RefreshMusicCacheUsage();
            path.Text = library.UsesDefaultDownloadFolder ? @"启动器目录\PCL\MusicDownloads" : library.DownloadFolder;
            path.ToolTip = library.DownloadFolder;
            if (!library.UsesDefaultDownloadFolder &&
                !NeuroMusicLibrary.TryDownloadFolder(library.DownloadFolder, false, out _, out var reason)) {
                path.Text = "目录不可用  ·  " + library.DownloadFolder;
                path.ToolTip = reason + Environment.NewLine + library.DownloadFolder;
            }
            reset.IsEnabled = !library.UsesDefaultDownloadFolder;
        });

        var remember = new CheckBox { Style = _resources.Style("GlassPresentationSwitch") };
        AutomationProperties.SetName(remember, "记录最近播放");
        AutomationProperties.SetAutomationId(remember, "Neuro.Music.RememberHistory");
        remember.Click += (_, _) => {
            if (_active && !_syncing) library.SetRememberHistory(remember.IsChecked == true);
        };
        var erase = ActionButton("清空记录", () => {
            if (ModMain.MyMsgBox("清空本地和在线的最近播放记录？歌曲、歌单和收藏都会保留。", "清空播放记录",
                "清空", "取消", IsWarn: true) == 1) library.ClearHistory();
        });
        erase.Margin = new Thickness();
        AutomationProperties.SetAutomationId(erase, "Neuro.Music.ClearHistory");
        remember.Margin = new Thickness(0, 0, 14, 0);
        remember.VerticalAlignment = VerticalAlignment.Center;
        remember.ToolTip = "关闭后不再新增记录，已有记录会保留";
        erase.ToolTip = "仅清空最近播放，保留歌曲、收藏和歌单";
        GlassSettingRows.Row(rows, "记录最近播放", "本地和在线各 50 首",
            new StackPanel { Orientation = Orientation.Horizontal, Children = { remember, erase } });
        _readers.Add(() => {
            remember.IsChecked = library.RememberHistory;
            erase.IsEnabled = library.HasHistory;
        });
        BuildMusicBoard(playback, folders, visuals, rows);
    }

    private void BuildMusicBoard(GlassSettingRowStack playback, GlassSettingRowStack folders,
        GlassSettingRowStack visuals, GlassSettingRowStack storage)
    {
        var board = new Grid();
        GlassPageLayout.PreserveRowSize(board);
        board.ColumnDefinitions.Add(new ColumnDefinition());
        board.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 4; ++i) board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sections.Children.Add(board);
        AddCard("播放", "Playback", "M7,16 V5 L18,2 V13 M7,8 L18,5 M7,16 A3,2.5 0 1 1 1,16 A3,2.5 0 1 1 7,16 M18,13 A3,2.5 0 1 1 12,13 A3,2.5 0 1 1 18,13", playback);
        AddCard("曲库与下载", "Folders", "M1,5 Q1,3 3,3 H8 L10,5 H17 Q19,5 19,7 V15 Q19,17 17,17 H3 Q1,17 1,15 Z M2,8 H18", folders);
        AddCard("音频可视化", "Spectrum", "M2,8 V12 M6,4 V16 M10,1 V19 M14,6 V14 M18,8 V12", visuals);
        AddCard("缓存与记录", "Storage", "M2,9 A8,8 0 1 1 4,15 M2,4 V9 H7 M10,5 V10 L13,12", storage);
        bool? paired = null;
        void Fit(double width) {
            bool two = width >= 726;
            if (paired == two) return;
            paired = two;
            for (int i = 0; i < board.Children.Count; i++) {
                var card = (FrameworkElement)board.Children[i];
                Grid.SetRow(card, two ? i / 2 : i);
                Grid.SetColumn(card, two ? i % 2 : 0);
                Grid.SetColumnSpan(card, two ? 1 : 2);
                card.Margin = new Thickness(two && i % 2 == 1 ? 6 : 0, 0, two && i % 2 == 0 ? 6 : 0, 12);
            }
        }
        Fit(0);
        board.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(e.NewSize.Width); };

        void AddCard(string name, string key, string data, GlassSettingRowStack rows) {
            var icon = new ShapePath {
                Data = Geometry.Parse(data), Stretch = Stretch.Uniform, Width = 17, Height = 17, StrokeThickness = 1.7,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Margin = new Thickness(0, 0, 9, 0)
            };
            icon.SetResourceReference(ShapePath.StrokeProperty, "GlassPresentationAccent");
            var title = GlassSettingRows.Heading(name);
            title.FontSize = 16;
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5), Children = { icon, title } };
            foreach (var row in rows.Children.OfType<GlassSettingRow>()) {
                row.MinHeight = rows == playback ? 36 : 40;
                row.Margin = new Thickness(0, 7, 0, 7);
                row.Below.Margin = new Thickness(0, 6, 0, 0);
                foreach (var control in row.Children.OfType<FrameworkElement>())
                    if (Grid.GetColumn(control) == 1 && control is ComboBox or DockPanel) control.Width = 192;
                foreach (var actions in row.Below.Children.OfType<WrapPanel>())
                    foreach (var button in actions.Children.OfType<Button>())
                        button.Margin = new Thickness(0, 2, 7, 2);
            }
            var surface = GlassSettingRows.Card(collapsible: false);
            surface.Padding = new Thickness(16, 14, 16, 7);
            surface.Child = new StackPanel { Children = { header, rows } };
            AutomationProperties.SetName(surface, name);
            AutomationProperties.SetAutomationId(surface, "Neuro.Music.Panel." + key);
            board.Children.Add(surface);
        }
    }
}
