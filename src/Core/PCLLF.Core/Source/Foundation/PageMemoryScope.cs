// SPDX-License-Identifier: MPL-2.0
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS;

/// <summary>Return large transient page allocations once navigation has settled.</summary>
public sealed class PageMemoryScope
{
    private const long MiB = 1024 * 1024;
    private static int revision;
    private static int pending;
    private static long previousIdleCollection;
    private static long previousGameCollection;
    private long? start;
    private bool postponed;

    public void Enter(bool preview = false)
    {
        if (start.HasValue) return;
        start = GC.GetTotalAllocatedBytes();
        // Returning to a lightweight parent page should postpone, not discard, the
        // preview's pending cleanup.
        postponed = preview && Interlocked.Exchange(ref pending, 0) != 0;
        if (!preview && Volatile.Read(ref pending) != 0) ScheduleTrim();
    }

    public void Leave(bool shellChange = false)
    {
        if (start is not long baseline) return;
        start = null;
        // Small lists and ordinary page switches should not induce a full collection.
        if (!shellChange && !postponed && GC.GetTotalAllocatedBytes() - baseline < 64 * MiB) return;
        ScheduleTrim();
    }

    public static void ScheduleTrim()
    {
        int ticket = Interlocked.Increment(ref revision);
        Volatile.Write(ref pending, ticket);
        _ = ReclaimAsync(ticket);
    }

    // A quick Alt-Tab must not trigger a blocking full collection after the user returns.
    // This pass never cancels a normal page-release request or keeps a window alive.
    public static void ScheduleBackgroundTrim(LauncherActivity activity)
    {
        if (activity.Sleeping) _ = ReclaimBackgroundAsync(new WeakReference<LauncherActivity>(activity), activity.Revision);
    }

    private static async Task ReclaimBackgroundAsync(WeakReference<LauncherActivity> owner, int expected)
    {
        await Task.Delay(6000).ConfigureAwait(false);
        if (!owner.TryGetTarget(out var activity) || activity.Revision != expected ||
            Environment.TickCount64 - Volatile.Read(ref previousGameCollection) < 6000 ||
            Volatile.Read(ref pending) != 0) return;
        ReclaimLargeAllocations();
    }

    private static async Task ReclaimAsync(int ticket)
    {
        // No page or dispatcher reference. Coalesce rapid reopen/close sequences.
        await Task.Delay(2500).ConfigureAwait(false);
        if (Interlocked.CompareExchange(ref pending, 0, ticket) != ticket) return;
        ReclaimLargeAllocations();
    }

    // An idle window can release a large batch of detached controls without a
    // full blocking compaction on the navigation path. Do not collect on every page.
    public static bool TryReclaimIdle(long allocatedSinceLastPass) => TryReclaimIdle(allocatedSinceLastPass, false, out _);

    public static bool TryReclaimIdle(long allocatedSinceLastPass, bool busy, out TimeSpan retry)
    {
        retry = TimeSpan.Zero;
        if (allocatedSinceLastPass < 32 * MiB || Volatile.Read(ref pending) != 0) return false;
        var info = GC.GetGCMemoryInfo();
        long used = GC.GetTotalMemory(false);
        // After a navigation burst WPF's old controls can survive young collections
        // even though the managed heap never reaches the large-preview threshold.
        bool burst = allocatedSinceLastPass >= 64 * MiB && used >= 16 * MiB;
        if (!burst && Math.Max(used, info.TotalCommittedBytes) < 80 * MiB) return false;
        if (busy)
        {
            // Completing a transfer or a login need not cause another page change.
            // Only the window with a pending batch needs to check again.
            retry = TimeSpan.FromSeconds(30);
            return false;
        }
        long last = Volatile.Read(ref previousIdleCollection);
        long now = Environment.TickCount64;
        if (last != 0 && now - last < 60000)
        {
            // Navigation can end before the cooldown expires. Recheck once, not
            // every frame; the host will still require an idle, visible window.
            if (burst) retry = TimeSpan.FromMilliseconds(60000 - (now - last));
            return false;
        }
        if (Interlocked.CompareExchange(ref previousIdleCollection, now, last) != last) return false;
        GC.Collect(GC.MaxGeneration, burst ? GCCollectionMode.Forced : GCCollectionMode.Optimized,
            blocking: false, compacting: false);
        return true;
    }

    private static void ReclaimLargeAllocations()
    {
        if (Math.Max(GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes) < 80 * MiB) return;
        // Normal collections can leave the now empty large-object segments committed.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    // This is a one-shot transition after launch, not a periodic GC. Even light
    // launchers can retain tens of MiB of committed segments below the page limit.
    public static void ReclaimForGame()
    {
        long live = GC.GetTotalMemory(false);
        long committed = GC.GetGCMemoryInfo().TotalCommittedBytes;
        if (live < 16 * MiB && committed - live < 4 * MiB) return;
        Volatile.Write(ref previousGameCollection, Environment.TickCount64);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
