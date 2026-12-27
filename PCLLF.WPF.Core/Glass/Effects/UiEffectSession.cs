// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

[Flags]
internal enum UiShader {
    None = 0, Glass = 1, Blur = 2, Bars = 4, Line = 8, Glow = 16, Rail = 32, Motion = 64, Bubbles = 128, Tide = 256, ClassicWater = 512,
    All = Glass | Blur | Bars | Line | Glow | Rail | Motion | Bubbles | Tide | ClassicWater
}

/// <summary>One shell window owns its effective backend. Saved settings are never changed by recovery.</summary>
public sealed class UiEffectSession : IDisposable {
    private static readonly DependencyProperty SessionProperty = DependencyProperty.RegisterAttached(
        "Session", typeof(UiEffectSession), typeof(UiEffectSession));
    private readonly Window _window;
    private readonly Action _refresh;
    private readonly Action<string> _diagnostic;
    private DispatcherOperation? _pending;
    private bool _attached, _disposed, _suspended;
    private int _requested, _failures;
    private long _generation, _lastLog;
    private string _lastFault = "";
    private const int MaxFailures = 2;
    internal long Generation => _generation;

    public UiEffectSession(Window window, Action refresh, Action<string> diagnostic) {
        _window = window;
        window.SetValue(SessionProperty, this);
        _refresh = refresh;
        _diagnostic = diagnostic;
        window.Loaded += Loaded;
        window.Closed += Closed;
        if (window.IsLoaded) Loaded(window, new RoutedEventArgs());
    }

    private void Loaded(object sender, RoutedEventArgs args) {
        if (_disposed || _attached) return;
        _attached = true;
        _window.Activated += Retry;
        _window.DpiChanged += DpiChanged;
        _window.StateChanged += Reevaluate;
        _window.IsVisibleChanged += VisibilityChanged;
        SystemParameters.StaticPropertyChanged += SystemChanged;
        RenderCapability.TierChanged += Reevaluate;
        MotionPreferences.SuppressionChanged += Reevaluate;
        PixelShader.InvalidPixelShaderEncountered += InvalidShader;
        Refresh();
    }

    public void Request(int value) {
        if (_disposed) return;
        if (!_window.Dispatcher.CheckAccess()) {
            if (!_window.Dispatcher.HasShutdownStarted) _window.Dispatcher.InvokeAsync(() => Request(value));
            return;
        }
        _requested = value is 1 or 2 ? value : 0;
        // An explicit preference change may retry a transient failure, never override a session lock.
        if (_requested == 1 && _failures < MaxFailures) _suspended = false;
        Refresh();
    }

