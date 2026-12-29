// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using MeloongCore;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using Instance = PCL.ModMinecraft.McInstance;

namespace PCL;

/// <summary>Report identity and launch identity are capabilities issued only by the launcher.</summary>
internal static partial class LauncherRepairService
{
    private static readonly ConditionalWeakTable<string, Session> Reports = new();
    private static readonly ConditionalWeakTable<ModLaunch.McLaunchOptions, Attempt> Launches = new();
    private sealed record Running(WeakReference<Session> Owner, string PlanId);
    private static readonly ConditionalWeakTable<Process, Running> Processes = new();

    internal static string BindReport(Instance instance, string detail, Process? process = null)
    {
        if (instance == null || string.IsNullOrWhiteSpace(detail)) return detail;
        // Equal reports may come from different instances. Do not modify the text, inject an ID
        // into the chat draft, use a mutable selected-instance fallback, or match by substring.
        string key = new(detail.AsSpan());
        string version = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.PathVersion));
        string game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.PathIndie));
        if (process != null && Processes.TryGetValue(process, out var reference) &&
            reference.Owner.TryGetTarget(out var previous) && previous.Owns(version, game)) {
            previous.ReportFailure(reference.PlanId);
        }
        var target = new Target(instance, version, game);
        Reports.Add(key, new Session(instance.Name, version, game, target.PreviewAsync));
        return key;
    }

    internal static ILauncherRepairSession? ForReport(string text) =>
        !string.IsNullOrEmpty(text) && Reports.TryGetValue(text, out var session) ? session : null;

    private sealed record Attempt(Session Owner, string PlanId, TaskCompletionSource<bool> Started);

    internal static void ProcessStarted(ModLaunch.McLaunchOptions? options, Process? process)
    {
        if (options == null || process == null || !Launches.TryGetValue(options, out var attempt)) return;
        Processes.GetValue(process, _ => new Running(new WeakReference<Session>(attempt.Owner), attempt.PlanId));
        attempt.Started.TrySetResult(true);
    }

    internal sealed record Offer(string Evidence, string Message, IReadOnlyList<string> Changes,
        Func<CancellationToken, Task<Receipt>>? Apply = null);

    internal sealed record Receipt(bool Verified, string Message, Func<CancellationToken, Task> Undo,
        Func<Session, CancellationToken, Task<bool>> Launch, IDisposable Journal);

    // The session keeps the approved operation privately, with at most one outstanding
    // plan and one undo journal. A busy click or an obsolete plan id cannot execute it.
    internal sealed class Session : ILauncherRepairSession, IDisposable
    {
        private readonly string _version, _game;
        private readonly Func<CancellationToken, Task<Offer>> _preview;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly object _gate = new();
        private Offer? _offer;
        private Receipt? _receipt;
        private volatile RepairSnapshot _state;
        private bool _disposed, _busy, _failedAgain;
        public RepairSnapshot Snapshot => _state;
        public event Action? Changed;

        internal Session(string name, string version, string game, Func<CancellationToken, Task<Offer>> preview) {
            _version = version;
            _game = game;
            _preview = preview;
            _state = new RepairSnapshot(name, LauncherText.Get("本次启动的实例 · 尚未检查本地模组声明"),
                RepairStage.Ready, LauncherText.Get("先检查已禁用的前置。需要联网查询时会单独询问。"));
        }

        internal bool Owns(string version, string game) =>
            string.Equals(_version, version, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_game, game, StringComparison.OrdinalIgnoreCase);

        private void Publish(RepairSnapshot next) {
            lock (_gate) {
                if (_disposed) return;
                if (_failedAgain && next.Stage is RepairStage.Starting or RepairStage.ProcessStarted or RepairStage.InGame)
                    next = Failure(next);
                _state = next;
            }
            try { Changed?.Invoke(); }
            catch (Exception error) { Logger.Warn(error, "刷新模组修复记录失败", LogBehavior.None); }
        }

        private static RepairSnapshot Failure(RepairSnapshot state) => state with {
            Stage = RepairStage.Failed, CanRetry = false, CanUndo = true,
            Message = LauncherText.Get("游戏再次报错。请查看这次的新报告，未自动重试。也可以撤销本次修复。")
        };

        internal void ReportFailure(string id) {
            RepairSnapshot current;
            lock (_gate) {
                if (_disposed || _state.PlanId != id || _state.Stage is not (RepairStage.Starting or RepairStage.ProcessStarted or RepairStage.InGame)) return;
                _failedAgain = true;
                current = _state;
            }
            Publish(Failure(current));
        }

        private async Task RunAsync(Func<RepairSnapshot, bool> allowed, RepairStage stage, string message,
            Func<RepairSnapshot, CancellationToken, Task> action, CancellationToken token)
        {
            RepairSnapshot prior;
            lock (_gate) {
                prior = _state;
                if (_disposed || _busy || !allowed(prior)) return;
                _busy = true;
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            try {
                Publish(prior with { Stage = stage, CanRetry = false, CanUndo = false, Message = message });
                linked.Token.ThrowIfCancellationRequested();
                await action(prior, linked.Token).ConfigureAwait(false);
            } catch (Exception error) {
                if (error is not OperationCanceledException) Logger.Warn(error, "LivingAgent 依赖修复已暂停", LogBehavior.None);
                string reason = error is OperationCanceledException ? LauncherText.Get("操作已取消。") :
                    error is IOException or InvalidOperationException ? error.Message :
                    LauncherText.Get("未能完成操作，请检查本地日志和当前实例状态。");
                Publish(prior with { Stage = RepairStage.Failed, Message = reason, CanRetry = false, CanUndo = _receipt != null });
            } finally {
                lock (_gate) { _busy = false; if (_disposed) Release(); }
            }
        }

        public Task PreviewAsync(CancellationToken token) => RunAsync(
            s => _receipt == null && s.Stage is (RepairStage.Ready or RepairStage.Failed or RepairStage.Unresolved or RepairStage.Preview or RepairStage.Undone),
            RepairStage.Planning, LauncherText.Get("正在核对当前实例的本地模组…"), async (prior, ct) => {
                _offer = null;
                var offer = await _preview(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                bool ready = offer.Apply != null && offer.Changes.Count != 0;
                _offer = ready ? offer : null;
                Publish(new RepairSnapshot(prior.InstanceName, offer.Evidence, ready ? RepairStage.Preview : RepairStage.Unresolved,
                    offer.Message, ready ? Guid.NewGuid().ToString("N")[..12] : null, Array.AsReadOnly(offer.Changes.ToArray())));
            }, token);

        public Task ApplyAsync(string id, CancellationToken token) => RunAsync(
            s => s.Stage == RepairStage.Preview && s.PlanId == id && _offer?.Apply != null && _receipt == null,
            RepairStage.Applying, LauncherText.Get("正在核验文件、创建还原点并应用已确认的改动…"), async (prior, ct) => {
                var apply = _offer!.Apply!;
                _offer = null;
                var receipt = await apply(ct).ConfigureAwait(false);
                _receipt = receipt;
                Publish(prior with { Stage = receipt.Verified ? RepairStage.Verified : RepairStage.Unresolved,
                    Message = receipt.Message, CanUndo = true, CanRetry = receipt.Verified });
            }, token);

        public Task UndoAsync(string id, CancellationToken token) => RunAsync(
            s => s.CanUndo && s.PlanId == id && _receipt != null,
            RepairStage.Applying, LauncherText.Get("正在核对修复后的文件并撤销改动…"), async (prior, ct) => {
                await _receipt!.Undo(ct).ConfigureAwait(false);
                _receipt.Journal.Dispose();
                _receipt = null;
                _failedAgain = false;
                Publish(prior with { Stage = RepairStage.Undone, CanUndo = false, CanRetry = false,
                    Message = LauncherText.Get("已撤销本次修复。其他模组、配置和存档保持不变。") });
            }, token);

        public Task RelaunchAsync(string id, CancellationToken token) => RunAsync(
            s => s.Stage == RepairStage.Verified && s.CanRetry && s.PlanId == id && _receipt != null,
            RepairStage.Starting, LauncherText.Get("已通过依赖复查，正在等待游戏进程启动…"), async (prior, ct) => {
                bool started = await _receipt!.Launch(this, ct).ConfigureAwait(false);
                Publish(prior with { Stage = started ? RepairStage.ProcessStarted : RepairStage.Failed,
                    CanRetry = false, CanUndo = true, Message = started
                        ? LauncherText.Get("游戏进程已启动。进入游戏后请手动确认。")
                        : LauncherText.Get("未确认游戏进程启动。请查看本次启动日志，未自动重试。") });
            }, token);

        public void ConfirmInGame(string id) {
            RepairSnapshot current;
            lock (_gate) {
                current = _state;
                if (_disposed || _busy || current.Stage != RepairStage.ProcessStarted || current.PlanId != id) return;
            }
            Publish(current with { Stage = RepairStage.InGame, Message = LauncherText.Get("已由你确认进入游戏。") });
        }

        private void Release() { _receipt?.Journal.Dispose(); _receipt = null; _offer = null; _lifetime.Dispose(); }
        public void Dispose() {
            lock (_gate) {
                if (_disposed) return;
                _disposed = true;
                Changed = null;
                _lifetime.Cancel();
                if (!_busy) Release();
            }
        }
    }
}
