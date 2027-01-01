// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCL;

namespace PCLLF.Modern;

public sealed partial class GameLogWindow
{
    private readonly List<LaunchLogLine> all = [];
    private readonly AvaloniaList<LaunchLogLine> visible = [];
    private readonly Dictionary<LaunchLogKind, (Button Button, TextBlock Count)> chips = [];
    private readonly Dictionary<LaunchLogTone, SolidColorBrush> palette = [];
    private readonly int[] counts = new int[LaunchLogDisplay.Kinds.Length];
    private int characters;
    private LaunchLogKind filter = LaunchLogKind.All, continuation = LaunchLogKind.Info;
    private ScrollViewer? scroll;
    private bool tail = true, followPosted;
    internal int RetainedCount => all.Count;

    private void ConfigureOutput()
    {
        Output.ItemsSource = visible;
        Output.Loaded += (_, _) =>
        {
            if (scroll != null) return;
            scroll = Output.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (scroll == null) return;
            scroll.ScrollChanged += (_, e) =>
            {
                // Growth at the bottom changes the extent before the offset.
                // Only movement away from the tail pauses following.
                if (scroll.ScrollBarMaximum.Y - scroll.Offset.Y < 2) tail = true;
                else if (e.OffsetDelta.Y < -.1 && Math.Abs(e.ExtentDelta.Y) < .1) tail = false;
            };
            FollowTail();
        };
        SetPalette();
        ActualThemeVariantChanged += (_, _) => SetPalette();
        KindChip(LaunchLogKind.All, "全部", null);
        foreach (var kind in LaunchLogDisplay.Kinds)
            KindChip(kind, LaunchLogDisplay.KindName(kind), kind switch {
                LaunchLogKind.Warn => LaunchLogTone.LevelWarn,
                LaunchLogKind.Error => LaunchLogTone.LevelError,
                LaunchLogKind.Launcher => LaunchLogTone.Launcher,
                LaunchLogKind.Debug => LaunchLogTone.LevelDebug,
                _ => LaunchLogTone.LevelInfo
            });
        UpdateCounts();
        Wrap.IsChecked = model.Data.LaunchLogWrap;
        Follow.IsChecked = model.Data.LaunchLogAutoScroll;
        ToolTip.SetTip(Follow, Tr("跟随最新日志，上翻时暂停，回到底部后恢复"));
        ToolTip.SetTip(Wrap, Tr("长行在窗口宽度处换行，续行与正文对齐"));
        SetWrap();
        Wrap.IsCheckedChanged += (_, _) =>
        {
            model.Data.LaunchLogWrap = Wrap.IsChecked == true;
            model.Save();
            SetWrap();
        };
        Follow.IsCheckedChanged += (_, _) =>
        {
            model.Data.LaunchLogAutoScroll = Follow.IsChecked == true;
            model.Save();
            if (Follow.IsChecked == true) { tail = true; FollowTail(); }
        };
    }

