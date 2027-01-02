// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Diagnostics;

namespace PCLCS.Applications;

public sealed record GameProcessResult(int ProcessId, int ExitCode, bool Ready);

/// <summary>Borrowed output from one pipe. The two pipes may report concurrently.
/// An empty span marks EOF. A sink must redact credentials before displaying or retaining text.</summary>
public delegate void GameOutputSink(bool standardError, ReadOnlySpan<char> text);

public static class GameProcessRunner {
    private const string AnimationReady = "Found animation info";

    public static bool IsReadyLine(string line) => new ReadyMarkers().Accept(line);

    private struct ReadyMarkers {
        private bool created, textures, atlas;
        internal bool Accept(string fragment) {
            created |= fragment.Contains("Created", StringComparison.Ordinal);
            textures |= fragment.Contains("textures", StringComparison.Ordinal);
            atlas |= fragment.Contains("-atlas", StringComparison.Ordinal);
            return created && textures && atlas || fragment.Contains(AnimationReady, StringComparison.Ordinal);
        }
    }

    public static Process Start(ProcessStartInfo start, Func<ProcessStartInfo, Process> create, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (start.UseShellExecute || !Directory.Exists(start.WorkingDirectory) || !Path.IsPathFullyQualified(start.FileName))
            throw new InvalidOperationException("游戏进程需要明确的可执行文件和工作目录。");
        return create(start) ?? throw new IOException("未能创建游戏进程。");
    }

    public static Task<GameProcessResult> RunAsync(LaunchLifetime lifetime, ProcessStartInfo start, CancellationToken token) =>
        RunAsync(lifetime, start, token, null);

    public static Task<GameProcessResult> RunAsync(LaunchLifetime lifetime, ProcessStartInfo start, CancellationToken token,
        GameOutputSink? output) => RunAsync(lifetime, start, token, output, null);

    public static async Task<GameProcessResult> RunAsync(LaunchLifetime lifetime, ProcessStartInfo start, CancellationToken token,
        GameOutputSink? output, Action<Process>? onCreated) {
        Process? game = null;
        MmcSessionProcessTree? tree = null;
        Task? inheritedPipes = null;
        int? gameExit = null;
        int gameId = 0;
        void Terminate() {
            if (tree != null) tree.Terminate();
            else Stop(game!);
        }
        async Task WaitForGames() {
            await game!.WaitForExitAsync().ConfigureAwait(false);
            int code = game.ExitCode;
            if (tree != null) {
                // Only adopt a unique JVM with a live handle verified against this job.
                // Ownership of the group survives a relay that closes both log streams.
                while (true) {
                    using var successor = await LegacyJavaProcessGroup.WaitForSingleJavaOrEmptyAsync(tree).ConfigureAwait(false);
                    if (successor is null) break;
                    lifetime.Follow(gameId = successor.Id);
                    await successor.WaitForExitAsync().ConfigureAwait(false);
                    if (code == 0) code = successor.ExitCode;
                }
            }
            gameExit = code;
        }
        try {
            lifetime.CheckProcessStart(token);
            lifetime.Request?.Validate(new(lifetime.Target.Version, start.WorkingDirectory));
            if (!PathUtils.IsSame(start.WorkingDirectory, lifetime.Target.Game)) throw new IOException("工作目录与启动目标不匹配。");
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            game = Start(start, info => {
                lifetime.CheckProcessStart(token);
                if (!OperatingSystem.IsWindows()) return Process.Start(info)!;
                // Assign at creation. Attaching after Process.Start can miss a short-lived relay.
                tree = MmcSessionProcessTree.Start(info.FileName, info, redirectPipes: true,
                    validateSuspendedProcess: _ => lifetime.CheckProcessStart(token),
                    allowRawArguments: true, directPipes: true);
                return tree.EntryProcess;
            }, token);
            lifetime.Created(gameId = game.Id);
            onCreated?.Invoke(game);
            var result = await ObserveAsync(lifetime, game, WaitForGames(), Terminate, token, tree?.DirectPipes,
                tree == null ? pending => inheritedPipes = pending : null, output).ConfigureAwait(false);
            return result with { ProcessId = gameId, ExitCode = gameExit!.Value };
        } finally {
            try {
                if (game != null) {
                    if (gameExit is null) {
                        Terminate();
                        await WaitForGames().ConfigureAwait(false);
                    }
                    if (inheritedPipes != null)
                        lifetime.DeferExitUntilPipeEof(game, inheritedPipes, gameExit!.Value);
                    else lifetime.Exited(gameExit!.Value, normal: !token.IsCancellationRequested);
                }
            } finally {
                tree?.Dispose();
                if (inheritedPipes is null) game?.Dispose();
                lifetime.EndLaunch();
            }
        }
    }

