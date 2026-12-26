// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Concurrent;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS;

public struct MainHintData<TKind> {
    public string Text;
    public TKind Type;
    public bool Log;
    internal int Failures;
    internal long RetryAt;
}

// Both shells reference the same Core assembly. Keep only text and tone here, never a window.
public static class LauncherHints {
    public static readonly ConcurrentQueue<MainHintData<int>> Pending = new();
    private static Action? wake;
    private static volatile bool incoming;
    public static void Activate(Action signal) {
        Volatile.Write(ref wake, signal);
        if (!Pending.IsEmpty) signal();
    }
    public static void Deactivate(Action signal) => Interlocked.CompareExchange(ref wake, null, signal);
    public static bool IsActive(Action signal) => ReferenceEquals(Volatile.Read(ref wake), signal);
    public static void Signal() {
        incoming = true;
        Volatile.Read(ref wake)?.Invoke();
    }
    public static bool Ready => Pending.TryPeek(out var hint) && (incoming || hint.RetryAt <= Environment.TickCount64);

    public static void Drain<TKind>(ConcurrentQueue<MainHintData<TKind>> queue,
        Func<MainHintData<TKind>, bool> deliver, long now) {
        if (ReferenceEquals(queue, Pending)) incoming = false;
        if (queue.IsEmpty) return;
        // At most one attempt per item per tick. A bad item goes behind the rest.
        int budget = Math.Min(queue.Count, 32);
        while (budget-- > 0 && queue.TryDequeue(out var hint)) {
            if (hint.RetryAt > now) { queue.Enqueue(hint); continue; }
            bool delivered = false;
            try {
                hint.Text = StringExtensions.ReplaceLineEndings(hint.Text, " ", mergeMultiple: true);
                delivered = deliver(hint);
            } catch (Exception error) {
                if (hint.Failures == 0) Logger.Info(error, "显示弹出提示失败，稍后重试");
            }
            if (delivered) {
                if (hint.Log) Logger.Info($"弹出提示：{hint.Text}");
                continue;
            }
            if (++hint.Failures >= 5) {
                if (hint.Log) Logger.Info($"提示未能显示：{hint.Text}");
                continue;
            }
            hint.RetryAt = now + (250L << (hint.Failures - 1));
            queue.Enqueue(hint);
        }
    }
}
