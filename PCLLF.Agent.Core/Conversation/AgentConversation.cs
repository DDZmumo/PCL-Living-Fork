// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.AI;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Runtime;

namespace PCLLF.Agent.Core.Conversation;

public enum AgentChange
{
    Snapshot, History, Selection, Cleared, Busy, Queue, Queued, ReplyStarted, ReplyFinished,
    EmptyReplyRemoved, Output, Usage, Approval, Configuration
}

public readonly record struct AgentConversationChange(
    long Version, AgentChange Kind, string? ThreadId, Guid? TurnId,
    AgentChatMessageRecord? Message = null, int FirstMessage = -1);

/// <summary>
/// One conversation engine per host. Input and rendering callbacks run on the host context.
/// The service continues reading the stream with no views attached. A new observer receives the
/// current transcript, live answer, queue and pending decision before subsequent deltas.
/// </summary>
public sealed partial class AgentConversation : IDisposable
{
    private readonly AgentConfigurationStore _configuration;
    private readonly LauncherAgentChatHistoryStore _history;
    private readonly LauncherAgentHostBridges _bridges;
    private readonly Func<AgentProviderConfig, IChatClient>? _clientFactory;
    private readonly List<Observer> _observers = [];
    private long _version;
    private Guid? _turnId;
    private int _interactionCount;
    private bool _disposed;
    private bool _isBusy;
    private Task? _loadOperation;
    private bool _clearingHistory;
    private Task? _clearOperation;
    private AgentChatThreadRecord? _deletingThread;
    private int _historyVersion;
    private CancellationTokenSource? _titleCts;
    private readonly HashSet<string> _autoNamingThreads = new(StringComparer.OrdinalIgnoreCase);
    private List<AgentChatThreadRecord> _threads = new();
    private AgentChatThreadRecord _activeThread = null!;
    private readonly Dictionary<AgentChatThreadRecord, ILauncherRepairSession> _repairs = new();
    private readonly Dictionary<AgentChatThreadRecord, (string Text, AgentDraftAttachment[] Files)> _repairDrafts = new();
    private volatile ILauncherRepairSession? _currentRepair;

    public AgentConversation(AgentConfigurationStore configuration, LauncherAgentChatHistoryStore history,
        LauncherAgentHostBridges bridges,
        Func<AgentProviderConfig, IChatClient>? clientFactory = null)
    {
        _configuration = configuration;
        _history = history;
        _bridges = bridges;
        _clientFactory = clientFactory;
        _configuration.Changed += ConfigurationChanged;
    }

    public LauncherAgentChatHistoryStore History => _history;
    public IReadOnlyList<AgentChatThreadRecord> Threads => _threads;
    public AgentChatThreadRecord? ActiveThread => _activeThread;
    public ILauncherRepairSession? CurrentRepair => _currentRepair;
    public bool IsBusy => _isBusy;
    public bool IsClearingHistory => _clearingHistory;
    public bool IsDeleting => _deletingThread is not null;
    public bool ActiveHistoryChanging => _clearingHistory || StoppingClearedTurn ||
        (_deletingThread is not null && ReferenceEquals(_deletingThread, _activeThread));
    public bool BlocksSwitch => Volatile.Read(ref _interactionCount) != 0 || PendingApproval is not null;
    public bool ShowChat { get; set; }

    // A scroll fraction is meaningful only over the same paged transcript. Retain the
    // first materialized record while the reader is away from the live end of this thread.
    public int? ReadingStart { get; private set; }
    public void RememberReadingRange(AgentChatThreadRecord owner, int? first)
    {
        if (_disposed || !ReferenceEquals(_activeThread, owner)) return;
        ReadingStart = first is >= 0 && first < owner.Messages.Count ? first : null;
    }

    public AgentDraft Draft { get; } = new();
    public long Version => _version;
    public Guid? TurnId => _turnId;

