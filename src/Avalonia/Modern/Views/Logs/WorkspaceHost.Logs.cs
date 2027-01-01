// SPDX-License-Identifier: MPL-2.0
// Adapted from modern/Main/Glass/GlassLogsPage.cs.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Platform;
using Path = System.IO.Path;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private bool exportingLogs;
    private static readonly Color LogGreen = Color.FromRgb(63, 185, 80), LogRed = Color.FromRgb(240, 82, 79),
        LogAmber = Color.FromRgb(227, 163, 59), LogBlue = Color.FromRgb(76, 155, 240);

    private static SolidColorBrush Tint(Color c, byte alpha) => new(Color.FromArgb(alpha, c.R, c.G, c.B));

    internal static StackPanel Lines(double spacing, params Control[] controls)
    {
        var stack = Stack(controls);
        stack.Spacing = spacing;
        return stack;
    }

    private void InformationRise(Control control, int delay)
    {
        if (!Data.Motion || Data.VisualMode == 2) return;
        var pose = new Pose(control);
        var token = Token;
        pose.Apply(0, 14);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        DispatcherTimer.Run(() =>
        {
            double ms = clock.Elapsed.TotalMilliseconds - delay;
            if (token.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 || TopLevel.GetTopLevel(control) is not { IsVisible: true })
            {
                pose.Apply(1, 0);
                return false;
            }
            if (ms < 0) return true;
            double Ease(double span) => 1 - Math.Pow(1 - Math.Min(ms / span, 1), 3);
            pose.Apply(Ease(260), 14 * (1 - Ease(340)));
            return ms < 340;
        }, TimeSpan.FromMilliseconds(16));
    }

    internal void LogsPage()
    {
        var stack = body;
        stack.Margin = new Thickness(0, 10);
        stack.Spacing = 16;
        var token = Token;
        stack.Children.Add(Card(LogBusy("正在读取日志…")));
        _ = Guard(async () =>
        {
            var service = vm.Diagnostics;
            if (service == null)
            {
                stack.Children.Clear();
                stack.Children.Add(Card(Note("无法读取日志信息。")));
                return;
            }
            GameRunInfo game;
            LauncherLogInfo launcher;
            try { (game, launcher) = await Task.Run(() => (service.ReadLastGameRun(), service.ReadLauncherLogs()), token); }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                stack.Children.Clear();
                stack.Children.Add(Card(Pair(Note("无法读取日志信息。"), Btn("重试", Refresh))));
                return;
            }
            if (token.IsCancellationRequested) return;
            stack.Children.Clear();
            void AddLogCard(StackPanel content, bool isGame, bool enabled, bool canOpen)
            {
                var status = new ContentControl { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var caption = isGame ? "导出游戏日志" : "导出启动器日志";
                Button export = null!;
                export = AsyncBtn(caption, async () =>
                {
                    if (exportingLogs) return;
                    exportingLogs = true;
                    try
                    {
                        var path = await SaveZip(caption, service.SuggestFileName(isGame));
                        if (path == null || token.IsCancellationRequested) return;
                        export.Content = LauncherText.Get("正在导出…");
                        status.Content = LogBusy("正在收集并打包日志…");
                        status.Margin = new Thickness(0, 12, 0, 0);
                        LogExportResult result;
                        try
                        {
                            result = await (isGame ? service.ExportLastGameLogsAsync(path, default)
                                : service.ExportLauncherLogsAsync(path, default));
                        }
                        catch (Exception) { result = new(false, "导出失败，请检查保存目录和文件权限。", null); }
                        if (token.IsCancellationRequested) { vm.Notify(result.Message); return; }
                        var bar = ExportStatus(result);
                        status.Content = bar;
                        InformationRise(bar, 0);
                    }
                    finally { exportingLogs = false; export.Content = LauncherText.Get(caption); }
                });
                export.Classes.Add("emphasis");
                export.IsEnabled = enabled;
                var folder = Btn("打开日志文件夹", () =>
                {
                    if (service.GetLogFolder(isGame) is { } directory) vm.Services.Files.OpenFolder(directory);
                    else vm.Notify("没有找到日志文件夹。");
                });
                folder.IsEnabled = canOpen;
                folder.MinWidth = export.MinWidth = 104;
                export.Margin = new Thickness(0, 0, 8, 0);
                content.Children.Add(new WrapPanel { Margin = new Thickness(0, 18, 0, 0), Children = { export, folder } });
                content.Children.Add(status);
                var card = new GlassPanel { Padding = new Thickness(20), CornerRadius = new(14), Child = content };
                stack.Children.Add(card);
                InformationRise(card, isGame ? 0 : 70);
            }

            var recorded = game.Outcome != GameRunOutcome.None;
            var (tone, title, glyph) = game.Outcome switch
            {
                GameRunOutcome.Normal => (LogGreen, "正常关闭", "M6.5,12.5 L10.5,16.5 L17.5,8.5"),
                GameRunOutcome.Crashed => (LogRed, "游戏崩溃", "M8,8 L16,16 M16,8 L8,16"),
                GameRunOutcome.Abnormal => (LogAmber, "非正常关闭", "M12,6.5 V13.5 M12,17.2 V17.4"),
                GameRunOutcome.Running => (LogBlue, "正在运行", "M9.5,7.5 L17,12 L9.5,16.5 Z"),
                _ => (Color.FromRgb(140, 140, 140), "暂无记录", "M7.5,12 H16.5")
            };
            var identity = recorded ? string.Join(" · ", new[] { game.InstanceName, game.GameVersion }.Where(s => s.Length > 0))
                : "启动一次游戏后，这里会记录它的结局与日志。";
            var head = Leading(OutcomeDisc(tone, glyph, game.Outcome == GameRunOutcome.Running),
                Lines(1, Hint("上一次游戏运行"), Text(title, 20, true), Note(identity)), 16);
            var gameCard = Lines(0);
            if (game.StartedAt is { } start &&
                (game.EndedAt ?? (game.Outcome == GameRunOutcome.Running ? DateTime.Now : start)) - start is var duration && duration > TimeSpan.Zero)
            {
                string time = duration.TotalMinutes < 1 ? $"{Math.Max(1, (int)duration.TotalSeconds)} 秒" :
                    duration.TotalHours < 1 ? $"{(int)duration.TotalMinutes} 分钟" : $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分钟";
                var chip = LogChip(time, tone);
                chip.VerticalAlignment = VerticalAlignment.Top;
                var heading = Pair(head, chip);
                heading.ColumnSpacing = 12;
                gameCard.Children.Add(heading);
            }
            else gameCard.Children.Add(head);
            if (recorded)
            {
                var message = Text(game.Summary, 13);
                message.Margin = new Thickness(0, 16, 0, 0);
                gameCard.Children.Add(message);
                gameCard.Children.Add(LogTimeline(game, tone));
            }
            if (game.Files.Count > 0) gameCard.Children.Add(LogFiles(game.Files));
            AddLogCard(gameCard, true, recorded && game.Files.Count > 0, recorded);

            var icon = Glyph("M7,3 H14 L19,8 V21 H7 Z M14,3 V8 H19 M10,12 H16 M10,15.5 H16 M10,19 H13.5");
            icon.Width = icon.Height = 24;
            icon.Stretch = Stretch.None;
            icon.Margin = default;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = Surface(icon, "Field", 12);
            tile.Width = tile.Height = 44;
            var note = Hint("反馈问题时请附上导出的压缩包。导出时会自动隐去登录令牌、密码与用户名等隐私信息。");
            note.Margin = new Thickness(0, 14, 0, 0);
            var appCard = Lines(0, Leading(tile, Lines(3, Text("PCLLF 启动器日志", 16, true), Note(launcher.Summary)), 14), note);
            if (launcher.Files.Count > 0) appCard.Children.Add(LogFiles(launcher.Files));
            AddLogCard(appCard, false, launcher.Files.Count > 0, true);
        });
    }

    internal async Task<string?> SaveZip(string title, string name)
    {
        var file = await TopLevel.GetTopLevel(deck)!.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = LauncherText.Get(title), SuggestedFileName = name, DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("ZIP 压缩文件") { Patterns = ["*.zip"] }]
        });
        if (file == null) return null;
        return file.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
    }

    internal static TextBlock Note(string value)
    {
        var note = Hint(value);
        note.FontSize = 12.5;
        return note;
    }

    private static string Stamp(DateTime time) =>
        time.Date == DateTime.Today ? $"今天 {time:HH:mm}" : time.Date == DateTime.Today.AddDays(-1) ? $"昨天 {time:HH:mm}" :
        time.Year == DateTime.Now.Year ? $"{time:M月d日 HH:mm}" : $"{time:yyyy年M月d日 HH:mm}";

    private static Border LogChip(string name, Color? tone)
    {
        var label = Hint(name);
        label.FontSize = 11.5;
        var chip = Surface(label, "Picked", 8);
        chip.Padding = new Thickness(8, 2.5, 8, 3);
        chip.VerticalAlignment = VerticalAlignment.Center;
        if (tone is { } color)
        {
            label.Classes.Clear();
            chip.Background = Tint(color, 38);
            chip.BorderBrush = Tint(color, 90);
            label.Foreground = new SolidColorBrush(color);
            label.FontWeight = FontWeight.SemiBold;
        }
        return chip;
    }

    private Control LogBusy(string text)
    {
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        dot.Bind(Shape.FillProperty, new DynamicResourceExtension("Ink"));
        Breathe(dot, .6, scaleHalo: false);
        var busy = Row(dot, Note(text));
        busy.Spacing = 10;
        return busy;
    }

    private void Breathe(Control halo, double seconds, bool scaleHalo = true)
    {
        if (!Data.Motion || Data.VisualMode == 2) return;
        var token = Token;
        var scale = new ScaleTransform();
        if (scaleHalo) halo.RenderTransform = scale;
        var clock = new System.Diagnostics.Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        Window? window = null;
        void Activity(object? sender, EventArgs e)
        {
            if (!token.IsCancellationRequested && Data.Motion && Data.VisualMode != 2 && window is { IsActive: true })
            {
                clock.Start();
                timer.Start();
                return;
            }
            timer.Stop();
            clock.Reset();
            halo.Opacity = 1;
            scale.ScaleX = scale.ScaleY = 1;
        }
        timer.Tick += (_, _) =>
        {
            if (token.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 || window is not { IsActive: true })
            {
                Activity(null, EventArgs.Empty);
                return;
            }
            if (!halo.IsEffectivelyVisible) return;
            double phase = 1 - Math.Abs(clock.Elapsed.TotalSeconds / seconds % 2 - 1);
            halo.Opacity = 1 - (scaleHalo ? .65 : .8) * phase;
            if (scaleHalo) scale.ScaleX = scale.ScaleY = 1 + .11 * (1 - Math.Cos(Math.PI * phase));
        };
        halo.AttachedToVisualTree += (_, _) =>
        {
            window = TopLevel.GetTopLevel(halo) as Window;
            if (window == null) return;
            window.Activated += Activity;
            window.Deactivated += Activity;
            Activity(null, EventArgs.Empty);
        };
        halo.DetachedFromVisualTree += (_, _) =>
        {
            if (window == null) return;
            window.Activated -= Activity;
            window.Deactivated -= Activity;
            window = null;
            Activity(null, EventArgs.Empty);
        };
    }

    private Grid OutcomeDisc(Color tone, string glyph, bool running)
    {
        var halo = new Ellipse { Width = 58, Height = 58, Fill = Tint(tone, 46) };
        byte Light(byte c) => (byte)(c + (255 - c) * .18);
        var light = Color.FromRgb(Light(tone.R), Light(tone.G), Light(tone.B));
        var disc = new Ellipse { Width = 44, Height = 44, Fill = new LinearGradientBrush {
            StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
            GradientStops = [new(light, 0), new(tone, 1)] } };
        var icon = Glyph(glyph);
        icon.Width = icon.Height = 24;
        icon.Margin = default;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Stroke = Brushes.White;
        icon.StrokeThickness = 2.4;
        icon.Stretch = Stretch.None;
        if (running) { icon.Fill = Brushes.White; Breathe(halo, 1.4); }
        return new Grid { Width = 58, Height = 58, VerticalAlignment = VerticalAlignment.Center, Children = { halo, disc, icon } };
    }

    private static Grid LogTimeline(GameRunInfo run, Color color)
    {
        var ended = run.Outcome != GameRunOutcome.Running;
        var line = new Grid { Height = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0) };
        line.Children.Add(new Border { Height = 2, VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = [new(Tint(color, 150).Color, 0), new(Tint(color, ended ? (byte)150 : (byte)20).Color, 1)] } });
        Ellipse Dot(HorizontalAlignment side) => new() { Width = 10, Height = 10, Fill = new SolidColorBrush(color),
            Stroke = Tint(Colors.White, 90), StrokeThickness = 1.5, HorizontalAlignment = side };
        line.Children.Add(Dot(HorizontalAlignment.Left));
        if (ended) line.Children.Add(Dot(HorizontalAlignment.Right));
        static StackPanel Stop(string label, string time)
        {
            var caption = Hint(label);
            caption.FontSize = 11;
            return Lines(0, caption, Text(time, 13, true));
        }
        var end = Stop(ended ? "结束" : "仍在运行", run.EndedAt is { } stop ? Stamp(stop) : ended ? "未记录" : "—");
        foreach (var label in end.Children.OfType<TextBlock>()) label.TextAlignment = TextAlignment.Right;
        var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), Margin = new Thickness(0, 16, 0, 0) };
        grid.Children.Add(Stop("启动", run.StartedAt is { } start ? Stamp(start) : "未知"));
        Grid.SetColumn(line, 1);
        Grid.SetColumn(end, 2);
        grid.Children.Add(line);
        grid.Children.Add(end);
        if (run.ExitCode is { } code)
        {
            var exit = LogChip($"退出码 {code}", code == 0 ? null : color);
            exit.Margin = new Thickness(14, 0, 0, 0);
            Grid.SetColumn(exit, 3);
            grid.Children.Add(exit);
        }
        return grid;
    }

    private Border LogFiles(IReadOnlyList<LogFileInfo> files)
    {
        var rows = Lines(0);
        var frame = Surface(rows, "Field", 10);
        frame.Padding = new Thickness(4);
        frame.Margin = new Thickness(0, 16, 0, 0);
        Control Item(LogFileInfo file)
        {
            var row = new Grid { ColumnDefinitions = new("96,*,Auto"), RowDefinitions = new("Auto,Auto"),
                Margin = new Thickness(8, 6, 10, 6) };
            ToolTip.SetTip(row, file.FullPath);
            var kind = LogChip(file.Kind, file.Kind.Contains("崩溃") || file.Kind.Contains("错误") ? LogRed :
                file.Kind.Contains("脚本") ? LogAmber : file.Kind.Contains("本次") ? LogBlue : null);
            kind.HorizontalAlignment = HorizontalAlignment.Left;
            var name = SingleLine(file.Name, 13);
            name.Margin = new Thickness(6, 0, 12, 0);
            long n = file.Size;
            var size = n < 1024 ? $"{n} B" : n < 1048576 ? $"{n / 1024d:0.#} KB" :
                n < 1073741824 ? $"{n / 1048576d:0.#} MB" : $"{n / 1073741824d:0.##} GB";
            var meta = Hint($"{size} · {Stamp(file.Modified)}");
            meta.TextWrapping = TextWrapping.NoWrap;
            Grid.SetColumn(name, 1);
            Grid.SetColumn(meta, 2);
            row.Children.AddRange([kind, name, meta]);
            // On narrow layouts the date and size can consume the entire filename
            // column. Wrap that metadata as a unit, preserving the normal 96 DIP lane.
            double required = 0;
            row.SizeChanged += (_, e) =>
            {
                if (e.PreviousSize.Width == e.NewSize.Width) return;
                if (required == 0)
                {
                    meta.Measure(Size.Infinity);
                    name.Measure(Size.Infinity);
                    const double lane = 96;
                    required = lane + meta.DesiredSize.Width + Math.Min(lane + name.Margin.Left + name.Margin.Right, name.DesiredSize.Width);
                }
                bool wrap = e.NewSize.Width < required;
                if (wrap == (Grid.GetRow(meta) == 1)) return;
                Grid.SetColumn(meta, wrap ? 1 : 2);
                Grid.SetRow(meta, wrap ? 1 : 0);
                Grid.SetColumnSpan(meta, wrap ? 2 : 1);
                meta.Margin = wrap ? new Thickness(6, 2, 0, 0) : default;
            };
            return row;
        }
        foreach (var file in files.Take(5)) rows.Children.Add(Item(file));
        if (files.Count > 5)
        {
            Button more = null!;
            more = Btn($"展开其余 {files.Count - 5} 个文件", () =>
            {
                rows.Children.Remove(more);
                for (int i = 5; i < files.Count; i++)
                {
                    var item = Item(files[i]);
                    rows.Children.Add(item);
                    if (i - 5 < 16) InformationRise(item, (i - 5) * 25);
                }
            });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Margin = new Thickness(8, 4, 0, 4);
            rows.Children.Add(more);
        }
        return frame;
    }

    private Control ExportStatus(LogExportResult result)
    {
        var color = result.Success ? LogGreen : LogRed;
        var mark = Glyph(result.Success ? "M3,8.5 L6.5,12 L13,4.5" : "M4,4 L12,12 M12,4 L4,12");
        mark.Stroke = new SolidColorBrush(color);
        mark.Width = mark.Height = 16;
        mark.Stretch = Stretch.None;
        mark.Margin = default;
        Control message = Leading(mark, Text(result.Message, 13), 10);
        if (result.Success && result.FilePath is { } path && File.Exists(path))
            message = Pair(message, AsyncBtn("在文件夹中显示", () => vm.Services.Files.RevealFileAsync(path)));
        return new Border { CornerRadius = new(10), BorderThickness = new(1), Padding = new Thickness(12, 8, 8, 8),
            Background = Tint(color, 30), BorderBrush = Tint(color, 80), Child = message };
    }
}
