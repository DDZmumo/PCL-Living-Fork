// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Threading;
using PCLCS;

namespace PCLLF.Wpf.Motion;

/// <summary>Associate each visual with its own window, even on a page embedded by the other shell.</summary>
public static class WindowActivity {
    public static bool Sleeping(DependencyObject element) =>
        Window.GetWindow(element) is { } window && LauncherActivity.For(window).Sleeping;

    // A minimized window can leave its descendants IsVisible. The owning shell and
    // the page must both be active, including after the page moves to another window.
    public static Action<bool> TrackTimer(FrameworkElement element, DispatcherTimer timer,
        Action onResume, bool enabled = true) {
        bool suspended = true;
        void Sync() {
            bool run = enabled && !suspended && element.IsVisible;
            if (timer.IsEnabled == run) return;
            timer.IsEnabled = run;
            if (run) onResume();
        }
        element.IsVisibleChanged += (_, _) => Sync();
        Watch(element, asleep => { suspended = asleep; Sync(); });
        return active => { enabled = active; Sync(); };
    }

    // A closed WPF window may never raise Unloaded on its children. Break the subscription either way.
    public static void Watch(FrameworkElement element, Action<bool> change) {
        Window? owner = null;
        void Detach(object? sender, EventArgs args) {
            if (owner == null) return;
            LauncherActivity.For(owner).Changed -= change;
            owner.Closed -= Detach;
            owner = null;
            change(true);
        }
        void Attach() {
            var current = Window.GetWindow(element);
            if (owner == current) return;
            Detach(null, EventArgs.Empty);
            if (current == null) return;
            owner = current;
            owner.Closed += Detach;
            var activity = LauncherActivity.For(owner);
            activity.Changed += change;
            change(activity.Sleeping);
        }
        element.Loaded += (_, _) => Attach();
        element.Unloaded += Detach;
        if (element.IsLoaded) Attach();
    }
}
