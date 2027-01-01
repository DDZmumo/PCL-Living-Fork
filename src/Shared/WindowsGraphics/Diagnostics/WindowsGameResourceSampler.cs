// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PCL;

internal enum GameProcessState { None, Running, Exited }

/// <summary>One reading of the game's resource use. Percentages are of the whole machine, like Task Manager.</summary>
internal readonly record struct GameResourceSample(GameProcessState State, double? Cpu, double? Gpu, long? Memory, double? MemoryShare);

/// <summary>
/// Reads the game's CPU, GPU and memory use once a second on a pool thread, summed over all of its processes (a Java
/// launcher such as Oracle's javapath relays to the real JVM as a child). It opens its own handles on them, follows the
/// group as it changes, and reports through a callback.
/// </summary>
internal sealed partial class GameResourceMonitor : IDisposable
{
    private readonly Func<IReadOnlyList<int>?> _source;
    private readonly Action<GameResourceSample> _report;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private readonly long _totalMemory;
    private readonly Dictionary<int, Tracked> _tracked = new();
    private long _lastStamp;
    private GpuUsageCounter? _gpu;
    private bool _gpuUnavailable, _warned;
    private volatile bool _disposed, _paused;
    private int _resetBaseline;

    private sealed class Tracked(Process process)
    {
        internal Process Process { get; } = process;
        internal TimeSpan LastCpu { get; set; }
        internal bool Primed { get; set; }
    }

    /// <param name="source">The ids of the game's live processes: null before it starts, empty once it has exited.</param>
    internal GameResourceMonitor(PCLCS.Platform.ILauncherPlatform platform, Func<IReadOnlyList<int>?> source, Action<GameResourceSample> report)
    {
        _totalMemory = TotalPhysicalMemory(platform);
        _source = source;
        _report = report;
        _timer = new Timer(Tick, null, 300, 1000);
    }

    internal void SetPaused(bool paused)
    {
        if (_disposed || paused == _paused) return;
        _paused = paused;
        if (!paused) Interlocked.Exchange(ref _resetBaseline, 1);
        _timer.Change(paused ? Timeout.Infinite : 0, 1000);
    }

    private void Tick(object? state)
    {
        // A slow reading is skipped rather than queued behind.
        if (!Monitor.TryEnter(_gate)) return;
        try {
            if (_disposed || _paused) return;
            if (Interlocked.Exchange(ref _resetBaseline, 0) != 0) _lastStamp = 0;
            GameResourceSample sample = Sample();
            if (!_disposed && !_paused) _report(sample);
        }
        catch (Exception error) {
            if (!_warned) MeloongCore.Logger.Warn(error, "读取游戏资源占用失败");
            _warned = true;
        }
        finally { Monitor.Exit(_gate); }
    }