    private void Reevaluate(object? sender, EventArgs args) {
        if (_disposed || _window.Dispatcher.HasShutdownStarted) return;
        if (_window.Dispatcher.CheckAccess()) Refresh();
        else _window.Dispatcher.InvokeAsync(Refresh);
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => Refresh();
    private void SystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) {
        if (args.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Reevaluate(sender, args);
    }
    private void DpiChanged(object sender, DpiChangedEventArgs args) => Retry(sender, args);
    private void Retry(object? sender, EventArgs args) {
        if (!_suspended || _requested != 1 || _failures >= MaxFailures) return;
        _suspended = false;
        Refresh();
    }

    private DispatcherOperation? _reject;
    private UiShader _queuedFailures, _disabled;

    // Only local configuration errors have a reliable shader identity. A driver error,
    // allocation refusal, or an async WPF notification can affect the whole render channel.
    private static UiShader Affected(UiEffectFailure effect, Exception error) =>
        error is OutOfMemoryException or System.Runtime.InteropServices.ExternalException ? UiShader.All : effect switch {
            UiEffectFailure.Glass => UiShader.Glass,
            UiEffectFailure.Rail => UiShader.Rail,
            UiEffectFailure.Motion => UiShader.Motion,
            UiEffectFailure.Bubbles => UiShader.Bubbles,
            UiEffectFailure.Tide => UiShader.Tide,
            UiEffectFailure.ClassicWater => UiShader.ClassicWater,
            UiEffectFailure.Frost or UiEffectFailure.Snapshot => UiShader.Blur,
            UiEffectFailure.Bars => UiShader.Bars,
            UiEffectFailure.Line => UiShader.Line,
            UiEffectFailure.Glow => UiShader.Glow,
            _ => UiShader.All
        };

    // Detaching the affected plane is synchronous; defer changing inherited properties
    // until WPF finishes its current property transaction. Coalesce a whole surface fan-out.
    internal static void Fail(DependencyObject? owner, UiEffectFailure effect, Exception error) {
        UiEffectDiagnostics.Report(effect, error);
        if (owner == null || owner.Dispatcher.HasShutdownStarted ||
            Window.GetWindow(owner)?.GetValue(SessionProperty) is not UiEffectSession session ||
            session._disposed || UiEffects.GetBackend(session._window) != 1) return;
        var failed = Affected(effect, error);
        if ((failed & ~session._disabled) == 0) return;
        session._queuedFailures |= failed;
        if (session._reject?.Status == DispatcherOperationStatus.Pending) return;
        var generation = session._generation;
        session._reject = owner.Dispatcher.InvokeAsync(() => {
            var failures = session._queuedFailures;
            session._queuedFailures = UiShader.None;
            session._reject = null;
            if (generation != session._generation || session._disposed) return;
            if (failures == UiShader.All) {
                session.RejectShader();
                return;
            }
            // A bad configuration should not be retried on every render tick or activation.
            // Other shaders in this window and effects in other windows remain available.
            session._disabled |= failures;
            session.Refresh();
            session._window.SetValue(UiEffects.DisabledShadersProperty, session._disabled);
            session._refresh();
        }, DispatcherPriority.Normal);
    }

    private void InvalidShader(object? sender, EventArgs args) => RejectShader();
    internal void RejectShader() {
        if (_disposed || _window.Dispatcher.HasShutdownStarted) return;
        if (!_window.Dispatcher.CheckAccess()) {
            _window.Dispatcher.InvokeAsync(RejectShader);
            return;
        }
        // WPF reports an asynchronous error on the render channel, with no reliable shader identity.
        if (_suspended || UiEffects.GetBackend(_window) != 1) return;
        _suspended = true;
        ++_failures;
        Refresh();
        Report("WpfInvalidPixelShader");
    }

    private void Report(string reason) {
        long now = Environment.TickCount64;
        if (reason == _lastFault && now - _lastLog < 60000) return;
        _lastFault = reason;
        _lastLog = now;
        _diagnostic($"[UI Effects] OS={Environment.OSVersion.Version} Tier={RenderCapability.Tier >> 16} " +
            $"Code={reason} Fallback={(UiEffects.GetBackend(_window) == 2 ? "CPU" : "WPF")}");
    }

    private void Refresh() {
        if (_disposed) return;
        CancelPending();
        if (UiEffects.ForceCpu) { Publish(2, "CPU · 本次启动已强制使用 CPU"); return; }
        if (_requested == 2) { Publish(2, "CPU · 已关闭自定义着色器"); return; }
        if (_requested == 0) { Publish(0, "自动 · 沿用 WPF 渲染"); return; }
        if (!UiEffects.Available) { Publish(0, "WPF · 未内置着色器"); return; }
        if (MotionPreferences.Suppressed) { Publish(0, "WPF · 性能模式"); return; }
        if (SystemParameters.HighContrast) { Publish(0, "WPF · 高对比度"); return; }
        if (_failures >= MaxFailures) { Publish(2, "CPU · 着色器连续失败，本窗口已停止重试"); return; }
        if (_suspended) { Publish(2, "CPU · 着色器异常，恢复前台时重试"); return; }
        if (!_attached || !_window.IsVisible || _window.WindowState == WindowState.Minimized) {
            Publish(0, "WPF · 等待窗口显示"); return;
        }
        if (!UiEffects.HardwareEligible) { Publish(2, "CPU · 当前图形环境不支持着色器"); return; }

        // Delay first access to embedded bytecode until input and the base WPF view have priority.
        // No worker ever touches the window or a mutable Freezable.
        if (UiEffects.GetBackend(_window) != 1) Publish(0, "WPF · 正在准备着色器");
        var generation = _generation;
        _pending = _window.Dispatcher.InvokeAsync(() => {
            if (_disposed || generation != _generation) return;
            _pending = null;
            var missing = UiEffects.UnavailableShaders(_disabled);
            if (generation != _generation) return;
            if (missing.Length == 0) Publish(1, _failures != 0 ? "GPU · 已从着色器错误恢复" :
                DevComposition.VideoRequested && (DevComposition.RetainedPages || DevComposition.PageRequested) ? "GPU · HLSL 与 D3D11 按需启用" :
                "GPU · 支持的效果使用 HLSL");
            else {
                var mode = missing.Length == UiEffects.ShaderCount ? 0 : 1;
                Publish(mode, (mode == 0 ? "WPF" : "GPU") + " · 以下效果已回退到 WPF：" + string.Join("、", missing));
                Report("ShaderUnavailable/" + string.Join(",", missing));
            }
        }, DispatcherPriority.Background);
    }

    private void Publish(int mode, string status) {
        _window.SetValue(UiEffects.StatusProperty, status);
        if (UiEffects.GetBackend(_window) == mode) return;
        UiEffects.SetBackend(_window, mode);
        _refresh();
    }

    private void CancelPending() {
        _generation++;
        _reject?.Abort();
        _reject = null;
        _queuedFailures = UiShader.None;
        _pending?.Abort();
        _pending = null;
    }
    private void Closed(object? sender, EventArgs args) => Dispose();
    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        CancelPending();
        _window.ClearValue(SessionProperty);
        _window.Loaded -= Loaded;
        _window.Closed -= Closed;
        if (_attached) {
            _window.Activated -= Retry;
            _window.DpiChanged -= DpiChanged;
            _window.StateChanged -= Reevaluate;
            _window.IsVisibleChanged -= VisibilityChanged;
            SystemParameters.StaticPropertyChanged -= SystemChanged;
            RenderCapability.TierChanged -= Reevaluate;
            MotionPreferences.SuppressionChanged -= Reevaluate;
            PixelShader.InvalidPixelShaderEncountered -= InvalidShader;
        }
        UiEffects.SetBackend(_window, 0);
        if (_disabled != UiShader.None) _window.ClearValue(UiEffects.DisabledShadersProperty);
    }
}

