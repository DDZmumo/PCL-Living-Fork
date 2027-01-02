// SPDX-License-Identifier: MPL-2.0
// Mirrors src/WPF/Modern/Main/Glass/GlassInstanceJavaPage.cs. Management and downloads live in Settings.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.JavaPages;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private JavaRuntime? importedInstanceJava;

    // Animate the content inside its final layout slot. Rapid switches retire the old
    // spring immediately, so a previous field cannot resize the next one or take focus.
    internal Action JavaReveal(Control content, double offset = 7)
    {
        var pose = new Pose(content);
        var motion = new Motion(content, 1, .26, .96, t =>
        {
            var value = Motion.Unit(t);
            pose.Apply(Motion.Unit(1.5 * value), offset * (1 - value), .99 + .01 * value);
        });
        return () =>
        {
            bool animate = Data.Motion && Data.VisualMode != 2 && TopLevel.GetTopLevel(content) is { IsVisible: true };
            if (animate) motion.To(0, true);
            motion.To(1, !animate);
        };
    }

    internal Action<bool> JavaTileSelection(Button tile, bool selected, Border? ring = null, Border? dot = null)
    {
        bool? last = null;
        var pulse = new ScaleTransform(1, 1);
        var face = (Control)tile.Content!;
        face.RenderTransform = pulse;
        face.RenderTransformOrigin = RelativePoint.Center;
        var press = new Motion(face, 1, .19, .83, value => pulse.ScaleX = pulse.ScaleY = value);
        var mark = dot == null ? null : new Pose(dot);
        var select = new Motion(tile, selected ? 1 : 0, .26, .81, t =>
        {
            if (dot == null || mark == null) return;
            dot.IsVisible = t > .001;
            mark.Apply(t, 0, .45 + .55 * t);
        });
        void Set(bool active)
        {
            if (active == last) return;
            bool immediate = !Data.Motion || Data.VisualMode == 2 || last == null;
            last = active;
            tile.Bind(Button.BackgroundProperty, new DynamicResourceExtension(active ? "Picked" : "Field"));
            tile.Bind(Button.BorderBrushProperty, new DynamicResourceExtension(active ? "Action" : "LineBrush"));
            ring?.Bind(Border.BorderBrushProperty, new DynamicResourceExtension(active ? "Action" : "LineBrush"));
            AutomationProperties.SetItemStatus(tile, active ? LauncherText.Get("已选中") : "");
            if (dot != null) select.To(active ? 1 : 0, immediate);
            if (active && !immediate)
            {
                press.To(.965, true);
                press.To(1);
            }
        }
        Set(selected);
        return Set;
    }

    internal void InstanceJavaPage(Instance game, GameSettings settings)
    {
        var token = Token;
        var unchanged = vm.CaptureSelection();
        bool Current() => !token.IsCancellationRequested && unchanged() && ReferenceEquals(game, vm.Selected);
        int mode = settings.EffectiveJavaMode;
        long revision = 0;
        bool syncing = false, probing = false, searching = false;
        var modes = new[]
        {
            ("自动选择", "根据游戏版本和组件要求选择兼容的 Java"),
            ("指定版本范围", "在版本区间内自动挑选，适合要求特定 Java 的 Mod"),
            ("实例文件夹中的 Java", "使用整合包自带、放在实例文件夹里的 Java"),
            ("指定 Java", "从本机已有的 Java 中手动选择一个")
        };
        body.Margin = new Thickness(0, 6, 0, 13);
        body.Spacing = 14;
        viewer.AllowAutoHide = false;
        // GlassSurface measures its .7 DIP edge in addition to the Java padding.
        // GlassPanel draws its edge inside the bounds without reserving any space.
        static GlassPanel Plate(Control content) => new() { Child = content, Padding = new Thickness(20.7, 16.7), CornerRadius = new(16) };
        static StackPanel Heading(string title, string? hint = null)
        {
            var section = Lines(3, Text(title, 16, true));
            if (hint != null) section.Children.Add(Hint(hint));
            section.Margin = new Thickness(0, 0, 0, 12);
            return section;
        }
        static string Label(JavaRuntime java) => $"Java {java.Major} ({java.Version})：{Path.GetDirectoryName(java.Path)}";
        var tiles = new UniformGrid { Columns = 2 };
        var marks = new List<Action<bool>>();
        var range = Edit("例如 [17, 22)", settings.JavaRange);
        range.MaxLength = 128;
        AutomationProperties.SetName(range, LauncherText.Get("Java 版本区间"));
        var rangeBox = Lines(0, Heading("版本区间", "例如 [17, 22) 表示 Java 17 至 21。"), range);
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        AutomationProperties.SetName(picker, LauncherText.Get("指定 Java"));
        AutomationProperties.SetAutomationId(picker, "Instance.Java.Picker");
        var available = new List<JavaRuntime>();
        var preview = Text("", 13);
        var badge = Surface(Text("i", 12, true), "Field", 9);
        badge.Width = badge.Height = 18;
        badge.BorderThickness = new Thickness(1.4);
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Child!.HorizontalAlignment = HorizontalAlignment.Center;
        var notice = Surface(Leading(badge, preview, 10), "Field", 10);
        notice.Margin = new Thickness(0, 10, 0, 0);
        notice.Padding = new Thickness(14, 10, 12, 10);
        notice.BorderThickness = new Thickness(.7);
        AutomationProperties.SetLiveSetting(preview, AutomationLiveSetting.Polite);
        var revealNotice = JavaReveal(notice, 4);
        Button search = null!, open = null!, forget = null!, import = null!;
        search = Symbol(ReloadIcon, "搜索本机 Java", () => _ = Guard(Search));
        search.Width = search.Height = 36;
        var pickLine = Pair(picker, search);
        pickLine.ColumnSpacing = 14;
        import = AsyncBtn("导入已有 Java", Import);
        open = Btn("打开所选 Java 文件夹", () =>
        {
            if (Current() && !string.IsNullOrWhiteSpace(settings.Java))
                vm.Services.Files.OpenFolder(Path.GetDirectoryName(settings.Java)!);
        });
        forget = AsyncBtn("从列表移除所选 Java", Forget);
        var tools = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        foreach (var button in new[] { import, open, forget })
        {
            button.Margin = new Thickness(0, 0, 7, 5);
            tools.Children.Add(button);
        }
        var chooser = Lines(0, Heading("使用的 Java"), pickLine, tools);
        var browse = Btn("打开实例文件夹", () => { if (Current()) vm.Services.Files.OpenFolder(game.Folder); });
        var selectFolder = AsyncBtn("选择实例中的 Java", Import);
        browse.HorizontalAlignment = HorizontalAlignment.Stretch;
        var folderTools = Pair(browse, selectFolder);
        folderTools.ColumnSpacing = 7;
        folderTools.Margin = new Thickness(0, 0, 7, 5);
        var revealRange = JavaReveal(rangeBox);
        var revealPicker = JavaReveal(chooser);
        var revealFolder = JavaReveal(folderTools);
        for (int i = 0; i < modes.Length; i++)
        {
            int index = i;
            var (title, description) = modes[i];
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new(4),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            dot.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Action"));
            var ring = new Border { Width = 18, Height = 18, CornerRadius = new(9), BorderThickness = new Thickness(1.6),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0), Child = dot };
            var tile = Btn(title, () => Change(index));
            tile.Classes.Clear();
            tile.Classes.Add("row");
            tile.VerticalAlignment = VerticalAlignment.Stretch;
            tile.VerticalContentAlignment = VerticalAlignment.Top;
            tile.Padding = new Thickness(14, 12);
            tile.Margin = new Thickness(i % 2 == 0 ? 0 : 5, 0, i % 2 == 0 ? 5 : 0, 10);
            tile.BorderThickness = new Thickness(1.2);
            tile.CornerRadius = new(8);
            tile.Content = Leading(ring, Lines(3, Text(title, 14, true), Hint(description)));
            AutomationProperties.SetName(tile, LauncherText.Get(title));
            AutomationProperties.SetAutomationId(tile, "Instance.Java.Mode." + i);
            marks.Add(JavaTileSelection(tile, i == mode, ring, dot));
            tiles.Children.Add(tile);
        }
        var titleBlock = Heading("这个实例使用哪个 Java", "选择方式只影响当前实例；全局的启动优先级在“设置 → Java”中调整。");
        var management = Heading("本机 Java", "查看已安装的 Java，导入或下载新的发行版。");
        management.Margin = default;
        var manage = Btn("管理本机 Java", () => { if (CommitRange()) Go(Route.Java); });
        manage.IsEnabled = !vm.IsPageHidden(Route.Java);
        if (!manage.IsEnabled) ToolTip.SetTip(manage, "全局 Java 设置已隐藏，可按 F12 临时显示。");
        var configuration = Plate(Lines(0, titleBlock, tiles, rangeBox, chooser, notice, folderTools));
        configuration.IsEnabled = !PackGuard.Locked(PackFeature.Java);
        if (!configuration.IsEnabled) ToolTip.SetTip(configuration, PackGuard.Reason(PackFeature.Java));
        Add(configuration, Plate(Pair(management, manage)));

        void Message(string text, bool warning = false)
        {
            string next = LauncherText.Get(text);
            bool changed = preview.Text != next;
            preview.Text = next;
            notice.IsVisible = text.Length > 0;
            ((TextBlock)badge.Child!).Text = warning ? "!" : "i";
            preview.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(warning ? "WarningInk" : "Muted"));
            badge.Bind(Border.BorderBrushProperty, new DynamicResourceExtension(warning ? "WarningInk" : "Muted"));
            if (changed && notice.IsVisible) revealNotice();
        }
        void Preview()
        {
            if (probing || searching || vm.JavaScanning) { Message("正在查找 Java……"); return; }
            var resolved = settings.ResolveJava(game, vm.JavaPath, vm.Runtimes);
            var selected = available.FirstOrDefault(j => JavaPaths.Equals(j.Path, resolved));
            if (mode == 3)
            {
                Message(string.IsNullOrWhiteSpace(resolved) ? "请选择要使用的 Java。" :
                    selected == null ? "指定的 Java 未在本机列表中，请重新导入或搜索。" :
                    !game.Accepts(selected) ? $"此实例需要 Java {game.Java} {DesktopTarget.Current.JavaArch}。" : "",
                    selected == null || !game.Accepts(selected));
                return;
            }
            if (mode == 2 && string.IsNullOrEmpty(resolved))
            {
                Message("未找到已确认的实例 Java。请选择实例文件夹中的 bin/" + DesktopTarget.Current.JavaFile + "，确认来源后再使用。");
                return;
            }
            if (mode == 1 && InstanceJavaRangeValidation.Validate(range.Text ?? "", "“", "”") is { Length: > 0 } error)
            {
                Message("Java 版本范围错误：" + error, true);
                return;
            }
            Message(resolved.Length > 0 ? "将会使用：" + (selected == null ? resolved : Label(selected)) :
                $"未找到兼容的 Java。此实例需要 Java {game.Java} {DesktopTarget.Current.JavaArch}，请前往“管理本机 Java”导入或下载。");
        }
        void RefreshList()
        {
            if (!Current()) return;
            syncing = true;
            try
            {
                available = vm.Runtimes.DistinctBy(j => j.Path, JavaPaths).ToList();
                if (importedInstanceJava is { } imported && JavaPaths.Equals(imported.Path, settings.Java) &&
                    !available.Any(j => JavaPaths.Equals(j.Path, imported.Path))) available.Add(imported);
                var labels = available.Select(Label).ToList();
                var index = available.FindIndex(j => JavaPaths.Equals(j.Path, settings.Java));
                if (index < 0 && !string.IsNullOrWhiteSpace(settings.Java))
                {
                    index = labels.Count;
                    labels.Add(settings.Java);
                }
                picker.ItemsSource = labels;
                picker.SelectedIndex = index;
                bool busy = searching || vm.JavaScanning || probing;
                picker.PlaceholderText = LauncherText.Get(busy ? "正在查找 Java……" :
                    labels.Count == 0 ? "尚未找到 Java" : "请选择要使用的 Java。");
                ToolTip.SetTip(picker, index >= 0 ? settings.Java : null);
                picker.IsEnabled = search.IsEnabled = import.IsEnabled = !busy;
                forget.IsEnabled = !busy && index >= 0;
                open.IsEnabled = forget.IsEnabled && index < available.Count;
                if (mode != 1 || range.Text == settings.JavaRange) Preview();
            }
            finally { syncing = false; }
        }
        void Render(bool changed = false)
        {
            for (int i = 0; i < marks.Count; i++) marks[i](i == mode);
            chooser.IsVisible = mode == 3;
            rangeBox.IsVisible = mode == 1;
            folderTools.IsVisible = mode == 2;
            RefreshList();
            if (!changed) return;
            if (mode == 1) revealRange();
            if (mode == 2) revealFolder();
            if (mode == 3) revealPicker();
        }
        bool CommitRange()
        {
            if (mode != 1 || range.Text == settings.JavaRange) return true;
            if (!Current()) return false;
            var value = range.Text?.Trim() ?? "";
            var error = InstanceJavaRangeValidation.Validate(value, "“", "”");
            if (!string.IsNullOrEmpty(error)) { Message("Java 版本范围错误：" + error, true); return false; }
            var previous = settings.JavaRange;
            settings.JavaRange = value;
            if (!vm.TrySave()) { settings.JavaRange = previous; return false; }
            range.Text = value;
            Preview();
            return true;
        }
        void Change(int next)
        {
            if (!Current() || mode == next || !CommitRange()) return;
            var previous = (settings.JavaMode, settings.JavaRange);
            settings.JavaMode = next;
            if (next == 1 && string.IsNullOrEmpty(settings.JavaRange)) settings.JavaRange = $"[{game.Java}, {game.Java + 1})";
            if (!vm.TrySave()) { (settings.JavaMode, settings.JavaRange) = previous; return; }
            revision++;
            probing = searching = false;
            mode = next;
            range.Text = settings.JavaRange;
            Render(changed: true);
        }
        async Task Search()
        {
            if (!Current() || searching) return;
            long request = ++revision;
            probing = false;
            searching = true;
            RefreshList();
            try { await vm.DetectAsync(); }
            finally
            {
                if (request == revision && Current()) { searching = false; RefreshList(); }
            }
        }
        async Task Import()
        {
            var request = ++revision;
            probing = searching = false;
            RefreshList();
            if (await Pages.Java.PickJava() is not { } path ||
                request != revision || !Current()) return;
            await Choose(path);
        }
        async Task Choose(string path)
        {
            if (!Current()) return;
            long request = ++revision;
            bool folder = mode == 2;
            probing = true;
            searching = false;
            Preview();
            try
            {
                path = JavaDiscovery.NormalizeExecutable(path);
                if (folder || GameSettings.InInstanceFolder(game, path))
                {
                    await Task.Run(() => GameSettings.CheckInstanceJava(game, path), token);
                    if (request != revision || !Current() ||
                        !await vm.Confirm("确认实例中的 Java", "验证时会运行以下程序。请只使用来源可信的 Java。\n" + path) ||
                        request != revision || !Current()) return;
                    await Task.Run(() => GameSettings.CheckInstanceJava(game, path), token);
                }
                var runtime = await Task.Run(() => new JavaDiscovery().ProbeAsync(path, token), token);
                if (request != revision || !Current()) return;
                if (!game.Accepts(runtime))
                    throw new IOException($"检测到 Java {runtime.Major} {runtime.Arch}，此实例需要 Java {game.Java} {DesktopTarget.Current.JavaArch}。");
                var previous = (settings.Java, settings.FolderJava);
                if (folder) settings.FolderJava = runtime.Path;
                else settings.Java = runtime.Path;
                if (!vm.TrySave()) { (settings.Java, settings.FolderJava) = previous; return; }
                importedInstanceJava = runtime;
                vm.ShowMessage = false;
            }
            catch (Exception) when (request != revision || !Current()) { }
            finally
            {
                if (request == revision && Current()) { probing = false; RefreshList(); }
            }
        }
        async Task Forget()
        {
            if (!Current() || picker.SelectedIndex < 0) return;
            var path = settings.Java;
            long request = ++revision;
            probing = false;
            RefreshList();
            if (!await vm.Confirm("从列表移除所选 Java", "这会从启动器的本机列表移除该项，磁盘文件会保留。\n" + path) ||
                request != revision || !Current()) return;
            var previous = (settings.Java, vm.Runtimes, vm.SelectedJava, vm.JavaPath, Data.JavaPriority);
            settings.Java = "";
            var remaining = vm.Runtimes.Where(j => !JavaPaths.Equals(j.Path, path)).ToArray();
            if (remaining.Length == vm.Runtimes.Count ? vm.TrySave() : vm.PrioritizeJava(remaining))
                importedInstanceJava = null;
            else (settings.Java, vm.Runtimes, vm.SelectedJava, vm.JavaPath, Data.JavaPriority) = previous;
            probing = false;
            RefreshList();
        }
        range.LostFocus += (_, _) => CommitRange();
        Enter(range, () => { CommitRange(); return Task.CompletedTask; });
        picker.SelectionChanged += (_, _) =>
        {
            int index = picker.SelectedIndex;
            if (!syncing && mode == 3 && index >= 0 && index < available.Count)
                _ = Guard(() => Choose(available[index].Path));
        };
        void OnCatalogChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(Workbench.Runtimes) or nameof(Workbench.JavaPath) or nameof(Workbench.JavaScanning))) return;
            Dispatcher.UIThread.Post(() => { if (!probing && !searching && Current()) RefreshList(); });
        }
        var owner = vm;
        owner.PropertyChanged += OnCatalogChanged;
        token.Register(() => owner.PropertyChanged -= OnCatalogChanged);
        Render();
    }
}
