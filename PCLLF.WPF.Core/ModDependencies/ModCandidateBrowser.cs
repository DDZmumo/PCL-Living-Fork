// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MeloongCore;

namespace PCLCS;

/// <summary>One lazy, read-only candidate browser for both graph hosts. No nested modal or file access.</summary>
public sealed class ModCandidateBrowser : Grid {
    private const int PageSize = 12;
    private readonly bool modern;
    private readonly Func<string, Action, FrameworkElement> makeButton;
    private readonly Func<CancellationToken, IReadOnlyList<ModCandidateGroup>> query;
    private readonly Func<string, CancellationToken, ModReplacementEvidence> preview;
    private readonly Func<ModCandidateGroup, IReadOnlyList<ModProviderCandidate>, ModProviderCandidate?, FrameworkElement>? renderCandidates;
    private readonly ComboBox picker;
    private readonly FrameworkElement verify;
    private readonly TextBlock trialText;
    private readonly StackPanel rows = new();
    private readonly ScrollViewer scroll = new() {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly WrapPanel pager = new();
    private readonly FrameworkElement previous, next;
    private readonly TextBlock range;
    private IReadOnlyList<ModCandidateGroup> groups = [];
    private CancellationTokenSource? reading, verifying;
    private int page;
    private ModProviderCandidate? replacement;

    public static void Attach(Grid view, Canvas canvas, bool modern, Func<ComboBox> makePicker,
        Func<string, Action, FrameworkElement> makeButton, Func<CancellationToken, IReadOnlyList<ModCandidateGroup>> query,
        Func<string, CancellationToken, ModReplacementEvidence> preview, ScrollViewer? details = null,
        Func<ModCandidateGroup, IReadOnlyList<ModProviderCandidate>, ModProviderCandidate?, FrameworkElement>? renderCandidates = null,
        Func<ModStarNetwork>? stars = null) {
        var graph = (ScrollViewer)view.Children[0];
        var summary = (TextBlock)view.Children[1];
        var originalSummary = summary.Visibility;
        var lead = modern ? view.Children[2] : null;
        ModCandidateBrowser? browser = null;
        ModStarMap? map = null;
        FrameworkElement? starButton = null;
        var commands = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        int contentRows = view.RowDefinitions.Count;
        FrameworkElement back = null!, open = null!;
        FrameworkElement? text = null;
        back = Command(makeButton, "Back", LauncherText.Get("返回关系图"), () => Show(false, false));
        open = Command(makeButton, "Open", LauncherText.Get("查看候选版本"), () => Show(true, false));
        text = details == null ? null : Command(makeButton, "Text", LauncherText.Get("查看文字详情"), () => Show(false, true));
        commands.Children.Add(back);
        if (stars != null) {
            starButton = Command(makeButton, "Stars", LauncherText.Get("模组星图"), () => Show(false, false, asStars: true));
            commands.Children.Add(starButton);
        }
        commands.Children.Add(open);
        if (text != null) commands.Children.Add(text);
        back.Visibility = Visibility.Collapsed;
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetRow(commands, contentRows);
        view.Children.Add(commands);

        void Show(bool candidates, bool asText, string? id = null, bool asStars = false) {
            bool overlay = candidates || asText || asStars;
            graph.Visibility = overlay ? Visibility.Hidden : Visibility.Visible;
            summary.Visibility = overlay ? Visibility.Hidden : originalSummary;
            if (lead != null) lead.Visibility = candidates || asStars ? Visibility.Collapsed : Visibility.Visible;
            if (details != null) details.Visibility = asText ? Visibility.Visible : Visibility.Collapsed;
            back.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
            if (starButton != null) starButton.Visibility = asStars ? Visibility.Collapsed : Visibility.Visible;
            if (asStars && map == null) {
                map = new ModStarMap(stars!(), modern, makePicker, makeButton);
                SetRowSpan(map, contentRows);
                view.Children.Add(map);
            }
            if (map != null) map.Visibility = asStars ? Visibility.Visible : Visibility.Collapsed;
            open.Visibility = candidates ? Visibility.Collapsed : Visibility.Visible;
            if (text != null) text.Visibility = asText ? Visibility.Collapsed : Visibility.Visible;
            if (candidates) {
                if (browser == null) {
                    browser = new ModCandidateBrowser(modern, makePicker(), makeButton, query, preview, renderCandidates);
                    SetRowSpan(browser, contentRows);
                    view.Children.Add(browser);
                }
                browser.Visibility = Visibility.Visible;
                browser.Open(id);
            } else if (browser != null) {
                browser.Close();
                browser.Visibility = Visibility.Collapsed;
            }
        }

        foreach (var tile in canvas.Children.OfType<Border>()) {
            if (tile.Tag is not ModDependencyGraphNodeData { CandidateId: { Length: > 0 } id } node) continue;
            tile.Cursor = Cursors.Hand;
            tile.Focusable = true;
            AutomationProperties.SetName(tile, LauncherText.Format("查看 {0} 的候选版本", node.Title));
            tile.MouseLeftButtonUp += (_, e) => {
                if (e.Handled) return;
                e.Handled = true;
                Show(true, false, id);
            };
            tile.KeyDown += (_, e) => {
                if (e.Key is not (Key.Enter or Key.Space) || e.IsRepeat) return;
                e.Handled = true;
                Show(true, false, id);
            };
        }
        view.Unloaded += (_, _) => { if (browser != null) Show(false, false); };
    }

    private static FrameworkElement Command(Func<string, Action, FrameworkElement> make, string id, string label, Action action) {
        var button = make(label, action);
        AutomationProperties.SetAutomationId(button, "Candidates." + id);
        AutomationProperties.SetName(button, label);
        button.Margin = new Thickness(0, 0, 8, 4);
        return button;
    }

    private ModCandidateBrowser(bool modern, ComboBox picker, Func<string, Action, FrameworkElement> makeButton,
        Func<CancellationToken, IReadOnlyList<ModCandidateGroup>> query,
        Func<string, CancellationToken, ModReplacementEvidence> preview,
        Func<ModCandidateGroup, IReadOnlyList<ModProviderCandidate>, ModProviderCandidate?, FrameworkElement>? renderCandidates) {
        this.modern = modern;
        this.renderCandidates = renderCandidates;
        this.makeButton = makeButton;
        this.query = query;
        this.preview = preview;
        this.picker = picker;
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        var toolbar = new DockPanel { Margin = new Thickness(2, 2, 2, 10) };
        var title = Label(LauncherText.Get("候选版本"), 16, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(0, 0, 14, 0);
        toolbar.Children.Add(title);
        picker.MaxDropDownHeight = 300;
        picker.IsTextSearchEnabled = true;
        AutomationProperties.SetName(picker, LauncherText.Get("按模组 ID 选择候选组"));
        AutomationProperties.SetAutomationId(picker, "Candidates.Group");
        verify = Command(makeButton, "Prove", LauncherText.Get("试算替代"), CheckAlternative);
        verify.Margin = new Thickness(8, 0, 0, 0);
        verify.ToolTip = LauncherText.Get("仅在内存中模拟移除当前提供方，检查其他版本能否接替。不会改动或禁用文件。");
        DockPanel.SetDock(verify, Dock.Right);
        toolbar.Children.Add(verify);
        toolbar.Children.Add(picker);
        trialText = Label("", 13);
        trialText.Margin = new Thickness(2, 0, 2, 10);
        AutomationProperties.SetLiveSetting(trialText, System.Windows.Automation.AutomationLiveSetting.Polite);
        Children.Add(toolbar);
        picker.SelectionChanged += (_, _) => {
            Cancel(ref verifying);
            replacement = null;
            page = 0;
            trialText.Visibility = Visibility.Collapsed;
            verify.IsEnabled = true;
            verify.Visibility = picker.SelectedIndex >= 0 && picker.SelectedIndex < groups.Count &&
                groups[picker.SelectedIndex].Candidates.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            RenderPage();
        };

        rows.Margin = new Thickness(2, 0, 8, 0);
        scroll.Content = new StackPanel { Children = { trialText, rows } };
        if (modern) {
            scroll.SetResourceReference(StyleProperty, "GlassPresentationScrollViewer");
            PCLLF.Wpf.Motion.SmoothScroll.SetIsEnabled(scroll, true);
        }
        SetRow(scroll, 1);
        Children.Add(scroll);
        previous = Command(makeButton, "Previous", LauncherText.Get("上一页"), () => { if (page > 0) { page--; RenderPage(); } });
        next = Command(makeButton, "Next", LauncherText.Get("下一页"), () => {
            if (picker.SelectedIndex >= 0 && (page + 1) * PageSize < groups[picker.SelectedIndex].Candidates.Count) {
                page++; RenderPage();
            }
        });
        range = Label("", 12);
        range.Margin = new Thickness(0, 0, 10, 4);
        range.VerticalAlignment = VerticalAlignment.Center;
        pager.Children.Add(previous);
        pager.Children.Add(range);
        pager.Children.Add(next);
        pager.HorizontalAlignment = HorizontalAlignment.Center;
        pager.Margin = new Thickness(0, 8, 0, 0);
        SetRow(pager, 2);
        Children.Add(pager);
    }

    private static void Cancel(ref CancellationTokenSource? source) {
        var old = source;
        source = null;
        old?.Cancel();
        old?.Dispose();
    }

    private void Close() {
        Cancel(ref reading);
        Cancel(ref verifying);
        groups = [];
        replacement = null;
        picker.ItemsSource = null;
        rows.Children.Clear();
        pager.Visibility = verify.Visibility = trialText.Visibility = Visibility.Collapsed;
    }

    private void Open(string? id) {
        Close();
        reading = new CancellationTokenSource();
        picker.IsEnabled = false;
        rows.Children.Add(Label(LauncherText.Get("正在整理本地候选版本…"), 13));
        _ = QueryAsync(query, reading.Token, result => {
            rows.Children.Clear();
            groups = result;
            if (groups.Count == 0) {
                rows.Children.Add(Label(LauncherText.Get("未找到这个文件对应的本地模组声明。"), 13));
                return;
            }
            picker.ItemsSource = groups.Select(group => LauncherText.Format("{0}  ·  {1} 份", group.Id, group.Candidates.Count)).ToArray();
            picker.IsEnabled = true;
            int active = 0;
            if (!string.IsNullOrEmpty(id))
                for (int i = 0; i < groups.Count; i++)
                    if (groups[i].Id == id) { active = i; break; }
            picker.SelectedIndex = active;
        }, () => {
            rows.Children.Clear();
            rows.Children.Add(Label(LauncherText.Get("无法整理候选版本，请返回关系图并重新检查。"), 13));
        });
    }

    private void CheckAlternative() {
        if (picker.SelectedIndex < 0 || picker.SelectedIndex >= groups.Count) return;
        string id = groups[picker.SelectedIndex].Id;
        Cancel(ref verifying);
        verifying = new CancellationTokenSource();
        verify.IsEnabled = false;
        trialText.Visibility = Visibility.Visible;
        trialText.Text = LauncherText.Get("正在用当前声明试算，不会改动文件…");
        scroll.ScrollToTop();
        _ = QueryAsync(token => preview(id, token), verifying.Token, result => {
            trialText.Text = result.Message;
            if (result.Status != ModReplacementStatus.Available) return;
            var sameSource = groups[picker.SelectedIndex].Candidates.Where(candidate => candidate.Enabled &&
                candidate.FileName == result.ReplacementFile && candidate.ModId == result.ModId &&
                candidate.MetadataPath == result.MetadataPath && candidate.ProvidedVersion == result.Version).Take(2).ToList();
            if (sameSource.Count == 1) {
                replacement = sameSource[0];
                page = 0;
                RenderPage();
            }
        }, () => {
            trialText.Text = LauncherText.Get("无法完成本次试算，请重新检查。");
            verify.IsEnabled = true;
        });
    }

    private async Task QueryAsync<T>(Func<CancellationToken, T> work, CancellationToken token,
        Action<T> show, Action failure) {
        try {
            var result = await Task.Run(() => work(token), token).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => {
                if (!token.IsCancellationRequested) show(result);
            }, System.Windows.Threading.DispatcherPriority.Normal, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) {
        } catch (Exception error) {
            Logger.Warn(error, "整理模组候选失败");
            if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.InvokeAsync(() => {
                if (!token.IsCancellationRequested) failure();
            });
        }
    }

    private void RenderPage() {
        if (picker.SelectedIndex < 0 || picker.SelectedIndex >= groups.Count) return;
        var group = groups[picker.SelectedIndex];
        rows.Children.Clear();
        var requirements = group.Requirements;
        if (renderCandidates == null && requirements.Count != 0) {
            var text = Label(string.Join("\n", requirements.Take(3)), 12, secondary: true);
            text.Margin = new Thickness(2, 0, 0, 8);
            rows.Children.Add(text);
            if (requirements.Count > 3) {
                var expand = Command(makeButton, "Rules", LauncherText.Format("展开全部 {0} 条约束", requirements.Count), () => {
                    text.Text = string.Join("\n", requirements);
                    rows.Children.RemoveAt(1);
                });
                rows.Children.Add(expand);
            }
        }
        var entries = group.Candidates;
        IEnumerable<ModProviderCandidate> ordered = replacement == null ? entries : entries.OrderBy(candidate =>
            candidate.Status == ModCandidateStatus.Selected ? 0 : ReferenceEquals(candidate, replacement) ? 1 : 2);
        var visible = ordered.Skip(page * PageSize).Take(PageSize).ToArray();
        if (renderCandidates != null) rows.Children.Add(renderCandidates(group, visible, replacement));
        else {
            if (entries.Count == 0) rows.Children.Add(Label(LauncherText.Get("当前未找到提供该 ID 的本地模组。"), 13));
            foreach (var candidate in visible) rows.Children.Add(Card(group.Id, candidate));
        }
        pager.Visibility = entries.Count > PageSize ? Visibility.Visible : Visibility.Collapsed;
        range.Text = entries.Count == 0 ? "" : LauncherText.Format("第 {0} / {1} 页", page + 1, (entries.Count + PageSize - 1) / PageSize);
        previous.IsEnabled = page > 0;
        next.IsEnabled = (page + 1) * PageSize < entries.Count;
        scroll.ScrollToTop();
    }

    public static string StatusLabel(ModProviderCandidate candidate, bool replacement) => LauncherText.Get(
        replacement ? "可替代" : candidate.Cause == ModCandidateReason.CompatibleAlternatives ? "满足要求" :
        candidate.Status switch {
            ModCandidateStatus.Selected => "已选中", ModCandidateStatus.Excluded => "已排除", _ => "未确定"
        });

    private Border Card(string id, ModProviderCandidate candidate) {
        var box = new Border {
            Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(12, 9, 12, 10),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(modern ? 10 : 6)
        };
        bool chosen = candidate.Status == ModCandidateStatus.Selected;
        box.SetResourceReference(Border.BackgroundProperty, modern
            ? (chosen ? "GlassPresentationSelected" : "GlassPresentationField") : (chosen ? "ColorBrush8" : "ColorBrushWhite"));
        box.SetResourceReference(Border.BorderBrushProperty, modern
            ? (chosen ? "GlassPresentationFocusEdge" : "GlassPresentationEdge") : (chosen ? "ColorBrush3" : "ColorBrushGray3"));
        var lines = new StackPanel();
        var head = new DockPanel();
        bool fallback = ReferenceEquals(candidate, replacement);
        var state = Label(StatusLabel(candidate, fallback), 12, true, candidate.Status == ModCandidateStatus.Excluded);
        var badge = new Border { Child = state, Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(6),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        badge.SetResourceReference(Border.BackgroundProperty, modern
            ? (chosen ? "GlassPresentationAccent" : "GlassPresentationHover")
            : (chosen ? "ColorBrush3" : "ColorBrushGray8"));
        if (chosen) state.SetResourceReference(TextBlock.ForegroundProperty, modern ? "GlassPresentationOnAccent" : "ColorBrushWhite");
        DockPanel.SetDock(badge, Dock.Right);
        head.Children.Add(badge);
        string version = string.IsNullOrWhiteSpace(candidate.Version) ? LauncherText.Get("版本未知") : candidate.Version;
        head.Children.Add(Label($"{candidate.ModId}  ·  {version}", 14, true));
        lines.Children.Add(head);
        var origin = Label((candidate.IsNested ? LauncherText.Get("内嵌  ·  ") : LauncherText.Get("独立  ·  ")) + candidate.FileName +
            (candidate.IsNested ? "  ›  " + candidate.MetadataPath.Replace("!", "  ›  ") : ""), 12, secondary: true);
        origin.Margin = new Thickness(0, 3, 0, 3);
        lines.Children.Add(origin);
        if (candidate.ModId != id)
            lines.Children.Add(Label(LauncherText.Format("提供 {0}  ·  {1}", id, candidate.ProvidedVersion ?? LauncherText.Get("版本未知")), 12, secondary: true));
        lines.Children.Add(Label(fallback ? LauncherText.Get("当前未选用，试算移除后可接替。") : candidate.Reason, 13));
        box.Child = lines;
        return box;
    }

    private TextBlock Label(string value, double size, bool strong = false, bool secondary = false) {
        var text = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
        text.SetResourceReference(TextBlock.ForegroundProperty, modern
            ? (secondary ? "GlassPresentationSecondary" : "GlassPresentationText")
            : (secondary ? "ColorBrushGray2" : "ColorBrushTextSecondary"));
        return text;
    }
}