public static partial class UiEffects {
    // Both shells read the same process argument before any shader can be loaded. This never writes the registry.
    internal static bool ForceCpu { get; } = Array.Exists(Environment.GetCommandLineArgs(),
        arg => string.Equals(arg, "--ui-effects=cpu", StringComparison.OrdinalIgnoreCase));
    internal static bool HardwareEligible =>
        RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly && (RenderCapability.Tier >> 16) >= 2 &&
        RenderCapability.IsPixelShaderVersionSupported(2, 0);
    public static readonly DependencyProperty StatusProperty = DependencyProperty.RegisterAttached(
        "Status", typeof(string), typeof(UiEffects), new PropertyMetadata("自动 · 沿用 WPF 渲染"));
    public static long TrimBackgroundCache(Window window) => WallpaperBlurCache.TrimInactive(window);
    /// <summary>Drop rebuildable blur entries while the launcher sleeps during gameplay.
    /// Returns cached raster bytes removed, excluding live views and native textures.</summary>
    public static long TrimGameBackgroundCache(Window window) => WallpaperBlurCache.TrimInactive(window, deep: true);
    public static string GetStatus(DependencyObject element) => (string)element.GetValue(StatusProperty);
    public static void BindStatus(TextBlock description) => description.SetBinding(TextBlock.TextProperty, new Binding {
        Path = new PropertyPath(StatusProperty),
        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Window), 1),
        Mode = BindingMode.OneWay
    });

    // Readiness checks must not evaluate the Lazy values of effects that have
    // never been displayed. Only an eligible consumer calls RequireShader.
    private static class Catalog {
        internal static readonly System.Collections.Generic.Dictionary<UiShader, (string Label, Lazy<PixelShader?> Code, UiEffectFailure Failure)> Entries = new() {
            [UiShader.Glass] = ("玻璃", GlassCompositeEffect.Shader, UiEffectFailure.Glass),
            [UiShader.Blur] = ("背景模糊", SceneBlurEffect.Shader, UiEffectFailure.Frost),
            [UiShader.Bars] = ("柱状频谱", SpectrumBarsEffect.Shader, UiEffectFailure.Bars),
            [UiShader.Line] = ("线式频谱", SpectrumBarsEffect.LineShader, UiEffectFailure.Line),
            [UiShader.Rail] = ("侧栏", RailRevealEffect.Shader, UiEffectFailure.Rail),
            [UiShader.Glow] = ("环境光", GlowEffect.Shader, UiEffectFailure.Glow),
            [UiShader.Motion] = ("纵深转场", MotionFadeEffect.Shader, UiEffectFailure.Motion),
            [UiShader.Bubbles] = ("气泡转场", BubbleDissolveEffect.Shader, UiEffectFailure.Bubbles),
            [UiShader.Tide] = ("水波进度", TideEffect.Shader, UiEffectFailure.Tide),
            [UiShader.ClassicWater] = ("经典水面", ClassicWaterEffect.Shader, UiEffectFailure.ClassicWater)
        };
    }

    private static bool RequireShader(DependencyObject owner, UiShader effect) {
        var entry = Catalog.Entries[effect];
        if (entry.Code.Value != null) return true;
        UiEffectSession.Fail(owner, entry.Failure, new InvalidOperationException("Shader unavailable."));
        return false;
    }

    internal static int ShaderCount => Catalog.Entries.Count - (DevComposition.RailRequested ? 0 : 1);
    internal static string[] UnavailableShaders(UiShader disabled = UiShader.None) {
        var missing = new System.Collections.Generic.List<string>();
        foreach (var (effect, entry) in Catalog.Entries) {
            if (effect == UiShader.Rail && !DevComposition.RailRequested) continue;
            if ((disabled & effect) != 0 || (entry.Code.IsValueCreated && entry.Code.Value == null))
                missing.Add(entry.Label);
        }
        return missing.ToArray();
    }
}
