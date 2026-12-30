// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using PCLCS.Applications;
using PCLCS.Platform;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Conversation;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Agent.Tests;

internal static partial class AgentCoreTestSuites
{
    public static async Task CheckConversationHandoffAsync()
    {
        string root = CreateTempDirectory("agent-handoff");
        try {
            var launcher = new LauncherSession();
            var model = new HandoffModel();
            var protection = new MemoryProtection();
            var platform = new TestPlatform();
            var modern = new PreviewCounter();
            var classic = new PreviewCounter();
            var active = LauncherShellKind.GlassWorkbench;
            int clients = 0;
            using var service = (AgentApplicationSession)launcher.GetOrCreateAgent(() => new AgentApplicationSession(
                root, protection, () => "fixture", platform, () => active,
                _ => { clients++; return model; }));
            Assert.True(ReferenceEquals(service, launcher.GetOrCreateAgent(() => throw new InvalidOperationException())),
                "A second shell created another agent.");
            LauncherAgentHostBridges Provider(LauncherShellKind kind, PreviewCounter preview) => new() {
                Workspace = new FakeWorkspaceBridge(root, root, null, null),
                Accounts = new FakeAccountBridge(), Settings = new FakeSettingsBridge(kind),
                Diagnostics = new FakeDiagnosticsBridge(root, root, "fixture"),
                WorldPreview = preview, Platform = platform, RepairHost = preview
            };
            service.Register(Provider(LauncherShellKind.GlassWorkbench, modern));
            service.Configuration.Save(new LauncherAgentConfig {
                Enabled = true, ModelId = "fixture", BaseUrl = "https://example.invalid/v1",
                ApiKey = "fixture-model-key", EnableAgentSkills = false
            });
            string config = Path.Combine(root, "agent-config.json");
            Assert.False(File.ReadAllText(config).Contains("fixture-model-key"), "A saved model key escaped credential protection.");
            Assert.True(service.Configuration.LoadFromFile(config).ApiKey == "fixture-model-key", "Model key failed to round-trip.");
            var chat = service.Conversation;
            await Task.WhenAll(chat.LoadAsync(), chat.LoadAsync());
            Assert.Equal(1, chat.Threads.Count, "Two pages loaded separate empty threads.");
            using (chat.BeginInteraction()) Assert.True(service.BlocksSwitch, "A nontransferable editor did not block switching.");
            Assert.False(service.BlocksSwitch, "A closed editor prevented switching.");

            int sourceChanges = 0;
            var firstChunk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = chat.Observe(change => {
                sourceChanges++;
                if (change.Kind == AgentChange.Output && chat.ActiveActions?.PeekVisibleText() == "before ")
                    firstChunk.TrySetResult();
            });
            static AgentQueuedInput Input(string caption) => new(caption, new ChatMessage(ChatRole.User, caption));
            var turn = chat.SendAsync(Input("first"));
            await Task.WhenAll(firstChunk.Task, model.Paused.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(service.IsBusy && !service.BlocksSwitch, "A normal stream blocked handoff.");
            var identity = chat.ModelSession;
            Guid requestId = chat.TurnId ?? throw new InvalidOperationException("A live turn had no identity.");
            var current = chat.CurrentReply;
            chat.RememberReadingRange(chat.ActiveThread!, 0);
            await chat.SendAsync(Input("queued"));
            chat.Draft.Text = "private unsent text";
            chat.Draft.Files.Add(new AgentDraftAttachment("note.txt", "private attachment", false));
            service.Register(Provider(LauncherShellKind.Classic, classic));
            Assert.True(ReferenceEquals(modern, service.RepairHost), "Preparing a candidate stole a repair dialog.");
            source.Dispose();
            int detachedAt = sourceChanges;
            for (int i = 0; i < 40; i++)
            {
                active = i % 2 == 0 ? LauncherShellKind.Classic : LauncherShellKind.GlassWorkbench;
                var snapshots = new List<AgentConversationChange>();
                using var replacement = chat.Observe(snapshots.Add);
                Assert.True(snapshots is [{ Kind: AgentChange.Snapshot }] && snapshots[0].Version == chat.Version &&
                    snapshots[0].TurnId == requestId && snapshots[0].ThreadId == chat.ActiveThread?.Id &&
                    ReferenceEquals(snapshots[0].Message, current),
                    "Reattachment produced an extra event or stale version.");
                Assert.True(ReferenceEquals(identity, chat.ModelSession) && ReferenceEquals(current, chat.CurrentReply) &&
                    chat.ActiveActions?.PeekVisibleText() == "before " && chat.Queue.Count == 1 && chat.Threads.Count == 1 && chat.ReadingStart == 0,
                    "A replacement lost the stream, queue or active conversation.");
            }
            var released = DetachObserver(chat);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(released.IsAlive, "A disposed observer was retained by the conversation.");

            // Leave a real gap with no subscribed view through completion of the first reply.
            active = LauncherShellKind.Classic;
            model.Resume.SetResult();
            await model.BeforeApproval.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(ReferenceEquals(classic, service.RepairHost), "A repair still addressed the old shell.");
            Assert.True(chat.TurnId != null && chat.TurnId != requestId, "The queued reply reused the wrong request identity.");
            Assert.True(ReferenceEquals(identity, chat.ModelSession) && classic.Opens == 1 && modern.Opens == 0,
                "A tool used the old bridge or ran more than once.");
            Assert.True(chat.ActiveThread!.Messages[1].Text == "before after" && chat.Queue.Count == 0 && chat.ReadingStart == null &&
                chat.Draft.Text == "private unsent text" && chat.Draft.Files.Single().Text == "private attachment",
                "Streaming without an observer lost a reply, draft or queued input.");
            var versions = new List<long>();
            var approval = new TaskCompletionSource<AgentApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var observer = chat.Observe(change => {
                versions.Add(change.Version);
                if (change.Kind == AgentChange.Approval && chat.PendingApproval is { } request) approval.TrySetResult(request);
            });
            model.RequestApproval.SetResult();
            var decision = await approval.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(service.BlocksSwitch && !turn.IsCompleted, "A pending decision was silently approved.");
            Assert.False(chat.ResolveApproval(decision with { }, AgentApprovalOutcome.ApprovedOnce),
                "A stale card approved a different operation.");
            Assert.True(chat.ResolveApproval(decision, AgentApprovalOutcome.Denied), "Current denial was not delivered.");
            Assert.False(chat.ResolveApproval(decision, AgentApprovalOutcome.ApprovedOnce), "Approval could be delivered twice.");
            await turn.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(!service.IsBusy && !service.BlocksSwitch && clients == 1 && model.Calls.Count == 4 &&
                model.Calls.First().Where(message => message is "first" or "queued").SequenceEqual(["first"]) &&
                model.Calls.Skip(1).All(messages =>
                    messages.Where(message => message is "first" or "queued").SequenceEqual(["first", "queued"])),
                "Replacement reran model requests or failed to release the turn.");
            Assert.True(sourceChanges == detachedAt && versions.SequenceEqual(versions.Order().Distinct()),
                "A disposed observer was notified or the active observer saw duplicate versions.");
            var transcript = (await chat.History.LoadAllAsync()).Single();
            Assert.True(transcript.Messages.Select(m => m.Text).SequenceEqual(["first", "before after", "queued", "done"]),
                "The final archive contains a partial or replayed response.");
            Assert.False(System.Text.Json.JsonSerializer.Serialize(transcript).Contains("private"),
                "Unsent input entered the archive.");

            var repair = new RepairProbe();
            var report = service.Repairs.Bind("same", repair);
            using (var process = new System.Diagnostics.Process())
            {
                service.Repairs.Started(process, repair, "plan");
                active = LauncherShellKind.GlassWorkbench;
                Assert.True(ReferenceEquals(repair, service.Repairs.ForReport(report)) &&
                    service.Repairs.ForReport(new string(report.AsSpan())) is null,
                    "A handoff lost a report identity or accepted copied model text.");
                service.Repairs.Failed(process, "unrelated", "game");
                Assert.Equal(0, repair.Failures, "A game from another instance invalidated a repair.");
                service.Repairs.Failed(process, "version", "game");
                Assert.Equal(1, repair.Failures, "The original process could not report a failure to its new host.");
            }
            var delayed = chat.SendAsync(Input("discard"));
            await model.Late.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await chat.ClearAllHistoryAsync();
            Assert.True(chat.ActiveThread!.Messages.Count == 0 && chat.StoppingClearedTurn,
                "A slow provider retained deleted history on screen.");
            model.ReleaseLate.SetResult();
            await delayed.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True((await chat.History.LoadAllAsync()).Count == 0 && chat.Draft.Files.Count == 1 &&
                chat.Draft.Text == "private unsent text" && !service.IsBusy,
                "A late response recreated history or consumed an unsent attachment.");
            chat.SaveRepairDraft(chat.Draft.Text);
            var previousThread = chat.ActiveThread!;
            Assert.True(chat.StartNewThread(clearDraft: true, repair), "Could not create a local repair conversation.");
            var repairThread = chat.ActiveThread!;
            active = LauncherShellKind.Classic;
            Assert.True(ReferenceEquals(repair, chat.CurrentRepair) && chat.Draft.Files.Count == 0 &&
                chat.SelectThread(previousThread) && chat.Draft.Files.Count == 1 && chat.Draft.Text == "private unsent text" &&
                chat.SelectThread(repairThread) && repair.Disposals == 0,
                "A repair leaked attachments, lost a draft, or disposed the original capability during reattachment.");
            await chat.ClearAllHistoryAsync();
            Assert.True(repair.Disposals == 1 && chat.CurrentRepair == null, "Clearing history retained a live repair.");
            service.Dispose();
            Assert.True(platform.Disposals == 1 && chat.Draft.Files.Count == 0, "Host shutdown leaked platform resources or drafts.");
        } finally { TryDeleteDir(root); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DetachObserver(AgentConversation chat)
    {
        var listener = new List<AgentConversationChange>();
        using var subscription = chat.Observe(listener.Add);
        return new WeakReference(listener);
    }

    private sealed class RepairProbe : ITrackedLauncherRepair, IDisposable
    {
        public int Failures, Disposals;
        public RepairSnapshot Snapshot => new("instance", "", RepairStage.Ready, "");
        public event Action? Changed { add { } remove { } }
        public bool Owns(string version, string game) => version == "version" && game == "game";
        public void ReportFailure(string planId) { if (planId == "plan") Failures++; }
        public void Dispose() => Disposals++;
        public Task PreviewAsync(CancellationToken token) => throw new NotSupportedException();
        public Task ApplyAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task UndoAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task RelaunchAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public void ConfirmInGame(string id) => throw new NotSupportedException();
    }

    // Only random handles are written to this temporary archive. No operating-system credentials are touched.
    private sealed class MemoryProtection : IUserCredentialProtection
    {
        private readonly ConcurrentDictionary<Guid, (byte[] Bytes, byte[] Purpose)> _entries = new();
        public byte[] Protect(byte[] plain, byte[] purpose)
        {
            var handle = Guid.NewGuid();
            _entries[handle] = (plain.ToArray(), purpose.ToArray());
            return handle.ToByteArray();
        }
        public byte[] Unprotect(byte[] protectedBytes, byte[] purpose)
        {
            var value = _entries[new Guid(protectedBytes)];
            if (!value.Purpose.SequenceEqual(purpose)) throw new InvalidDataException();
            return value.Bytes.ToArray();
        }
    }

    private sealed class TestPlatform : ISystemPlatformBridge, IDisposable
    {
        public int Disposals;
        public void Dispose() => Disposals++;
        public Task<SystemHardwareSnapshot> GetSystemInfoAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<bool> OpenPathInExplorerAsync(string path, CancellationToken token) => throw new NotSupportedException();
        public Task<string?> ReadClipboardTextAsync(CancellationToken token) => throw new NotSupportedException();
        public Task WriteClipboardTextAsync(string text, CancellationToken token) => throw new NotSupportedException();
        public void TrackChildProcess(System.Diagnostics.Process process) => throw new NotSupportedException();
    }

    private sealed class PreviewCounter : IWorldPreviewBridge, ILauncherRepairHost
    {
        public void RequireWritable(string version, string game, string name) => throw new NotSupportedException();
        public Task<bool> ConfirmDownloadSearchAsync(CancellationToken token) => throw new NotSupportedException();
        public void RefreshWarnings() => throw new NotSupportedException();
        public Task<bool> RelaunchAsync(ITrackedLauncherRepair owner, string version, string game, CancellationToken token) =>
            throw new NotSupportedException();
        public int Opens;
        public Task<StructurePrediction?> FindAsync(WorldPreviewTarget query, string structure, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<bool> OpenAsync(WorldPreviewTarget query, CancellationToken token)
        {
            Opens++;
            return Task.FromResult(true);
        }
    }

    private sealed class HandoffModel : IChatClient
    {
        public readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource BeforeApproval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource RequestApproval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseLate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ConcurrentQueue<string[]> Calls = new();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Enqueue(messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text).ToArray());
            switch (Calls.Count) {
                case 1:
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "before ");
                    Paused.TrySetResult();
                    await Resume.Task.WaitAsync(cancellationToken);
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "after") { FinishReason = ChatFinishReason.Stop };
                    break;
                case 2:
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("preview", "world_open_preview",
                        new Dictionary<string, object?> { ["seed"] = "1", ["version"] = "1.21", ["x"] = 0, ["z"] = 0 })])
                        { FinishReason = ChatFinishReason.ToolCalls };
                    break;
                case 3:
                    BeforeApproval.TrySetResult();
                    await RequestApproval.Task.WaitAsync(cancellationToken);
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("offline", "account_switch",
                        new Dictionary<string, object?> { ["provider"] = "offline", ["accountIdentifier"] = "OfflineSteve" })])
                        { FinishReason = ChatFinishReason.ToolCalls };
                    break;
                case 4:
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "done") { FinishReason = ChatFinishReason.Stop };
                    break;
                default:
                    Late.TrySetResult();
                    await ReleaseLate.Task;
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "late") { FinishReason = ChatFinishReason.Stop };
                    break;
            }
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
