// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Runtime.CompilerServices;

namespace PCLCS;

/// <summary>Shared by both frontends and embedded pages. Keep the owner's lifetime and UI thread.</summary>
public sealed class LauncherActivity {
    private static readonly ConditionalWeakTable<object, LauncherActivity> Owners = new();
    private LauncherActivity() { }

    public static LauncherActivity For(object owner) => Owners.GetValue(owner, static _ => new LauncherActivity());
    public static bool ShouldSleep(bool visible, bool minimized, bool focused, bool playing) =>
        !visible || minimized || (playing && !focused);

    private int _revision;
    internal int Revision => System.Threading.Volatile.Read(ref _revision);
    public bool Sleeping { get; private set; }
    public event Action<bool>? Changed;
    public void SetSleeping(bool value) {
        if (Sleeping == value) return;
        Sleeping = value;
        System.Threading.Interlocked.Increment(ref _revision);
        Changed?.Invoke(value);
    }
}
