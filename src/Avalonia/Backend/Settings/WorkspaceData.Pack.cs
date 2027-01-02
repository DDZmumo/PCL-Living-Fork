// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using static PCLCS.PackFeature;

namespace PCLLF.Desktop.Backend;

// Keep only the protected values in memory. A settings import, a stale
// control and the normal settings editor share this write/launch boundary.
public sealed partial class WorkspaceData
{
    private sealed class PackValues
    {
        private readonly List<(PackFeature Feature, Func<bool> Restore)> values = [];

        internal void Bind<T>(PackFeature feature, Func<T> get, Action<T> set)
        {
            if (!PackGuard.Locked(feature)) return;
            var saved = get();
            values.Add((feature, () =>
            {
                if (EqualityComparer<T>.Default.Equals(get(), saved)) return false;
                set(saved);
                return true;
            }));
        }

        internal void List<T>(PackFeature feature, Func<IEnumerable<T>> get, Action<T[]> set)
        {
            if (!PackGuard.Locked(feature)) return;
            var saved = get().ToArray();
            values.Add((feature, () =>
            {
                if (get().SequenceEqual(saved)) return false;
                set(saved);
                return true;
            }));
        }

        internal PackFeature? Restore()
        {
            PackFeature? first = null;
            foreach (var item in values)
                if (PackGuard.Locked(item.Feature) && item.Restore()) first ??= item.Feature;
            return first;
        }
    }

    private PackValues? protectedSettings;
    private readonly Dictionary<GameSettings, PackValues> protectedGames = [];

    internal void BindPackSettings()
    {
        if (!PackGuard.ModeEnabled() || protectedSettings != null) return;
        var p = protectedSettings = new PackValues();
        p.List(PackFeature.Java, () => JavaPriority, saved => JavaPriority = [.. saved]);
        p.Bind(PackFeature.Java, () => DisableJavaWrapper, saved => DisableJavaWrapper = saved);
        p.Bind(PackFeature.Memory, () => (Memory, AutomaticMemory, CompactBeforeLaunch),
            saved => (Memory, AutomaticMemory, CompactBeforeLaunch) = saved);
        p.Bind(Jvm, () => (JvmArguments, GarbageCollector), saved => (JvmArguments, GarbageCollector) = saved);
        p.Bind(Arguments, () => (WindowTitle, Information, GameArguments, Isolation, Priority, Visibility),
            saved => (WindowTitle, Information, GameArguments, Isolation, Priority, Visibility) = saved);
        p.Bind(Arguments, () => (WindowMode, WindowWidth, WindowHeight, Fullscreen, Minimize, ShowLog, FastPrepare),
            saved => (WindowMode, WindowWidth, WindowHeight, Fullscreen, Minimize, ShowLog, FastPrepare) = saved);
        p.Bind(Arguments, () => (DisableKeybindPatch, DisableLwjglAgent, CheckMods, AutoFill),
            saved => (DisableKeybindPatch, DisableLwjglAgent, CheckMods, AutoFill) = saved);
        p.Bind(Theme, () => (SidebarColor, SidebarStrength), saved => (SidebarColor, SidebarStrength) = saved);
        p.List(Theme, () => SidebarCustomColors, saved => SidebarCustomColors = [.. saved]);
        p.Bind(PackFeature.Home, () => (Home, RecentWorlds), saved => (Home, RecentWorlds) = saved);
        p.Bind(Background, () => (Wallpaper, BackgroundSuit, BackgroundBlur, BackgroundOpacity),
            saved => (Wallpaper, BackgroundSuit, BackgroundBlur, BackgroundOpacity) = saved);
        p.Bind(Custom, () => (VisualMode, Motion, SkipWindowAnimations, Opacity, Expanded),
            saved => (VisualMode, Motion, SkipWindowAnimations, Opacity, Expanded) = saved);
        p.Bind(Custom, () => (IncludeMusicFolder, MusicVolume, MusicAuto, MusicMode, MusicPolicy),
            saved => (IncludeMusicFolder, MusicVolume, MusicAuto, MusicMode, MusicPolicy) = saved);
        p.Bind(Custom, () => (MusicVisualizer, MusicLineStyle, MusicVisualizerColor),
            saved => (MusicVisualizer, MusicLineStyle, MusicVisualizerColor) = saved);
        p.List(Custom, () => MusicFiles, saved => MusicFiles = [.. saved]);
        p.List(Custom, () => HiddenFeatures.Order(), saved => HiddenFeatures = [.. saved]);
        foreach (var value in Games.Values) BindGame(value);
    }

    private void BindGame(GameSettings g)
    {
        if (protectedSettings == null || protectedGames.ContainsKey(g)) return;
        var p = protectedGames[g] = new PackValues();
        p.Bind(PackFeature.Java, () => (g.Java, g.JavaMode, g.JavaRange, g.FolderJava, g.DisableJavaWrapper),
            saved => (g.Java, g.JavaMode, g.JavaRange, g.FolderJava, g.DisableJavaWrapper) = saved);
        p.Bind(PackFeature.Memory, () => (g.Memory, g.AutomaticMemory, g.CompactBeforeLaunch),
            saved => (g.Memory, g.AutomaticMemory, g.CompactBeforeLaunch) = saved);
        p.Bind(Jvm, () => (g.JvmArguments, g.GarbageCollector), saved => (g.JvmArguments, g.GarbageCollector) = saved);
        p.Bind(Arguments, () => (g.GameArguments, g.WindowTitle, g.Information, g.AutoServer, g.Fullscreen),
            saved => (g.GameArguments, g.WindowTitle, g.Information, g.AutoServer, g.Fullscreen) = saved);
        p.Bind(Arguments, () => (g.DisableKeybindPatch, g.DisableLwjglAgent),
            saved => (g.DisableKeybindPatch, g.DisableLwjglAgent) = saved);
        p.Bind(Background, () => g.Wallpaper, saved => g.Wallpaper = saved);
    }

    internal void CheckPackSettings()
    {
        if (protectedSettings == null || !PackGuard.ModeEnabled()) return;
        var changed = protectedSettings.Restore();
        foreach (var local in Games.Values)
        {
            if (!protectedGames.TryGetValue(local, out var p))
                throw new IOException("实例设置已被替换，请重新加载后重试。");
            var blocked = p.Restore();
            changed ??= blocked;
        }
        if (changed is { } feature) throw new IOException(PackGuard.Reason(feature));
    }
}