    // The managed host supplies its own verified wait and termination operations.
    // Neither the raw output nor an unbounded line is ever retained for the result.
    private static async Task<GameProcessResult> ObserveAsync(LaunchLifetime lifetime, Process game, Task exited,
        Action terminate, CancellationToken token, (StreamReader Output, StreamReader Error)? pipes = null,
        Action<Task>? deferInheritedPipes = null, GameOutputSink? output = null, MmcRunningSession? ownedPipes = null) {
        // Without an owned job, an orphan may still have an inherited pipe. Never
        // signal a guessed successor PID or the launcher's own Unix process group.
        TaskCompletionSource? stopping = deferInheritedPipes == null ? null : new(TaskCreationOptions.RunContinuationsAsynchronously);
        void StopObserved() {
            terminate();
            stopping?.TrySetResult();
        }
        lifetime.WatchProcessGroup(StopObserved, game);
        using var stop = token.Register(StopObserved);
        lifetime.ArmCancellation(StopObserved);
        int ready = 0;
        async Task Drain(StreamReader reader, bool error) {
            var sink = output;
            void Forward(ReadOnlySpan<char> text) {
                if (sink == null || token.IsCancellationRequested || stopping?.Task.IsCompleted == true) return;
                try { sink(error, text); }
                catch (Exception ex) {
                    // Losing a log consumer must never stop pipe drainage or kill the game.
                    sink = null;
                    Trace.TraceWarning("Game output observer: {0}", ex.GetType().Name);
                }
            }
            try {
                char[] buffer = new char[4096];
                var detector = new ReadinessDetector();
                int read;
                while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0) {
                    Forward(buffer.AsSpan(0, read));
                    if (Volatile.Read(ref ready) != 0 || token.IsCancellationRequested || stopping?.Task.IsCompleted == true ||
                        !detector.Append(buffer.AsSpan(0, read)))
                        continue;
                    if (Interlocked.Exchange(ref ready, 1) != 0) continue;
                    lifetime.Ready();
                    lifetime.EndLaunch();
                }
                Forward(default);
            } catch {
                // A child blocked on a failed pipe cannot finish while we await the other pipe.
                terminate();
                throw;
            }
        }
        // A managed wrapper owns both pipe readers before its JVM is discovered.
        // That JVM handle was not created with redirected Process.StandardOutput.
        Action<string?> Relay(bool error) {
            var sink = output;
            return line => {
                if (token.IsCancellationRequested) return;
                if (sink != null) {
                    try {
                        if (line is null) sink(error, []);
                        else {
                            if (line.Length != 0) sink(error, line);
                            sink(error, "\n");
                        }
                    } catch (Exception ex) {
                        sink = null;
                        Trace.TraceWarning("Game output observer: {0}", ex.GetType().Name);
                    }
                }
                if (line == null || Volatile.Read(ref ready) != 0 || !IsReadyLine(line) ||
                    Interlocked.Exchange(ref ready, 1) != 0) return;
                lifetime.Ready();
                lifetime.EndLaunch();
            };
        }
        Task drained;
        if (ownedPipes is { HasOwnedPipes: true }) {
            ownedPipes.BeginReadPipes(Relay(false), Relay(true));
            drained = ownedPipes.PipeDrainTask;
        } else drained = Task.WhenAll(Drain(pipes?.Output ?? game.StandardOutput, false), Drain(pipes?.Error ?? game.StandardError, true));
        if (stopping == null) await Task.WhenAll(exited, drained).ConfigureAwait(false);
        else {
            await exited.ConfigureAwait(false);
            // Give an ordinary stop time to deliver EOF. If an unowned successor
            // holds the pipes, detach only the caller's wait, never the readers.
            if (await Task.WhenAny(drained, stopping.Task).ConfigureAwait(false) != drained &&
                await Task.WhenAny(drained, Task.Delay(250)).ConfigureAwait(false) != drained) {
                deferInheritedPipes!(drained);
                throw new OperationCanceledException();
            }
            await drained.ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (lifetime.CancellationRequested) throw new OperationCanceledException();
        return new(game.Id, game.ExitCode, ready != 0);
    }

