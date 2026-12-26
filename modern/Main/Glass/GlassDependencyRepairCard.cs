// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    // Each record is a live conversation object. Neither a persisted thread ID nor model text
    // can recover an old repair capability. Evicting a conversation releases its card as well.
    private readonly ConditionalWeakTable<AgentChatThreadRecord, GlassDependencyRepairCard> _repairCards = new();
    private sealed record ComposerDraft(string Text, Attachment[] Files);
    private readonly ConditionalWeakTable<AgentChatThreadRecord, ComposerDraft> _savedRepairDrafts = new();
    private readonly Border _repairHost = new();
    private ILauncherRepairSession? _diagnosticRepair;
    private volatile ILauncherRepairSession? _currentRepair;
    internal ILauncherRepairSession? CurrentRepair => _currentRepair;

    private bool AwaitingRepairThread => _isBusy && _diagnosticReviewPending &&
        (_diagnosticRepair is not null || CurrentRepair is not null);

    private void OpenLocalRepair()
    {
        if (_disposed || _clearingHistory || _isBusy || _addingFiles || !_diagnosticReviewPending ||
            _diagnosticRepair is not { } repair || !GlassHomePage.AgentAvailable) return;
        // Local-only never puts the report or old attachments in the new conversation.
        var draft = _savedComposerDraftBeforeDiagnostic ?? "";
        if (draft.Length != 0 || _attachments.Count != 0)
            _savedRepairDrafts.AddOrUpdate(_activeThread, new ComposerDraft(draft, _attachments.ToArray()));
        _diagnosticRepair = null; // Transfer ownership before ClearDraft runs.
        StartNewThreadCore(clearDraft: true, repair);
    }

    private void RestoreRepairDraft()
    {
        if (!_savedRepairDrafts.TryGetValue(_activeThread, out var draft)) return;
        _savedRepairDrafts.Remove(_activeThread);
        _attachments.AddRange(draft.Files);
        _inputBox.Text = draft.Text;
        _inputBox.CaretIndex = draft.Text.Length;
        RefreshAttachments();
    }

    private void BindRepair(ILauncherRepairSession repair)
    {
        _diagnosticRepair = null;
        var owner = _activeThread;
        owner.Title = LauncherText.Format("修复 · {0}", repair.Snapshot.InstanceName);
        _repairCards.Add(owner, new GlassDependencyRepairCard(repair, _resources,
            () => !_disposed && ReferenceEquals(owner, _activeThread) && ReferenceEquals(CurrentRepair, repair) &&
                GlassHomePage.AgentAvailable,
            (text, title, accept) => AgentUi.MyMsgBox(text, title, accept, LauncherText.Get("取消"), IsWarn: true) == 1));
    }

    private void SyncRepairCard()
    {
        _repairCards.TryGetValue(_activeThread, out var next);
        _currentRepair = next?.Session;
        if (!ReferenceEquals(_repairHost.Child, next)) {
            (_repairHost.Child as GlassDependencyRepairCard)?.Detach();
            _repairHost.Child = next;
        }
        // WPF can coalesce Unloaded/Loaded when the user switches away and back in one frame.
        if (IsLoaded) next?.Attach();
        SizeRepairCard(((DockPanel)_repairHost.Parent).ActualHeight);
    }

    private void SizeRepairCard(double height)
    {
        if (_repairHost.Child is not null)
            _repairHost.MaxHeight = Math.Max(64, height * (_activeThread.Messages.Count == 0 ? 1 : .45));
    }

    private void ReplaceDiagnosticPreview(ILauncherRepairSession? next)
    {
        if (_diagnosticRepair is IDisposable previous && !ReferenceEquals(previous, next)) previous.Dispose();
        _diagnosticRepair = next;
    }

    private void ReleaseRepair(AgentChatThreadRecord thread)
    {
        _savedRepairDrafts.Remove(thread);
        if (!_repairCards.TryGetValue(thread, out var card)) return;
        _repairCards.Remove(thread);
        if (ReferenceEquals(_currentRepair, card.Session)) _currentRepair = null;
        card.Detach();
        (card.Session as IDisposable)?.Dispose();
    }

    private void ClearRepairs()
    {
        ReplaceDiagnosticPreview(null);
        _currentRepair = null;
        (_repairHost.Child as GlassDependencyRepairCard)?.Detach();
        _repairHost.Child = null;
        foreach (var thread in _threads) ReleaseRepair(thread);
        _repairCards.Clear();
        _savedRepairDrafts.Clear();
    }
}

