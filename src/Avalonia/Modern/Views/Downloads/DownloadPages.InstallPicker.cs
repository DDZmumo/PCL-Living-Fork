// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.InstancePages;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    private sealed record InstallChoice(string Id, string Title, string Subtitle, string Image, Action Select,
        ComponentFile? Download = null);

    // A component owns its lookup. Clearing it, changing Minecraft or leaving
    // the form cancels the read and retires its success, error and retry handlers.
    private sealed class InstallPicker
    {
        private readonly DownloadPages host;
        private readonly string title;
        private readonly CancellationToken lifetime;
        private readonly StackPanel content = Stack();
        private readonly TextBlock value = SingleLine("", 12.5);
        private readonly Button header, clear, restore;
        private readonly Border badge;
        private readonly StackPanel state;
        private readonly Grid comparison;
        private readonly TextBlock previous = SingleLine("", 12.5), replacement = SingleLine("", 12.5);
        private readonly Image oldImage, newImage;
        private readonly Control check, locked;
        private readonly Motion expansion;
        private readonly Action load;
        private readonly bool compact;
        private string? selected;
        private CancellationTokenSource? request;
        private Action? renderChoices;

        public GlassPanel View { get; }
        public bool Open { get; private set; }
        public bool Loading => request != null;

        public InstallPicker(DownloadPages host, string title, Action load, Action? remove, Action? reset, CancellationToken lifetime,
            bool compact = false, bool modifying = false)
        {
            this.host = host;
            this.title = title;
            this.load = load;
            this.lifetime = lifetime;
            this.compact = compact;
            check = Glyph("M3,12 L9,18 21,5");
            locked = Glyph("M6,10 V7 A6,6 0 0 1 18,7 V10 M4,10 H20 V22 H4 Z");
            foreach (var glyph in new[] { check, locked })
            {
                glyph.Width = glyph.Height = 12;
                glyph.Margin = default;
            }
            value.MaxWidth = 240;
            state = Row(check, locked, value);
            string icon = ComponentIcon(title);
            oldImage = new Image { Source = Asset(icon), Width = 18, Height = 18 };
            newImage = new Image { Source = Asset(icon), Width = 18, Height = 18 };
            comparison = new Grid { ColumnDefinitions = new("*,Auto,*"), ColumnSpacing = 6, IsVisible = false };
            var oldSide = Leading(oldImage, previous, 6);
            var nextSide = Leading(newImage, replacement, 6);
            var direction = Hint("→");
            Grid.SetColumn(direction, 1);
            Grid.SetColumn(nextSide, 2);
            comparison.Children.AddRange([oldSide, direction, nextSide]);
            badge = Surface(new Grid { Children = { state, comparison } }, "Picked", modifying ? 11 : 12, false);
            badge.Padding = new Thickness(10, modifying ? 3 : 4);
            badge.VerticalAlignment = VerticalAlignment.Center;
            var arrow = Glyph("M7,4 L15,12 7,20");
            arrow.Width = arrow.Height = 10;
            arrow.Margin = default;
            var rotate = new RotateTransform();
            arrow.RenderTransform = rotate;
            var circle = Surface(arrow, "Picked", 13, false);
            circle.Width = circle.Height = 26;
            content.Margin = modifying ? new Thickness(0, 8, 0, 0) : new Thickness(10, 0, 10, 10);
            content.IsVisible = false;
            expansion = new Motion(arrow, 0, .25, .96, amount => rotate.Angle = 90 * Motion.Unit(amount));
            clear = host.Symbol("M5,5 L19,19 M19,5 L5,19", "取消选择 " + title, () => remove?.Invoke());
            restore = host.Symbol(ReloadIcon, "恢复原有 " + title + " 版本", () => reset?.Invoke());
            restore.Width = restore.Height = clear.Width = clear.Height = 26;
            header = host.Btn(title, () =>
            {
                if (Open) { Dismiss(); return; }
                if (content.Children.Count == 0) load();
                else { renderChoices?.Invoke(); Expand(); }
            });
            header.Classes.Clear();
            header.Classes.Add("row");
            header.Height = modifying ? 36 : 48;
            header.Padding = modifying ? new Thickness(0, 4) : new Thickness(10, 0);
            header.Content = Pair(SingleLine(title, 15, true), Row(badge, circle));
            AutomationProperties.SetName(header, "选择 " + title + " 版本");
            AutomationProperties.SetAutomationId(header, "Install.Choose." + title);
            AutomationProperties.SetAutomationId(clear, "Install.Remove." + title);
            var actions = Row(restore, clear);
            var row = Pair(header, actions);
            row.ColumnSpacing = 0;
            row.SizeChanged += (_, e) =>
            {
                value.MaxWidth = Math.Clamp(e.NewSize.Width - 236, 62, 260);
                comparison.Width = Math.Clamp(e.NewSize.Width - 209, 98, 260);
            };
            var panel = Stack(row, content);
            panel.Spacing = 0;
            View = new GlassPanel { Child = panel, CornerRadius = new(modifying ? 14 : 12),
                Padding = modifying ? new Thickness(18, 10) : compact ? new Thickness(8, 8) : new Thickness(8, 5) };
        }

        public void Update(string? id, string text, bool enabled, bool canClear, bool canRestore, string? before = null)
        {
            selected = id;
            value.Text = text = LauncherText.Get(text);
            state.IsVisible = before == null;
            comparison.IsVisible = before != null;
            previous.Text = before;
            replacement.Text = text;
            oldImage.IsVisible = before != "无";
            newImage.IsVisible = id != null;
            var status = before == null ? text : before + " → " + text;
            ToolTip.SetTip(badge, status);
            AutomationProperties.SetName(header, "选择 " + title + " 版本，" + status);
            var removal = (before == "无" ? "取消安装 " : "移除 ") + title;
            ToolTip.SetTip(clear, removal);
            AutomationProperties.SetName(clear, removal);
            header.IsEnabled = enabled;
            clear.IsVisible = canClear;
            restore.IsVisible = canRestore;
            check.IsVisible = !compact && id != null;
            locked.IsVisible = !enabled;
        }

        private void Expand()
        {
            Open = true;
            content.IsHitTestVisible = true;
            host.Reveal(content, true);
            expansion.To(1, !host.Data.Motion || host.Data.VisualMode == 2);
        }

        public void Dismiss()
        {
            if (Loading) Reset();
            else Collapse();
        }

        public void Collapse()
        {
            if (!Open) return;
            bool restoreFocus = content.IsKeyboardFocusWithin;
            Open = false;
            content.IsHitTestVisible = false;
            host.Reveal(content, false);
            expansion.To(0, !host.Data.Motion || host.Data.VisualMode == 2);
            if (restoreFocus && header.IsEffectivelyEnabled) header.Focus();
        }

        public void Reset()
        {
            request?.Cancel();
            request = null;
            renderChoices = null;
            content.Children.Clear();
            Collapse();
        }

        public async Task Read<T>(Func<CancellationToken, Task<T[]>> fetch, Action<T[]> apply)
        {
            Reset();
            using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            request = current;
            var token = current.Token;
            var cancel = host.Btn("取消", Reset);
            var wait = Leading(host.ResourceLoader(28), Hint("正在读取 " + title + " 版本列表"));
            content.Children.Add(Pair(wait, cancel));
            Expand();
            try
            {
                var rows = await fetch(token);
                token.ThrowIfCancellationRequested();
                if (rows.Length == 0) throw new IOException("没有适配此版本的 " + title + "。");
                apply(rows);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                content.Children.Clear();
                content.Children.Add(Pair(Hint(error.GetBaseException().Message), host.Btn("重试", load)));
                Expand();
            }
            finally { if (request == current) request = null; }
        }

        public void Choices(InstallChoice[] all, string? hint = null, bool expanded = true)
        {
            content.Children.Clear();
            var notice = hint == null ? null : Hint(hint);
            if (notice != null) content.Children.Add(notice);
            var search = Edit(compact ? "搜索版本" : "搜索 " + title + " 版本");
            double height = compact ? 34 : 52;
            double maximum = compact ? 270 : 260;
            var list = new ListBox
            {
                Classes = { "versions" }, MaxHeight = maximum,
                ItemTemplate = new FuncDataTemplate<InstallChoice>((entry, _) =>
                {
                    // A realized item loses its content before Avalonia recycles
                    // the container when the search or selected release changes.
                    if (entry == null) return null;
                    var button = host.Btn(entry.Title, () => Choose(entry));
                    button.Classes.Clear();
                    button.Classes.Add("row");
                    button.Height = height;
                    button.Padding = new Thickness(10, 0);
                    var mark = Glyph("M3,12 L9,18 21,5");
                    mark.IsVisible = selected == entry.Id;
                    if (compact) button.Content = Pair(SingleLine(entry.Title), mark);
                    else
                    {
                        var labels = Stack(SingleLine(entry.Title, 14, true), Hint(entry.Subtitle));
                        labels.Spacing = 2;
                        var image = new Image { Source = Asset(entry.Image), Width = 28, Height = 28 };
                        button.Content = Pair(Leading(image, labels), mark);
                    }
                    AutomationProperties.SetName(button, entry.Title + " " + entry.Subtitle);
                    ToolTip.SetTip(button, entry.Title + "\n" + entry.Subtitle);
                    if (entry.Download == null || PackGuard.Locked(PackFeature.Loader)) return button;
                    return host.ComponentRow(button, entry.Download,
                        () => Open && !lifetime.IsCancellationRequested && TopLevel.GetTopLevel(button) != null);
                })
            };
            if (compact) list.ContainerPrepared += (_, e) => e.Container.Height = height;
            AutomationProperties.SetName(list, "可选 " + title + " 版本");
            AutomationProperties.SetAutomationId(list, "Install.List." + title);
            var empty = Hint("没有符合条件的版本。");
            void Choose(InstallChoice choice)
            {
                if (!Open || lifetime.IsCancellationRequested) return;
                Collapse();
                choice.Select();
            }
            void Filter()
            {
                if (notice != null) notice.IsVisible = selected == null;
                var term = search.Text?.Trim() ?? "";
                var matches = term == "" ? all : all.Where(item =>
                    item.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    !compact && item.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
                list.ItemsSource = matches;
                list.Height = Math.Min(maximum, matches.Length * height);
                list.IsVisible = matches.Length > 0;
                empty.IsVisible = matches.Length == 0;
                list.SelectedIndex = Array.FindIndex(matches, item => item.Id == selected);
            }
            renderChoices = () =>
            {
                // Rebind the visible rows so a selection made since the last
                // expansion gets the check mark. Reuse the query and viewport.
                list.ItemsSource = null;
                Filter();
            };
            list.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || e.Source is Button || list.SelectedItem is not InstallChoice row) return;
                e.Handled = true;
                Choose(row);
            };
            content.Children.Add(host.SearchBar(search, () =>
            {
                Filter();
                if (list.ItemCount == 1 && list.ItemsSource is InstallChoice[] matches) Choose(matches[0]);
                else list.Focus();
                return Task.CompletedTask;
            }, live: true));
            AutomationProperties.SetName(search, "搜索 " + title + " 版本");
            AutomationProperties.SetAutomationId(search, "Install.Search." + title);
            search.TextChanged += (_, _) => Filter();
            content.Children.Add(list);
            content.Children.Add(empty);
            Filter();
            if (expanded) Expand();
            else Collapse();
        }
    }
}