    internal sealed class ReadinessDetector {
        private string tail = "";
        private ReadyMarkers markers;
        internal bool Append(ReadOnlySpan<char> chunk) {
            while (!chunk.IsEmpty) {
                int end = chunk.IndexOfAny('\r', '\n');
                string line = string.Concat(tail.AsSpan(), end == -1 ? chunk : chunk[..end]);
                if (markers.Accept(line)) return true;
                if (end == -1) {
                    tail = line.Length > AnimationReady.Length ? line[^AnimationReady.Length..] : line;
                    break;
                }
                tail = "";
                markers = default;
                chunk = chunk[(end + 1)..];
            }
            return false;
        }
    }

    public static void Stop(Process process) {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    internal static async Task<GameProcessResult> MonitorManagedAsync(LauncherSession session, LaunchLifetime lifetime,
        MmcRunningSession running, CancellationToken token, GameOutputSink? output = null, Func<int>? afterVerifiedExit = null,
        Action<Process>? onCreated = null) {
        try {
            session.ManagedGames.Register(running, lifetime);
            onCreated?.Invoke(running.Process);
            return await ObserveAsync(lifetime, running.Process, running.WaitForExitAsync(),
                () => running.TerminateTree(), token, output: output, ownedPipes: running).ConfigureAwait(false);
        } finally {
            await SettleManagedAsync(session, lifetime, running, token, output, afterVerifiedExit).ConfigureAwait(false);
            running.Dispose();
        }
    }

    private static async Task SettleManagedAsync(LauncherSession session, LaunchLifetime lifetime, MmcRunningSession running,
        CancellationToken token, GameOutputSink? output, Func<int>? afterVerifiedExit) {
        var receipt = running.Receipt;
        MmcAdmissionLease Acquire() => MmcAdmissionGate.Acquire(receipt.CanonicalRoot, receipt.InstanceId, TimeSpan.FromSeconds(10));
        bool reported = false, postExitDone = false, drainSettled = false;
        // As in the WPF host, cancellation can suppress a command, never release an
        // unverified session. Keep the registry and instance lease until settlement.
        while (true) {
            try {
                if (!running.AreAllProcessesExited) running.TerminateTree();
                await running.WaitForExitAsync().ConfigureAwait(false);
                if (!drainSettled) {
                    // ObserveAsync already propagates a failed reader to its caller.
                    // Once the group has exited the terminal task cannot recover
                    // on retry. Still verify the receipt and release the reservation.
                    var drain = running.PipeDrainTask;
                    try { await drain.ConfigureAwait(false); }
                    catch (Exception error) when (drain.IsFaulted || drain.IsCanceled) {
                        Logger.Warn("MMC 游戏输出管道已停止 · " + error.GetType().Name);
                    }
                    drainSettled = true;
                }
                if (!postExitDone && !token.IsCancellationRequested && afterVerifiedExit != null) {
                    using (var lease = Acquire()) running.RecordVerifiedExit(lease);
                    // The hook runs outside admission after Exited.record and is
                    // never repeated if finalization later encounters a sharing violation.
                    postExitDone = true;
                    if (!token.IsCancellationRequested) ReportPostExit(afterVerifiedExit, output);
                }
                using (var lease = Acquire()) running.CompleteVerifiedExit(lease);
                running.ReleaseCompletedResources();
                if (token.IsCancellationRequested) lifetime.Exited(running.Process.ExitCode, normal: false);
                session.ManagedGames.Complete(running);
                return;
            } catch (Exception error) {
                if (!reported) {
                    reported = true;
                    Logger.Warn("MMC 游戏会话退出尚未完成确认，保留 Java pin 和恢复记录并等待重试 · " + error.GetType().Name);
                }
                await Task.Delay(3000).ConfigureAwait(false);
            }
        }
    }

    private static void ReportPostExit(Func<int> run, GameOutputSink? output) {
        // The executor's ordinary log includes the command template. Only report
        // the stage and result here, including failures with sensitive exceptions.
        string diagnostic;
        try {
            int code = run();
            if (code == 0) return;
            diagnostic = "MMC PostExitCommand · exit " + code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        } catch (Exception) { diagnostic = "MMC PostExitCommand · failed"; }
        Logger.Warn(diagnostic);
        try { output?.Invoke(true, diagnostic + "\n"); }
        catch (Exception error) { Trace.TraceWarning("Game output observer: {0}", error.GetType().Name); }
    }
}