    /// <summary>Native file dialogs and incomplete file reads cannot move to another owner.</summary>
    public IDisposable BeginInteraction()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Interlocked.Increment(ref _interactionCount);
        return new Interaction(this);
    }

    private sealed class Interaction(AgentConversation owner) : IDisposable
    {
        private AgentConversation? _owner = owner;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } source)
                Interlocked.Decrement(ref source._interactionCount);
        }
    }

    private sealed class Observer(AgentConversation owner, Action<AgentConversationChange> callback) : IDisposable
    {
        private Action<AgentConversationChange>? _callback = callback;
        private long _last = -1;

        public void Send(AgentConversationChange change)
        {
            if (_callback is null || change.Version <= _last) return;
            _last = change.Version;
            _callback(change);
        }

        public void Dispose()
        {
            _callback = null;
            owner._observers.Remove(this);
        }
    }

    public IDisposable Observe(Action<AgentConversationChange> callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);
        var observer = new Observer(this, callback);
        _observers.Add(observer);
        try { observer.Send(new(_version, AgentChange.Snapshot, _activeThread?.Id, _turnId, CurrentReply)); }
        catch { observer.Dispose(); throw; }
        return observer;
    }

    private void Publish(AgentChange kind, AgentChatMessageRecord? message = null, int first = -1)
    {
        if (_disposed) return;
        var change = new AgentConversationChange(++_version, kind, _activeThread?.Id, _turnId, message, first);
        foreach (var listener in _observers.ToArray())
        {
            try { listener.Send(change); }
            catch (Exception error)
            {
                // A broken visual must not abort the model stream or leak its payload into a log.
                MeloongCore.Logger.Warn($"LivingAgent 视图刷新失败（{error.GetType().Name}）");
            }
        }
    }

    private static void Notify(string text)
    {
        LauncherHints.Pending.Enqueue(new MainHintData<int> { Text = text, Log = true });
        LauncherHints.Signal();
    }

    private void ConfigurationChanged()
    {
        if (_disposed) return;
        var next = _configuration.Current;
        if (_gate != null) _gate.Mode = next.ApprovalMode;
        if (_runtimeConfig is { } active && !active.SameRuntime(next))
        {
            CancelActiveTurn();
            if (!_isBusy) InvalidateRuntime();
        }
        if (!next.Enabled) ShowChat = false;
        Publish(AgentChange.Configuration);
    }

    public Task LoadAsync() => _loadOperation ??= LoadHistoryAsync();

    private async Task LoadHistoryAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int version = _historyVersion;
        var history = await _history.LoadAllAsync();
        if (_disposed || version != _historyVersion) return;
        _threads = history;
        if (_threads.Count == 0) _threads.Add(new AgentChatThreadRecord());
        _activeThread = _threads[0];
        Publish(AgentChange.Selection);
    }

    public bool StartNewThread(bool clearDraft, ILauncherRepairSession? repair = null)
    {
        if (_disposed || _activeThread is null || ActiveHistoryChanging || _isBusy) return false;
        if (ReferenceEquals(repair, Draft.DiagnosticRepair)) Draft.DiagnosticRepair = null;
        if (clearDraft) Draft.Clear();
        InvalidateRuntime();
        if (_activeThread.Messages.Count > 0 || CurrentRepair is not null || _repairDrafts.ContainsKey(_activeThread))
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Insert(0, _activeThread);
        }
        if (repair is not null)
        {
            _activeThread.Title = LauncherText.Format("修复 · {0}", repair.Snapshot.InstanceName);
            _repairs.Add(_activeThread, repair);
        }
        _currentRepair = repair;
        ReadingStart = null;
        Publish(AgentChange.Selection);
        return true;
    }

    public bool SelectThread(AgentChatThreadRecord thread)
    {
        if (_disposed || ActiveHistoryChanging || _isBusy || thread == _deletingThread || !_threads.Contains(thread))
            return false;
        if (ReferenceEquals(_activeThread, thread)) return true;
        Select(thread);
        return true;
    }

    private void Select(AgentChatThreadRecord thread)
    {
        Draft.Clear();
        InvalidateRuntime();
        _activeThread = thread;
        ReadingStart = null;
        _currentRepair = RepairFor(thread);
        if (_repairDrafts.Remove(thread, out var saved))
        {
            Draft.Text = saved.Text;
            Draft.Files.AddRange(saved.Files);
        }
        Publish(AgentChange.Selection);
    }

    public ILauncherRepairSession? RepairFor(AgentChatThreadRecord thread) => _repairs.GetValueOrDefault(thread);

    public void SaveRepairDraft(string text)
    {
        if (_activeThread != null && (text.Length != 0 || Draft.Files.Count != 0))
            _repairDrafts[_activeThread] = (text, Draft.Files.ToArray());
    }

    private void ReleaseRepair(AgentChatThreadRecord thread)
    {
        _repairDrafts.Remove(thread);
        if (!_repairs.Remove(thread, out var repair)) return;
        if (ReferenceEquals(repair, _currentRepair)) _currentRepair = null;
        (repair as IDisposable)?.Dispose();
    }

    public async Task<bool> DeleteThreadAsync(AgentChatThreadRecord thread)
    {
        if (_disposed || _clearingHistory || _deletingThread != null || !_threads.Contains(thread)) return false;
        bool active = ReferenceEquals(_activeThread, thread);
        if (active && _isBusy) return false;
        _deletingThread = thread;
        try {
            if (!await _history.DeleteThreadAsync(thread.Id) || _disposed || !_threads.Remove(thread)) return false;
        } finally { _deletingThread = null; }
        _threadQueues.Remove(thread);
        ReleaseRepair(thread);
        if (_threads.Count == 0) _threads.Add(new AgentChatThreadRecord());
        if (active) Select(_threads[0]);
        else Publish(AgentChange.History);
        return true;
    }

    public Task ClearAllHistoryAsync() =>
        _clearOperation is { IsCompleted: false } ? _clearOperation : _clearOperation = ClearHistoryCoreAsync();

    private async Task ClearHistoryCoreAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _clearingHistory = true;
        try {
            CancelAutoNaming();
            if (_isBusy) CancelActiveTurn();
            // Wait for the archive, not the provider. A delayed completion cannot revive a cleared turn.
            await _history.ClearAllAsync();
            if (_disposed) return;
            _historyVersion++;
            _activeActions = null;
            _activityClock = null;
            _turnId = null;
            CurrentReply = null;
            Draft.CancelReview();
            foreach (var thread in _threads) ReleaseRepair(thread);
            _threadQueues.Clear();
            _injections.Clear();
            _threads.Clear();
            _activeThread = new AgentChatThreadRecord();
            ReadingStart = null;
            _threads.Add(_activeThread);
            _loadOperation = Task.CompletedTask;
            InvalidateRuntime();
            Publish(AgentChange.Cleared);
        } finally { _clearingHistory = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _configuration.Changed -= ConfigurationChanged;
        Interlocked.Exchange(ref _approvals, null)?.TryComplete();
        foreach (var observer in _observers.ToArray()) observer.Dispose();
        CancelAutoNaming();
        CancelActiveTurn();
        QueueInterruptedTurnOnClose();
        _isBusy = false;
        _activeActions = null;
        _activityClock = null;
        _turnId = null;
        CurrentReply = null;
        Draft.Clear();
        foreach (var thread in _threads) ReleaseRepair(thread);
        _threadQueues.Clear();
        _injections.Clear();
        InvalidateRuntime();
    }

    private void CancelAutoNaming()
    {
        try { _titleCts?.Cancel(); } catch { }
        _titleCts?.Dispose();
        _titleCts = null;
        _autoNamingThreads.Clear();
    }

    private async Task TryAutoNameThreadAsync(
        AgentChatThreadRecord thread,
        string userText,
        IReadOnlyList<AgentChatAttachmentRecord> attachments,
        string assistantReply,
        LauncherAgentConfig cfg)
    {
        if (_disposed || _clearingHistory || thread.TitleAutoNamed || !_autoNamingThreads.Add(thread.Id)) return;
        _titleCts ??= new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_titleCts.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            IReadOnlyList<string> names = attachments.Count > 0
                ? attachments.Select(a => a.Name).ToList()
                : Array.Empty<string>();
            string? title = await Task.Run(
                () => PclAgentRuntime.GenerateConversationTitleAsync(
                    cfg.ToProviderConfig(),
                    userText,
                    names,
                    assistantReply,
                    linked.Token),
                linked.Token);
            if (_disposed || _clearingHistory || linked.IsCancellationRequested || thread == _deletingThread ||
                string.IsNullOrWhiteSpace(title) || !_threads.Contains(thread))
                return;
            thread.Title = title;
            thread.TitleAutoNamed = true;
            Publish(AgentChange.History);
            // Naming may finish after a newer reply. Do not replace messages or reorder threads.
            await _history.SaveTitleAsync(thread);
        }
        catch
        {
            // Keep the clean instant fallback title if the provider rejects or times out on title generation.
        }
        finally
        {
            _autoNamingThreads.Remove(thread.Id);
        }
    }

    private void StageToolProgress()
    {
        // The exit thread may be about to kill the process. Give it a detached
        // public tool summary now, without requiring a callback into WPF on exit.
        if (!TurnDiscarded && !_clearingHistory && _activeActions is { Steps.Count: > 0 } && _activityClock != null)
            _history.StageInterruptedTurn(_activeThread, _activityClock.ElapsedMilliseconds, _interruptedStatus);
    }

    private void QueueInterruptedTurnOnClose()
    {
        // Only a host shutdown marks the final reply interrupted. Never archive unsent input.
        if (_activeActions is { } actions && _activeThread.Messages.LastOrDefault() is { Role: "assistant" } reply) {
            actions.Finish(_activityClock?.ElapsedMilliseconds ?? 0);
            if (string.IsNullOrEmpty(reply.Text)) reply.Text = LauncherText.Get("（已停止生成）");
            _ = _history.SaveThreadAsync(_activeThread);
        }
    }
}