    private void SetPalette()
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        void Set(LaunchLogTone tone, string night, string day)
        {
            var color = Color.Parse(dark ? night : day);
            if (palette.TryGetValue(tone, out var existing)) existing.Color = color;
            else palette[tone] = new SolidColorBrush(color);
        }
        Set(LaunchLogTone.Text, "#F4F4F4", "#242424");
        Set(LaunchLogTone.Muted, "#D6D6D6", "#444B55");
        Set(LaunchLogTone.Time, "#D9D6D6D6", "#D9444B55");
        Set(LaunchLogTone.Thread, "#7DB8D8", "#1F7699");
        Set(LaunchLogTone.Source, "#B9A2F0", "#774BC9");
        Set(LaunchLogTone.LevelInfo, "#6FCF8A", "#1C8A4C");
        Set(LaunchLogTone.LevelWarn, "#F2C36B", "#B46F12");
        Set(LaunchLogTone.LevelError, "#FF7B72", "#D1383D");
        Set(LaunchLogTone.Warn, "#F0D29A", "#955E12");
        Set(LaunchLogTone.Error, "#FF9C95", "#BC2F35");
        Set(LaunchLogTone.Stack, "#E08F89", "#A84540");
        Set(LaunchLogTone.Launcher, "#A6CAFF", "#285FAD");
        palette[LaunchLogTone.LevelDebug] = palette[LaunchLogTone.Debug] = palette[LaunchLogTone.Muted];
        palette[LaunchLogTone.Notice] = palette[LaunchLogTone.Launcher];
    }

    private void KindChip(LaunchLogKind kind, string name, LaunchLogTone? tone)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (tone.HasValue) strip.Children.Add(new Border { Width = 7, Height = 7,
            CornerRadius = new(4), Background = palette[tone.Value], VerticalAlignment = VerticalAlignment.Center });
        var count = new TextBlock { FontSize = 11, Opacity = .82, VerticalAlignment = VerticalAlignment.Center };
        strip.Children.Add(new TextBlock { Text = Tr(name), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        if (tone.HasValue) strip.Children.Add(count);
        var button = new Button { Content = strip, Classes = { "logChip" } };
        AutomationProperties.SetAutomationId(button, "GameLog.Filter." + kind);
        AutomationProperties.SetName(button, Tr(name));
        button.Click += (_, _) =>
        {
            filter = LaunchLogDisplay.Toggle(filter, kind);
            visible.Clear();
            visible.AddRange(all.Where(Shown));
            tail = true;
            UpdateCounts();
            FollowTail();
        };
        chips.Add(kind, (button, count));
        Filters.Children.Add(button);
    }

    private bool Shown(LaunchLogLine line) => (filter & line.Kind) != 0;

    private void UpdateCounts()
    {
        foreach (var (kind, item) in chips)
        {
            item.Button.Classes.Set("chosen", filter == LaunchLogKind.All ? kind == filter : (filter & kind) != 0);
            if (kind != LaunchLogKind.All) item.Count.Text = counts[LaunchLogDisplay.KindIndex(kind)].ToString();
        }
    }

    private void SetWrap()
    {
        bool wrap = Wrap.IsChecked == true;
        ScrollViewer.SetHorizontalScrollBarVisibility(Output, wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        Output.ItemTemplate = new FuncDataTemplate<LaunchLogLine>((line, _) => line == null ? null : Line(line, wrap));
        FollowTail();
    }

    private Control Line(LaunchLogLine line, bool wrap)
    {
        SelectableTextBlock Part(int start, int end)
        {
            var text = new SelectableTextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, Microsoft YaHei UI"),
                FontSize = 13, LineHeight = 19, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                Foreground = palette[LaunchLogTone.Text]
            };
            int cursor = start;
            foreach (var span in line.Spans)
            {
                int a = Math.Max(start, span.Start), b = Math.Min(end, span.Start + span.Length);
                if (b <= a) continue;
                if (a > cursor) text.Inlines!.Add(new Run(line.Text[cursor..a]));
                text.Inlines!.Add(new Run(line.Text[a..b])
                {
                    Foreground = palette[span.Tone],
                    FontWeight = span.Tone is LaunchLogTone.LevelInfo or LaunchLogTone.LevelWarn or LaunchLogTone.LevelError
                        or LaunchLogTone.Notice ? FontWeight.SemiBold : FontWeight.Normal
                });
                cursor = b;
            }
            if (cursor < end) text.Inlines!.Add(new Run(line.Text[cursor..end]));
            return text;
        }
        if (!wrap || line.PrefixLength <= 0 || line.PrefixLength > 60 || line.PrefixLength >= line.Text.Length)
            return Part(0, line.Text.Length);
        var grid = new Grid { ColumnDefinitions = new("Auto,*") };
        var message = Part(line.PrefixLength, line.Text.Length);
        Grid.SetColumn(message, 1);
        grid.Children.AddRange([Part(0, line.PrefixLength), message]);
        return grid;
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (released || loading || WindowState == WindowState.Minimized || log == null) return;
        UpdateState();
        if (!log.HasOutput)
        {
            if (!model.Running) timer.Stop();
            return;
        }
        loading = true;
        var batch = log;
        try
        {
            var last = continuation;
            var parsed = await Task.Run(() => LaunchLogParser.ParseBatch(batch.ReadBatch(), ref last));
            if (released) return;
            continuation = last;
            foreach (var line in parsed)
            {
                all.Add(line);
                characters += line.Text.Length + 1;
                counts[LaunchLogDisplay.KindIndex(line.Kind)]++;
            }
            if (filter == LaunchLogKind.All) visible.AddRange(parsed);
            else visible.AddRange(parsed.Where(Shown));
            if (all.Count > LaunchLogDisplay.LineLimit || characters > LaunchLogDisplay.DisplayLimit)
            {
                int removed = 0, filtered = 0;
                while (removed < all.Count - 1 && (all.Count - removed > LaunchLogDisplay.LineLimit * 2 / 3 ||
                       characters > LaunchLogDisplay.DisplayLimit * 2 / 3))
                {
                    var old = all[removed++];
                    characters -= old.Text.Length + 1;
                    counts[LaunchLogDisplay.KindIndex(old.Kind)]--;
                    if (Shown(old)) filtered++;
                }
                all.RemoveRange(0, removed);
                if (filtered > 0) visible.RemoveRange(0, filtered);
            }
            UpdateCounts();
            FollowTail();
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Launch log refresh: {0}", error.GetType().Name);
        }
        finally { loading = false; }
    }

    private void FollowTail()
    {
        if (followPosted || !tail || Follow.IsChecked != true || visible.Count == 0) return;
        followPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            followPosted = false;
            if (released || !tail || Follow.IsChecked != true || visible.Count == 0 ||
                Output.SelectedItems?.Count > 0 || Output.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Any(t => t.SelectionStart != t.SelectionEnd)) return;
            Output.ScrollIntoView(visible.Count - 1);
        }, DispatcherPriority.Loaded);
    }

    private async Task Copy(bool selected)
    {
        if (Clipboard == null || released) return;
        try
        {
            var chosen = selected ? Output.SelectedItems?.OfType<LaunchLogLine>().ToHashSet() : null;
            var copy = chosen is { Count: > 0 } ? all.Where(chosen.Contains) : all;
            var value = string.Join(Environment.NewLine, copy.Select(line => line.Text));
            if (value.Length == 0) return;
            await Clipboard.SetTextAsync(value);
            Label(CopyButton, "已复制");
        }
        catch (Exception) { Label(CopyButton, "复制失败"); }
        await Task.Delay(1200);
        if (!released) Label(CopyButton, "复制");
    }
}
