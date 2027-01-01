// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLCS;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// 更多 → 日志 of the classic interface: the last game run (how it ended, when, and its files)
/// and the launcher's own logs, each exportable as a redacted zip, in classic cards and list rows.
/// Reads through <see cref="LogExportServices.Backend"/>, the same back end as the workbench page.
/// </summary>
internal sealed class ClassicLogsPage : MyPageRight
{
    internal static string Title => LauncherText.Get("日志");
    internal const string Glyph = "M2,0 H10 L14,4 V16 H2 Z M3.5,1.5 V14.5 H12.5 V5.2 H8.8 V1.5 Z M5,7.4 H11 V8.7 H5 Z M5,10.4 H11 V11.7 H5 Z M5,4.4 H7.4 V5.7 H5 Z";
    private const string FolderGlyph = "M1,3 H6 L8,5 H15 V14 H1 Z";

    private readonly StackPanel _content = new() { Margin = new Thickness(25, 25, 25, 10) };
    private readonly Border _game = new(), _launcher = new();
    private CancellationTokenSource? _reading;
    private bool _exporting;

    internal ClassicLogsPage(Window owner)
    {
        // Keep the card containers alive while the log reader runs. The classic controller
        // animates these exact elements, even if the results arrive partway through entry.
        _content.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1");
        _game.Child = Secondary("正在读取游戏日志…", 13);
        _launcher.Child = Secondary("正在读取启动器日志…", 13);
        _content.Children.Add(Card(LauncherText.Get("上一次游戏运行"), _game));
        _content.Children.Add(Card(LauncherText.Get("PCLLF 启动器日志"), _launcher));
        var scroll = new MyScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Child = scroll;
        PanScroll = "PanLogsScroll";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, scroll);
        PageEntering += Reload;
        PageLeaving += () => _reading?.Cancel();
        owner.Closed += (_, _) => _reading?.Cancel();
    }

    internal async void Reload()
    {
        if (_exporting) return;
        _reading?.Cancel();
        var reading = _reading = new CancellationTokenSource();
        (GameRunInfo Game, LauncherLogInfo Launcher)? read = null;
        try
        {
            read = await Task.Run(() => {
                ILogExportBackend backend = LogExportServices.Backend;
                return (backend.ReadLastGameRun(), backend.ReadLauncherLogs());
            });
        }
        catch (Exception error) { Logger.Warn(error, "读取日志信息失败"); }
        if (reading.IsCancellationRequested || _exporting) return;
        if (read is not { } data)
        {
            _game.Child = Secondary("无法读取游戏日志。", 13);
            _launcher.Child = Secondary("无法读取启动器日志。", 13);
            return;
        }
        Present(data.Game, data.Launcher);
    }

    internal void Present(GameRunInfo game, LauncherLogInfo launcher)
    {
        _game.Child = GameCard(game);
        _launcher.Child = LauncherCard(launcher);
    }

    // ---------- The last game run ----------

    private FrameworkElement GameCard(GameRunInfo run)
    {
        (int tone, string title, string glyph, bool filled) = run.Outcome switch {
            GameRunOutcome.Normal => (4, "正常关闭", "M5.5,12.5 L10,17 L18.5,7.5", false),
            GameRunOutcome.Crashed => (6, "游戏崩溃", "M7.5,7.5 L16.5,16.5 M16.5,7.5 L7.5,16.5", false),
            GameRunOutcome.Abnormal => (2, "非正常关闭", "M12,5.5 V13.5 M12,17.5 V17.7", false),
            GameRunOutcome.Running => (5, "正在运行", "M9,6.5 L17.5,12 L9,17.5 Z", true),
            _ => (0, "暂无记录", "M7,12 H17", false)
        };
        string ink = Tone(tone);
        var body = new StackPanel();

        // The outcome: a tinted badge, the outcome in its colour, the instance, and the duration on the right.
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new WpfPath { Data = Geometry.Parse(glyph), Width = 24, Height = 24, StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Shape.StrokeProperty, ink);
        if (filled) icon.SetResourceReference(Shape.FillProperty, ink);
        var badge = Tinted(icon, ink);
        badge.Width = badge.Height = 44;
        head.Children.Add(badge);
        var heading = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold };
        heading.SetResourceReference(TextBlock.ForegroundProperty, ink);
        string identity = run.Outcome == GameRunOutcome.None ? "启动一次游戏后，这里会记录它的结局与日志。" :
            string.Join(" · ", new[] { run.InstanceName, run.GameVersion }.Where(part => part.Length > 0));
        var instance = Secondary(identity, 12.5);
        instance.Margin = new Thickness(0, 3, 0, 0);
        var titles = new StackPanel { Margin = new Thickness(14, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { heading, instance } };
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        if (Duration(run) is { } span)
        {
            var chip = Chip(span, Tone(tone));
            chip.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chip, 2);
            head.Children.Add(chip);
        }
        body.Children.Add(head);

        if (run.Outcome != GameRunOutcome.None)
        {
            body.Children.Add(new TextBlock { Text = run.Summary, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) });
            body.Children.Add(Timeline(run, ink));
        }
        if (run.Files.Count > 0) body.Children.Add(Files(run.Files));

        var export = Button(LauncherText.Get("导出游戏日志"), primary: true);
        export.IsEnabled = run.Outcome != GameRunOutcome.None && run.Files.Count > 0;
        var folder = Button(LauncherText.Get("打开日志文件夹"), primary: false);
        folder.IsEnabled = run.Outcome != GameRunOutcome.None;
        folder.Click += (_, _) => LogExportServices.Backend.OpenLogFolder(game: true);
        var actions = Actions(export, folder);
        export.Click += (_, _) => Export(game: true, export, actions);
        body.Children.Add(actions);
        return body;
    }

    private static string? Duration(GameRunInfo run)
    {
        if (run.StartedAt is not { } start) return null;
        TimeSpan span = (run.EndedAt ?? (run.Outcome == GameRunOutcome.Running ? DateTime.Now : start)) - start;
        if (span <= TimeSpan.Zero) return null;
        return span.TotalMinutes < 1 ? $"运行 {Math.Max(1, (int)span.TotalSeconds)} 秒" :
            span.TotalHours < 1 ? $"运行 {(int)span.TotalMinutes} 分钟" : $"运行 {(int)span.TotalHours} 小时 {span.Minutes} 分钟";
    }

    // 启动 ●──────● 结束   退出码 n
    private FrameworkElement Timeline(GameRunInfo run, string ink)
    {
        bool ended = run.Outcome != GameRunOutcome.Running;
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Stop("启动", run.StartedAt is { } start ? Stamp(start) : "未知", TextAlignment.Left));
        var line = new Grid { Height = 10, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var rule = new Rectangle { Height = 2, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Center, Opacity = ended ? .7 : .35 };
        rule.SetResourceReference(Shape.FillProperty, "ColorBrush3");
        line.Children.Add(rule);
        line.Children.Add(Dot(HorizontalAlignment.Left, null));
        if (ended) line.Children.Add(Dot(HorizontalAlignment.Right, ink));
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        var end = Stop(ended ? "结束" : "仍在运行", run.EndedAt is { } stop ? Stamp(stop) : ended ? "未记录" : "—", TextAlignment.Right);
        Grid.SetColumn(end, 2);
        grid.Children.Add(end);
        if (run.ExitCode is { } code)
        {
            var chip = Chip($"退出码 {code}", Tone(code == 0 ? 0 : 6));
            chip.Margin = new Thickness(12, 0, 0, 0);
            chip.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chip, 3);
            grid.Children.Add(chip);
        }
        return grid;

        FrameworkElement Stop(string label, string time, TextAlignment align)
        {
            var caption = Secondary(label, 11.5);
            caption.TextAlignment = align;
            return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
                caption, new TextBlock { Text = time, FontSize = 13, FontWeight = FontWeights.SemiBold, TextAlignment = align } } };
        }

        static Ellipse Dot(HorizontalAlignment align, string? color)
        {
            var dot = new Ellipse { Width = 9, Height = 9, HorizontalAlignment = align };
            dot.SetResourceReference(Shape.FillProperty, color ?? "ColorBrush3");
            return dot;
        }
    }

    // ---------- The launcher's logs ----------

    private FrameworkElement LauncherCard(LauncherLogInfo info)
    {
        var body = new StackPanel();
        var summary = new TextBlock { Text = info.Summary, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var hint = Secondary("反馈问题时请附上导出的压缩包。导出时会自动隐去登录令牌、密码与用户名等隐私信息。", 12.5);
        hint.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(summary);
        body.Children.Add(hint);
        if (info.Files.Count > 0) body.Children.Add(Files(info.Files));
        var export = Button(LauncherText.Get("导出启动器日志"), primary: true);
        export.IsEnabled = info.Files.Count > 0;
        var folder = Button(LauncherText.Get("打开日志文件夹"), primary: false);
        folder.Click += (_, _) => LogExportServices.Backend.OpenLogFolder(game: false);
        var actions = Actions(export, folder);
        export.Click += (_, _) => Export(game: false, export, actions);
        body.Children.Add(actions);
        return body;
    }

    // ---------- Shared pieces ----------

    private static MyCard Card(string title, UIElement body)
    {
        var card = new MyCard { Title = title, Margin = new Thickness(0, 0, 0, 15) };
        card.Children.Add(new Border { Margin = new Thickness(25, 40, 25, 20), Child = body });
        return card;
    }

    // Files as classic list rows; clicking one shows it in the file manager. Long lists fold after five.
    private FrameworkElement Files(IReadOnlyList<LogFileInfo> files)
    {
        var list = new StackPanel { Margin = new Thickness(-10, 12, -10, 0) };
        const int Folded = 5;
        foreach (LogFileInfo file in files.Take(Folded)) list.Children.Add(Row(file));
        if (files.Count > Folded)
        {
            var more = new MyListItem { Title = $"展开其余 {files.Count - Folded} 个文件", Logo = ModBase.Logo.IconButtonOpen, LogoScale = .8, Height = 36,
                Type = MyListItem.CheckType.Clickable, IsScaleAnimationEnabled = false };
            more.Click += (_, _) => {
                list.Children.Remove(more);
                foreach (LogFileInfo file in files.Skip(Folded)) list.Children.Add(Row(file));
            };
            list.Children.Add(more);
        }
        return list;

        MyListItem Row(LogFileInfo file)
        {
            var row = new MyListItem { Title = file.Name, Info = $"{file.Kind} · {Size(file.Size)} · {Stamp(file.Modified)}", Logo = Glyph, LogoScale = .8,
                Height = 42, Type = MyListItem.CheckType.Clickable, IsScaleAnimationEnabled = false, ToolTip = "在文件夹中显示：" + file.FullPath };
            row.Click += (_, _) => Reveal(file.FullPath);
            return row;
        }
    }

    private static MyButton Button(string text, bool primary) => new() {
        Text = text, MinWidth = 140, Height = 35, Padding = new Thickness(13, 0, 13, 0), Margin = new Thickness(0, 0, 16, 0),
        ColorType = primary ? MyButton.ColorState.Highlight : MyButton.ColorState.Normal
    };

    private static WrapPanel Actions(params MyButton[] buttons)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (MyButton button in buttons) panel.Children.Add(button);
        return panel;
    }

    private static TextBlock Secondary(string text, double size)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTextSecondary");
        return block;
    }

    private static Grid Chip(string text, string ink)
    {
        var caption = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(8, 2, 8, 3) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return Tinted(caption, ink);
    }

    private static Grid Tinted(FrameworkElement content, string ink)
    {
        var tint = new Border { CornerRadius = new CornerRadius(6), Opacity = .13, IsHitTestVisible = false };
        tint.SetResourceReference(Border.BackgroundProperty, ink);
        return new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { tint, content } };
    }

    private static string Tone(int kind) => kind switch {
        2 => "ColorBrushWarningText", 4 => "ColorBrushSuccessText", 5 => "ColorBrush3",
        6 => "ColorBrushDangerText", _ => "ColorBrushTextSecondary"
    };

    private static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} B" :
        bytes < 1024 * 1024 ? $"{bytes / 1024d:0.#} KB" :
        bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024:0.#} MB" : $"{bytes / 1024d / 1024 / 1024:0.##} GB";

    private static string Stamp(DateTime time) =>
        time.Date == DateTime.Today ? $"今天 {time:HH:mm}" :
        time.Date == DateTime.Today.AddDays(-1) ? $"昨天 {time:HH:mm}" :
        time.Year == DateTime.Now.Year ? $"{time:M月d日 HH:mm}" : $"{time:yyyy年M月d日 HH:mm}";

    private static void Reveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) { Logger.Warn(error, "无法在文件夹中显示日志文件"); }
    }

    // ---------- Export ----------

    private async void Export(bool game, MyButton button, WrapPanel actions)
    {
        if (_exporting) return;
        ILogExportBackend backend = LogExportServices.Backend;
        string? path;
        try
        {
            path = MeloongCore.Wpf.Dialogs.SaveFile(game ? "导出游戏日志" : "导出启动器日志", backend.SuggestFileName(game),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), new[] { ("zip", "压缩包") });
        }
        catch (Exception error) { Logger.Warn(error, "无法打开保存对话框"); return; }
        if (path is null) return;

        _exporting = true;
        string label = button.Text;
        button.IsEnabled = false;
        button.Text = LauncherText.Get("正在导出…");
        foreach (var old in actions.Children.OfType<MyButton>().Where(item => Equals(item.Tag, "reveal")).ToList()) actions.Children.Remove(old);
        LogExportResult result;
        try { result = await (game ? backend.ExportLastGameLogsAsync(path, CancellationToken.None) : backend.ExportLauncherLogsAsync(path, CancellationToken.None)); }
        catch (Exception error)
        {
            Logger.Warn(error, "导出日志失败");
            result = new LogExportResult(false, "导出失败，请查看启动器日志了解原因。", null);
        }
        finally
        {
            _exporting = false;
            button.Text = label;
            button.IsEnabled = true;
        }
        ModMain.Hint(result.Message, result.Success ? ModMain.HintType.Green : ModMain.HintType.Red);
        if (result.Success && result.FilePath is { } file && File.Exists(file))
        {
            var reveal = Button(LauncherText.Get("在文件夹中显示"), primary: false);
            reveal.Tag = "reveal";
            reveal.Click += (_, _) => Reveal(file);
            actions.Children.Add(reveal);
        }
    }
}
