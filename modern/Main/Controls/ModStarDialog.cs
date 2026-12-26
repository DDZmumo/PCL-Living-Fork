// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using PCLCS;

namespace PCL;

internal sealed class ModStarDialog : Grid
#if !PCLLF_CLASSIC
    , IGlassDialogContent
#endif
{
    public double PreferredWidth => 980;
#if PCLLF_CLASSIC
    private const bool Modern = false;
    private static ComboBox Picker() => new MyComboBox { Height = 30 };
    private static FrameworkElement Command(string text, Action click) {
        var button = new MyButton { Text = text, Height = 30, Padding = new Thickness(14, 0, 14, 0) };
        button.Click += (_, _) => click();
        return button;
    }
#else
    private const bool Modern = true;
    private static ComboBox Picker() {
        var picker = new ComboBox();
        picker.SetResourceReference(StyleProperty, "GlassPresentationComboBox");
        return picker;
    }
    private static FrameworkElement Command(string text, Action click) => GlassControls.Command(text, click);
#endif

    internal static void Open(ResourceProject project, IReadOnlyList<ResourceVersion> versions) {
        if (versions.Count == 0) return;
        ModMain.MyMsgBoxContent("", LauncherText.Get("模组星图"), () => new ModStarDialog(project, versions));
    }

    internal static FrameworkElement Button(ResourceProject project, IReadOnlyList<ResourceVersion> versions) {
        string title = LauncherText.Get("模组星图");
        var button = Command(title, () => Open(project, versions));
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(5, 4, 0, 8);
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, "Resource.ModStars");
        return button;
    }

    internal ModStarDialog(ResourceProject project, IReadOnlyList<ResourceVersion> versions, ModStarRelations.Loader? load = null) {
        load ??= ModStarRelations.LoadAsync;
        Height = 500;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var selector = Picker();
        AutomationProperties.SetName(selector, LauncherText.Get("选择模组版本"));
        AutomationProperties.SetAutomationId(selector, "ModStars.Version");
        var names = versions.Select(v => string.IsNullOrWhiteSpace(v.Display) ? v.FileName ?? v.Id ?? "" : v.Display).ToArray();
        var duplicates = names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        selector.ItemsSource = versions.Select((v, i) => string.Join(" · ", new[] {
            names[i], v.ModLoaders != ModLoaders.None ? v.ModLoaders.ToString() : null,
            duplicates.Contains(names[i]) && v.FileName != names[i] ? v.FileName : null,
            duplicates.Contains(names[i]) ? v.Id : null
        }.Where(s => !string.IsNullOrWhiteSpace(s)))).ToArray();
        selector.SelectedIndex = 0;
        string fileNotice = LauncherText.Get("前置来自所选文件的平台声明，不代表本地安装状态。");
        var note = new TextBlock { Text = fileNotice,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10), FontSize = 12 };
        AutomationProperties.SetAutomationId(note, "ModStars.Status");
        note.SetResourceReference(TextBlock.ForegroundProperty, Modern ? "GlassPresentationSecondary" : "ColorBrushGray2");
        Children.Add(new StackPanel { Children = { selector, note } });
        ModStarNetwork Build(int i, IReadOnlyList<ModStarNetwork.Relation>? relations = null) =>
            ModStarNetwork.ForVersion(project, versions[i], id =>
                ResourceProject.Cache.TryGetValue(ResourceProjectKey.Get(project.Platform, id), out var p) ? p : null, relations);
        var dispatcher = Dispatcher;
        CancellationTokenSource? pending = null;
        ModStarRelations.Page? page = null;
        int emptyPages = 0;
        string summary = fileNotice;
        var actions = new StackPanel { Visibility = Visibility.Collapsed };
        var map = new ModStarMap(Build(0), Modern, Picker, Command, item => item is ResourceProject resource
            ? ResourceThumbnails.ReadAsync(resource) : ResourceThumbnails.ReadLocalResourceAsync(item.LogoUrl ?? ""), actions);
        SetRow(map, 1);
        Children.Add(map);
        var retry = Command(LauncherText.Get("重新查找"), Expand);
        AutomationProperties.SetAutomationId(retry, "ModStars.Retry");
        actions.Children.Add(retry);
        // Selection, lifetime and pending are dispatcher-owned. A WPF event raised by code
        // can run without a SynchronizationContext even on the window's own STA thread.
        void Stop() {
            if (pending is not { } previous) return;
            pending = null;
            try { previous.Cancel(); }
            catch (AggregateException error) { MeloongCore.Logger.Warn(error, "中止模组星图查询失败", MeloongCore.LogBehavior.None); }
            finally { previous.Dispose(); }
        }
        void Finish(bool failed = false) {
            map.SetSearching(false);
            actions.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            note.Text = summary + "   " + LauncherText.Get(failed
                ? "部分查询未完成，已保留查到的关系。" : "平台文件抽样，关联可能来自其他版本。");
        }
        void Expand() {
            int index = selector.SelectedIndex;
            if (pending != null || !IsLoaded || index < 0) return;
            actions.Visibility = Visibility.Collapsed;
            pending = new CancellationTokenSource();
            map.SetSearching(true);
            note.Text = summary + "   " + LauncherText.Get("正在查找关联模组…");
            _ = ExpandAsync(index, page, pending.Token);
        }
        void FillToLimit() {
            // Keep the first lookup alive to resolve names and icons. Subsequent pages
            // are only needed while the connected component is smaller than the limit.
            if (page == null || actions.Visibility == Visibility.Visible) return;
            if (map.TotalNodes < map.NodeLimit && page.NextOffset >= 0) {
                Expand();
            } else {
                Stop();
                Finish();
            }
        }
        async Task ExpandAsync(int index, ModStarRelations.Page? previous, CancellationToken token) {
            bool Current() => !token.IsCancellationRequested && pending?.Token == token && IsLoaded && index == selector.SelectedIndex;
            IReadOnlyList<ModStarNetwork.Relation>? queued = null;
            void Publish(IReadOnlyList<ModStarNetwork.Relation> relations) {
                if (token.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
                if (Interlocked.Exchange(ref queued, relations) != null) return;
                _ = dispatcher.InvokeAsync(() => {
                    var latest = Interlocked.Exchange(ref queued, null);
                    if (Current() && latest != null) map.SetNetwork(Build(index, latest), keepFocus: true);
                }, DispatcherPriority.Normal, token);
            }
            ModStarRelations.Page? result = null;
            try {
                result = await Task.Run(() => load(project, versions[index], previous, Publish, token), token).ConfigureAwait(false);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) { MeloongCore.Logger.Warn(error, "查找模组星图关联失败", MeloongCore.LogBehavior.None); }
            if (token.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
            try {
                await dispatcher.InvokeAsync(() => {
                    if (pending == null || !Current()) return;
                    pending.Dispose();
                    pending = null;
                    bool continuation = previous is { Incomplete: false };
                    if (result == null || continuation && result.Incomplete) {
                        // Retry the same cursor without discarding the completed pages.
                        Finish(failed: true);
                        return;
                    }
                    int before = map.TotalNodes;
                    if (previous == null || !result.Relations.SequenceEqual(previous.Relations)) {
                        var network = Build(index, result.Relations);
                        map.SetNetwork(network, keepFocus: true);
                        summary = Describe(network);
                    }
                    if (result.Incomplete) {
                        // The initial sources need another attempt, but their verified
                        // edges and names must survive even if different sources fail.
                        page = result;
                        Finish(failed: true);
                        return;
                    }
                    // An empty page may be followed by useful matches. Avoid cycling on
                    // repeated pages, and never advance a cursor that went backwards.
                    emptyPages = continuation && map.TotalNodes <= before ? emptyPages + 1 : 0;
                    page = emptyPages >= 3 || continuation && result.NextOffset <= previous!.NextOffset
                        ? result with { NextOffset = -1 } : result;
                    FillToLimit();
                }, DispatcherPriority.Normal, token).Task.ConfigureAwait(false);
            } catch (OperationCanceledException) when (token.IsCancellationRequested || dispatcher.HasShutdownStarted) { }
            catch (Exception error) { MeloongCore.Logger.Warn(error, "显示模组星图关联失败", MeloongCore.LogBehavior.None); }
        }
        void ResetSearch() {
            Stop();
            page = null;
            emptyPages = 0;
            note.Text = summary = fileNotice;
            actions.Visibility = Visibility.Collapsed;
            map.SetSearching(false);
            Expand();
        }
        map.NodeLimitChanged += (_, _) => FillToLimit();
        Loaded += (_, _) => ResetSearch();
        Unloaded += (_, _) => Stop();
        selector.SelectionChanged += (_, _) => {
            if (selector.SelectedIndex >= 0) map.SetNetwork(Build(selector.SelectedIndex));
            ResetSearch();
        };
    }

    private static string Describe(ModStarNetwork network) {
        // Count distinct projects in the whole connected component, independent of the drawing
        // limit or a temporary focus change. A shared library does not imply a direct add-on.
        var all = network.Select(network.Origin, int.MaxValue);
        var direct = all.Links.Where(l => !l.Related && l.Owner == network.Origin).Select(l => l.Provider).ToHashSet();
        var reverse = all.Links.Where(l => !l.Related && l.Provider == network.Origin && !direct.Contains(l.Owner))
            .Select(l => l.Owner).ToHashSet();
        int shared = all.Links.Where(l => !l.Related && direct.Contains(l.Provider) && l.Owner != network.Origin &&
            !direct.Contains(l.Owner) && !reverse.Contains(l.Owner)).Select(l => l.Owner).Distinct().Count();
        int other = all.Total - 1 - direct.Count - reverse.Count - shared;
        string counts = LauncherText.Format("直接前置 {0} · 依赖它 {1} · 共用前置 {2}", direct.Count, reverse.Count, shared);
        return other > 0 ? counts + " · " + LauncherText.Format("可选关联 {0}", other) : counts;
    }
}