/// <summary>Launcher-owned controls only. No action is inferred from a message or a tool response.</summary>
internal sealed class GlassDependencyRepairCard : Border
{
    private readonly GlassPageResources _resources;
    private readonly Func<bool> _active;
    private readonly Func<string, string, string, bool> _confirm;
    private readonly TextBlock _status = new();
    private readonly StackPanel _details = new();
    private readonly ScrollViewer _scroll;
    private readonly Button _toggle;
    private bool _attached, _working;
    internal ILauncherRepairSession Session { get; }

    internal GlassDependencyRepairCard(ILauncherRepairSession session, GlassPageResources resources,
        Func<bool> active, Func<string, string, string, bool> confirm)
    {
        Session = session;
        _resources = resources;
        _active = active;
        _confirm = confirm;
        Name = "DependencyRepair";
        Margin = new Thickness(2, 6, 6, 6);
        var panel = new DockPanel();
        var header = new DockPanel();
        _toggle = GlassControls.Command(LauncherText.Get("收起"), Toggle, size: GlassControls.Size.Inline);
        DockPanel.SetDock(_toggle, Dock.Right);
        header.Children.Add(_toggle);
        header.Children.Add(GlassHeroCard.Chip(_status, accent: true));
        var name = resources.Text(LauncherText.Format("修复 · {0}", session.Snapshot.InstanceName));
        name.ToolTip = name.Text;
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.FontWeight = FontWeights.SemiBold;
        name.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(name);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        _scroll = new ScrollViewer { Content = _details, Style = resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(_scroll);
        var surface = new GlassSurface { Child = panel, Padding = new Thickness(14, 10, 12, 10),
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(.8), BlurRadius = 24,
            TintOpacity = 1, HighlightOpacity = 0 };
        surface.SetResourceReference(BackgroundProperty, "GlassPresentationDialogFill");
        surface.SetResourceReference(BorderBrushProperty, "GlassPresentationEdge");
        Child = surface;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    internal void Attach()
    {
        if (_attached || Parent is null || !_active()) return;
        _attached = true;
        Session.Changed += OnChanged;
        Refresh();
    }

    internal void Detach()
    {
        if (!_attached) return;
        _attached = false;
        Session.Changed -= OnChanged;
    }

    private void OnChanged()
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.InvokeAsync(() => { if (_attached && _active()) Refresh(); });
    }

    private void Toggle()
    {
        bool open = _scroll.Visibility == Visibility.Collapsed;
        _scroll.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _toggle.Content = LauncherText.Get(open ? "收起" : "展开记录");
    }

    private void Refresh()
    {
        var state = Session.Snapshot;
        _status.Text = LauncherText.Get(state.Stage switch {
            RepairStage.Ready => "启动失败", RepairStage.Planning => "正在检查依赖",
            RepairStage.Preview => "待确认方案", RepairStage.Applying => "正在修复与复查",
            RepairStage.Verified => "依赖已通过", RepairStage.Unresolved => "依赖未通过",
            RepairStage.Starting => "正在启动游戏", RepairStage.ProcessStarted => "游戏进程已启动",
            RepairStage.InGame => "已确认进入游戏", RepairStage.Undone => "已撤销",
            _ => "修复已暂停"
        });
        AutomationProperties.SetName(this, LauncherText.Format("修复 · {0}", state.InstanceName) + " · " + _status.Text);
        _details.Children.Clear();
        if (state.Stage is RepairStage.Verified or RepairStage.Starting or RepairStage.ProcessStarted or RepairStage.InGame) {
            var steps = new WrapPanel { Name = "RepairMilestones", Margin = new Thickness(0, 0, 0, 4) };
            void Step(string caption, bool complete)
            {
                var chip = GlassHeroCard.Chip((complete ? "✓  " : "○  ") + LauncherText.Get(caption), accent: complete);
                chip.Margin = new Thickness(0, 0, 6, 3);
                steps.Children.Add(chip);
            }
            Step("依赖复查", true);
            Step("游戏进程", state.Stage is RepairStage.ProcessStarted or RepairStage.InGame);
            Step("手动确认", state.Stage == RepairStage.InGame);
            _details.Children.Add(steps);
        }
        _details.Children.Add(_resources.Note(LauncherText.Format("判断依据：{0}", state.Evidence), 12.5));
        if (!string.IsNullOrWhiteSpace(state.Message)) {
            var message = _resources.Text(LauncherText.Get(state.Message));
            message.TextWrapping = TextWrapping.Wrap;
            message.Margin = new Thickness(0, 5, 6, 0);
            _details.Children.Add(message);
        }
        if (!string.IsNullOrWhiteSpace(state.PlanId)) {
            var id = _resources.Note(LauncherText.Format("方案编号 · {0}", state.PlanId), 12);
            id.Margin = new Thickness(0, 8, 0, 2);
            _details.Children.Add(id);
        }
        if (state.Changes is { Count: > 0 } files) {
            var lines = new StackPanel();
            foreach (var file in files) {
                var line = _resources.Text("•  " + file);
                line.FontSize = 13;
                line.TextWrapping = TextWrapping.Wrap;
                line.Margin = new Thickness(0, 2, 0, 2);
                lines.Children.Add(line);
            }
            var box = new Border { Child = lines, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 4, 6, 6) };
            box.SetResourceReference(BackgroundProperty, "GlassPresentationField");
            _details.Children.Add(box);
            if (state.Stage == RepairStage.Preview || state.CanUndo)
                _details.Children.Add(_resources.Note(LauncherText.Get("撤销仅涉及本次修复改动的文件。若文件后来有变化，启动器会先暂停。"), 12));
        }
        var buttons = new WrapPanel { IsEnabled = !_working };
        void Add(string name, string label, Func<Task> action, bool undo = false)
        {
            var button = GlassControls.Command(LauncherText.Get(label),
                tone: undo ? GlassControls.Tone.Caution : GlassControls.Tone.Primary, size: GlassControls.Size.Compact);
            button.Name = name;
            button.Margin = new Thickness(0, 8, 8, 0);
            button.Click += async (_, _) => await RunAsync(state, action);
            buttons.Children.Add(button);
        }
        if (!state.CanUndo && state.Stage is (RepairStage.Ready or RepairStage.Failed or RepairStage.Unresolved or RepairStage.Undone))
            Add("PreviewRepair", "预览修复方案", () => Session.PreviewAsync(CancellationToken.None));
        if (!string.IsNullOrWhiteSpace(state.PlanId)) {
            string id = state.PlanId;
            if (state.Stage == RepairStage.Preview && state.Changes is { Count: > 0 })
                Add("ApplyRepair", "确认修复", () => ConfirmAsync(state, id, undo: false));
            if (state.Stage == RepairStage.Verified && state.CanRetry)
                Add("RetryGame", "重新启动游戏", () => Session.RelaunchAsync(id, CancellationToken.None));
            if (state.Stage == RepairStage.ProcessStarted)
                Add("ConfirmInGame", "我已进入游戏", () => { Session.ConfirmInGame(id); return Task.CompletedTask; });
            if (state.CanUndo)
                Add("UndoRepair", "撤销本次修复", () => ConfirmAsync(state, id, undo: true), undo: true);
        }
        _details.Children.Add(buttons);
    }