    private GameResourceSample Sample()
    {
        IReadOnlyList<int>? ids = _source();
        if (ids is null) return new GameResourceSample(GameProcessState.None, null, null, null, null);
        Track(ids);
        long now = Stopwatch.GetTimestamp();
        double seconds = _lastStamp == 0 ? 0 : Stopwatch.GetElapsedTime(_lastStamp, now).TotalSeconds;
        _lastStamp = now;
        double used = 0;
        long memory = 0;
        int alive = 0;
        bool measured = false;
        foreach (Tracked tracked in _tracked.Values) {
            Process process = tracked.Process;
            try {
                if (process.HasExited) continue;
                // Query just this handle instead of refreshing the managed process snapshot for WorkingSet64.
                if (GetProcessMemoryInfo(process.SafeHandle, out var counters, (uint)Marshal.SizeOf<ProcessMemoryCounters>()) != 0)
                    memory += (long)counters.WorkingSet;
                else {
                    process.Refresh();
                    memory += process.WorkingSet64;
                }
                alive++;
                TimeSpan cpu = process.TotalProcessorTime;
                // A process joining the group counts from its second reading.
                if (tracked.Primed) {
                    used += (cpu - tracked.LastCpu).TotalSeconds;
                    measured = true;
                }
                tracked.LastCpu = cpu;
                tracked.Primed = true;
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        if (alive == 0) return new GameResourceSample(GameProcessState.Exited, null, null, null, null);
        double? cpuShare = measured && seconds > 0 ? Math.Clamp(used / seconds / Environment.ProcessorCount * 100, 0, 100) : null;
        double? gpu = null;
        if (!_gpuUnavailable) {
            _gpu ??= GpuUsageCounter.TryCreate();
            _gpuUnavailable = _gpu is null;
            if (_gpu is { } counter) {
                gpu = counter.Read(_tracked.Keys);
                if (counter.Failed) {
                    counter.Dispose();
                    _gpu = null;
                    _gpuUnavailable = true;
                }
            }
        }
        return new GameResourceSample(GameProcessState.Running, cpuShare, gpu, memory, memory * 100d / _totalMemory);
    }

    // Opens the processes that joined the group and lets go of those that left it.
    private void Track(IReadOnlyList<int> ids)
    {
        if (_tracked.Count == 1 && ids.Count == 1 && _tracked.ContainsKey(ids[0])) return;
        var current = new HashSet<int>(ids);
        foreach (int gone in new List<int>(_tracked.Keys)) {
            if (current.Contains(gone)) continue;
            _tracked[gone].Process.Dispose();
            _tracked.Remove(gone);
        }
        foreach (int id in current) {
            if (_tracked.ContainsKey(id)) continue;
            try { _tracked[id] = new Tracked(Process.GetProcessById(id)); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, PageFile, PeakPageFile;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    private static partial int GetProcessMemoryInfo(SafeProcessHandle process, out ProcessMemoryCounters counters, uint size);

    private static long TotalPhysicalMemory(PCLCS.Platform.ILauncherPlatform platform) =>
        platform.PhysicalMemory() is { TotalPhysicalMemory: > 0 } memory
            ? (long)memory.TotalPhysicalMemory : Math.Max(1L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ = DrainAsync();
    }

    private async System.Threading.Tasks.Task DrainAsync()
    {
        // Never make the window's dispatcher wait for a driver/PDH call in progress.
        await _timer.DisposeAsync().ConfigureAwait(false);
        foreach (Tracked tracked in _tracked.Values) tracked.Process.Dispose();
        _tracked.Clear();
        _gpu?.Dispose();
        _gpu = null;
    }
}

/// <summary>
/// The game's share of the GPU from the "GPU Engine" performance counters (Windows 10 1709 and later): the busiest
/// engine type, each type summed over the engines of all the game's processes, which is how Task Manager reports it.
/// </summary>
internal sealed class GpuUsageCounter : IDisposable
{
    private const uint PdhMoreData = 0x800007D2, PdhFormatDouble = 0x00000200;
    private const string CounterPath = @"\GPU Engine(*)\Utilization Percentage";
    private IntPtr _query, _counter;
    private byte[] _buffer = [];
    private readonly Dictionary<string, double> _engines = new(StringComparer.Ordinal);
    private int _misses, _failures;

    private GpuUsageCounter(IntPtr query, IntPtr counter)
    {
        _query = query;
        _counter = counter;
    }

    /// <summary>True once the counters keep failing: the caller stops asking.</summary>
    internal bool Failed => _failures >= 5;

    internal static GpuUsageCounter? TryCreate()
    {
        try {
            return Open(out IntPtr query, out IntPtr counter) ? new GpuUsageCounter(query, counter) : null;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static bool Open(out IntPtr query, out IntPtr counter)
    {
        counter = IntPtr.Zero;
        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) return false;
        if (PdhAddEnglishCounter(query, CounterPath, IntPtr.Zero, out counter) != 0) {
            PdhCloseQuery(query);
            query = IntPtr.Zero;
            return false;
        }
        // A utilisation is a rate: this first collection is the baseline for the next one.
        PdhCollectQueryData(query);
        return true;
    }

    /// <summary>The GPU use of the given processes in percent; null while there is no reading.</summary>
    internal unsafe double? Read(ICollection<int> processIds)
    {
        if (processIds.Count == 0) return null;
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) { _failures++; return null; }
        // PDH stores both the item array and its UTF-16 names in this buffer. Keep it pinned only for this read.
        for (int attempt = 0; attempt < 2; attempt++) {
            uint size = (uint)_buffer.Length;
            fixed (byte* data = _buffer) {
                IntPtr buffer = (IntPtr)data;
                uint status = PdhGetFormattedCounterArray(_counter, PdhFormatDouble, ref size, out uint count, buffer);
                if (status == PdhMoreData) {
                    if (_buffer.Length != 0) {
                        size = 0;
                        if (PdhGetFormattedCounterArray(_counter, PdhFormatDouble, ref size, out _, IntPtr.Zero) != PdhMoreData) break;
                    }
                    if (size == 0 || size > 16 * 1024 * 1024) break;
                    _buffer = new byte[size + 4096];
                    continue;
                }
                if (status != 0) break;
                _failures = 0;
                // PDH_FMT_COUNTERVALUE_ITEM_W: the instance name, then PDH_FMT_COUNTERVALUE (status, then the 8-byte value).
                int value = (IntPtr.Size + 7) & ~7, item = value + 16;
                if (count > _buffer.Length / item) break;
                _engines.Clear();
                var engines = _engines.GetAlternateLookup<ReadOnlySpan<char>>();
                for (int index = 0; index < count; index++) {
                    IntPtr entry = buffer + index * item;
                    // "pid_1234_luid_…_phys_0_eng_3_engtype_3D"
                    nint address = Marshal.ReadIntPtr(entry);
                    if (address < buffer || address >= buffer + _buffer.Length) continue;
                    var remaining = _buffer.AsSpan((int)(address - buffer));
                    ReadOnlySpan<char> name = MemoryMarshal.Cast<byte, char>(remaining);
                    int length = name.IndexOf('\0');
                    if (length < 6 || !name.StartsWith("pid_", StringComparison.Ordinal)) continue;
                    name = name[..length];
                    int split = name[4..].IndexOf('_');
                    if (split <= 0 || !int.TryParse(name.Slice(4, split), out int pid) || !processIds.Contains(pid)) continue;
                    // Neither valid nor new data. The status is a DWORD whose error codes have the high bit set: read it
                    // unsigned without the project's overflow check.
                    if (unchecked((uint)Marshal.ReadInt32(entry, value)) > 1) continue;
                    double used = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(entry, value + 8));
                    int type = name.IndexOf("engtype_", StringComparison.Ordinal);
                    var engine = type < 0 ? name[(split + 4)..] : name[(type + 8)..];
                    engines.TryGetValue(engine, out double previous);
                    engines[engine] = previous + used;
                }
                if (_engines.Count == 0) {
                    // The game opens its GPU engines once its window is up; look for them again now and then.
                    if (++_misses % 5 == 0) Reopen();
                    return 0;
                }
                _misses = 0;
                double busiest = 0;
                foreach (double used in _engines.Values) busiest = Math.Max(busiest, used);
                return Math.Clamp(busiest, 0, 100);
            }
        }
        _failures++;
        return null;
    }

    private void Reopen()
    {
        Close();
        if (!Open(out _query, out _counter)) _failures = 5;
    }

    private void Close()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = _counter = IntPtr.Zero;
    }

    public void Dispose() => Close();

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string counterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
