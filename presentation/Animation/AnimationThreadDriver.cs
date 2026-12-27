using System;
using System.Collections.Generic;
using System.Threading;

namespace PCLLF.Presentation.Animation;

// LF Modules/Base/ModAnimation.vb: same clock, foreground worker and synchronous UI cadence.
public sealed partial class AnimationEngine<TData, TGroup>
    where TData : struct, IAnimationData where TGroup : class, IAnimationGroup<TData> {
    private int fpsCounter;
    private long fpsTimer;
    private int controlEnabled;
    private readonly object controlEnabledLock = new();
    private readonly AutoResetEvent animationQueued = new(false);
    private const int MinimumFrameInterval = 8;
    private CancellationTokenSource? lifetime;

    public double AniSpeed {
        get {
            int setting = host.AnimationSetting();
            return setting >= 30 ? 200 : AnimationMath.Clamp(setting * 0.1 + 0.1, 0.1, 3);
        }
    }
    public int AniControlEnabled {
        get => controlEnabled;
        set { lock (controlEnabledLock) controlEnabled = value; }
    }

    public void AniStart() {
        if (lifetime is not null) return;
        var run = lifetime = new CancellationTokenSource();
        host.WriteLastTick(host.Clock());
        fpsTimer = host.ReadLastTick();
        host.WriteRunning(true);
        host.StartThread(() => {
            try {
                host.Info("动画线程开始");
                var signals = new WaitHandle[] { run.Token.WaitHandle, animationQueued };
                bool hasGroups = true;
                long deltaTime = 0;
                int delayMs = 0;
                Action advanceFrame = () => {
                    if (run.IsCancellationRequested) return;
                    if (groups().Count == 0) { hasGroups = false; delayMs = 0; return; }
                    frameCount = 0;
                    double speed = AniSpeed;
                    double delay = Advance(deltaTime * speed, delayMs > 0 ? speed : 0);
                    hasGroups = groups().Count != 0;
                    // Wait only when every live frame is delayed. Keep headroom
                    // for timer granularity and changes to the animation speed.
                    delayMs = hasGroups && delay / speed > 2 * MinimumFrameInterval
                        ? (int)Math.Min(80, delay / speed - MinimumFrameInterval) : 0;
                    if (host.RandomInteger(0, 64 * (host.DebugMode() ? 5 : 30)) == 0 &&
                        ((host.ReadFps() < 62 && host.ReadFps() > 0) || frameCount > 4 || host.DownloadRemaining() != 0))
                        host.ReportDiagnostics(host.ReadFps(), frameCount);
                };
                while (!run.IsCancellationRequested) {
                    if (!hasGroups) {
                        if (WaitHandle.WaitAny(signals) != 1 || run.IsCancellationRequested) return;
                        host.WriteLastTick(host.Clock());
                        fpsTimer = host.ReadLastTick();
                        fpsCounter = 0;
                        hasGroups = true;
                    }
                    long now = host.Clock();
                    deltaTime = AnimationMath.Clamp(checked(now - host.ReadLastTick()), 0L, 100000L);
                    // Some legacy groups also deliver completion callbacks. Keep their
                    // elapsed-time semantics without a 125 Hz background dispatcher loop.
                    int interval = host.IsBackgroundSleeping?.Invoke() == true ? 125 : MinimumFrameInterval;
                    if (delayMs > deltaTime && interval == MinimumFrameInterval) {
                        int signal = WaitHandle.WaitAny(signals, delayMs - (int)deltaTime);
                        if (run.IsCancellationRequested) return;
                        // Re-read the clock after both a timeout and a new group.
                        // A producer may also have explicitly reset LastTick.
                        if (signal != WaitHandle.WaitTimeout) delayMs = MinimumFrameInterval;
                        continue;
                    }
                    if (deltaTime < interval) {
                        host.Sleep(interval - (int)deltaTime);
                        continue;
                    }
                    host.WriteLastTick(now);
                    if (host.DebugMode()) {
                        if (now - fpsTimer >= 500) {
                            host.WriteFps(fpsCounter);
                            fpsCounter = 0;
                            fpsTimer = now;
                        }
                        fpsCounter = checked(fpsCounter + 2);
                    }
                    host.UiWait(advanceFrame);
                }
            } catch (Exception error) { host.Fatal(error, "动画帧执行失败"); }
        }, "Animation", ThreadPriority.Normal);
    }

    public void PauseShellAnimations() {
        Interlocked.Exchange(ref lifetime, null)?.Cancel();
        host.WriteRunning(false);
    }
}