    private bool StillCurrent(RepairSnapshot shown)
    {
        if (!_attached || !IsVisible || !_active()) return false;
        var now = Session.Snapshot;
        return now.Stage == shown.Stage && now.PlanId == shown.PlanId && now.InstanceName == shown.InstanceName &&
            now.CanUndo == shown.CanUndo && now.CanRetry == shown.CanRetry &&
            (now.Changes ?? []).SequenceEqual(shown.Changes ?? [], StringComparer.Ordinal);
    }

    private async Task ConfirmAsync(RepairSnapshot state, string id, bool undo)
    {
        string body = LauncherText.Format("实例「{0}」 · 方案 {1}", state.InstanceName, id) + "\n\n" +
            string.Join("\n", state.Changes ?? []) + "\n\n" + LauncherText.Get(undo
                ? "将核对并撤销本次改动。后续修改过的文件不会被覆盖。"
                : "确认后将检查实例锁、文件和还原点，再执行以上改动并复查依赖。");
        if (!_confirm(body, LauncherText.Get(undo ? "撤销本次修复" : "确认修复"),
            LauncherText.Get(undo ? "确认撤销" : "执行修复")) || !StillCurrent(state)) return;
        if (undo) await Session.UndoAsync(id, CancellationToken.None);
        else await Session.ApplyAsync(id, CancellationToken.None);
    }

    private async Task RunAsync(RepairSnapshot state, Func<Task> action)
    {
        if (_working || !StillCurrent(state)) return;
        _working = true;
        _details.IsEnabled = false;
        bool failed = false;
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error) {
            MeloongCore.Logger.Warn(error, "LivingAgent dependency repair");
            failed = true;
        }
        finally {
            if (Dispatcher.CheckAccess()) Finish();
            else if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.InvokeAsync(Finish);
        }

        void Finish()
        {
            _working = false;
            _details.IsEnabled = true;
            if (!_attached || !_active()) return;
            Refresh();
            if (failed) AgentUi.Hint(LauncherText.Get("操作未完成，请检查修复记录。"), ModMain.HintType.Red);
        }
    }
}
