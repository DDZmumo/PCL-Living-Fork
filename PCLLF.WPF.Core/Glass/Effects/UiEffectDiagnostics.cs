// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading;
using MeloongCore;

namespace PCLLF.Wpf.Glass;

public enum UiEffectFailure {
    LoadWallpaper, PreloadVideo, Player, FirstFrame, Reader, Frost, Snapshot, Glass, Bars, Line, Glow, VideoComposition, PageComposition, Rail, Motion, Bubbles, Tide, ClassicWater
}

/// <summary>Bounded and content-free diagnostics. Never pass file names or exception messages to the log.</summary>
public static class UiEffectDiagnostics {
    private static readonly long[] NextReport = new long[Enum.GetValues<UiEffectFailure>().Length];

    internal static string? Format(UiEffectFailure effect, Exception? exception, long now) {
        if ((uint)effect >= (uint)NextReport.Length) return null;
        ref long next = ref NextReport[(int)effect];
        long previous = Volatile.Read(ref next);
        if (now < previous || Interlocked.CompareExchange(ref next, now + 60000, previous) != previous) return null;
        string action = effect switch {
            UiEffectFailure.LoadWallpaper => "保留当前背景",
            UiEffectFailure.Reader => "切换到兼容播放器",
            UiEffectFailure.Player or UiEffectFailure.FirstFrame or UiEffectFailure.PreloadVideo => "使用主题底色",
            _ => "使用 WPF 基础材质"
        };
        return $"[UI] {effect} OS={Environment.OSVersion.Version} HRESULT=0x{exception?.HResult ?? 0:X8} · {action}";
    }

    public static void Report(UiEffectFailure effect, Exception? error) {
        if (Format(effect, error, Environment.TickCount64) is { } line) Logger.Warn(line, LogBehavior.None);
    }
}
