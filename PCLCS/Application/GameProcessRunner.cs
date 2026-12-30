// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Diagnostics;

namespace PCLCS.Applications;

public sealed record GameProcessResult(int ProcessId, int ExitCode, bool Ready);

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

    public static async Task<GameProcessResult> RunAsync(LaunchLifetime lifetime, ProcessStartInfo start, CancellationToken token) {
        Process? game = null;
        try {
            lifetime.Request?.Validate(new(lifetime.Target.Version, start.WorkingDirectory));
            if (!PathUtils.IsSame(start.WorkingDirectory, lifetime.Target.Game)) throw new IOException("工作目录与启动目标不匹配。");
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            game = Start(start, info => Process.Start(info)!, token);
            lifetime.Created(game.Id);
            return await ObserveAsync(lifetime, game, game.WaitForExitAsync(), () => Stop(game), token).ConfigureAwait(false);
        } finally {
            try {
                if (game != null) {
                    Stop(game);
                    await game.WaitForExitAsync().ConfigureAwait(false);
                    lifetime.Exited(game.ExitCode, normal: !token.IsCancellationRequested);
                    game.Dispose();
                }
            } finally { lifetime.EndLaunch(); }
        }
    }

    // The managed host supplies its own verified wait and termination operations.
    // Neither the raw output nor an unbounded line is ever retained for the result.
    private static async Task<GameProcessResult> ObserveAsync(LaunchLifetime lifetime, Process game, Task exited,
        Action terminate, CancellationToken token) {
        lifetime.WatchProcessGroup(terminate, game);
        using var stop = token.Register(terminate);
        lifetime.ArmCancellation(terminate);
        int ready = 0;
        async Task Drain(StreamReader reader) {
            try {
                char[] buffer = new char[4096];
                var detector = new ReadinessDetector();
                int read;
                while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0) {
                    if (Volatile.Read(ref ready) != 0 || token.IsCancellationRequested || !detector.Append(buffer.AsSpan(0, read)))
                        continue;
                    if (Interlocked.Exchange(ref ready, 1) != 0) continue;
                    lifetime.Ready();
                    lifetime.EndLaunch();
                }
            } catch {
                // A child blocked on a failed pipe cannot finish while we await the other pipe.
                terminate();
                throw;
            }
        }
        await Task.WhenAll(exited, Drain(game.StandardOutput), Drain(game.StandardError)).ConfigureAwait(false);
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
        MmcRunningSession running, CancellationToken token) {
        try {
            session.ManagedGames.Register(running, lifetime);
            return await ObserveAsync(lifetime, running.Process, running.WaitForExitAsync(),
                () => running.TerminateTree(), token).ConfigureAwait(false);
        } finally {
            if (!running.AreAllProcessesExited) running.TerminateTree();
            await running.WaitForExitAsync().ConfigureAwait(false);
            await running.PipeDrainTask.ConfigureAwait(false);
            var receipt = running.Receipt;
            using (var lease = MmcAdmissionGate.Acquire(receipt.CanonicalRoot, receipt.InstanceId, TimeSpan.FromSeconds(10))) {
                running.CompleteVerifiedExit(lease);
            }
            running.ReleaseCompletedResources();
            if (token.IsCancellationRequested) lifetime.Exited(running.Process.ExitCode, normal: false);
            session.ManagedGames.Complete(running);
            running.Dispose();
        }
    }
}
