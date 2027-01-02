// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Text.Json;

namespace PCLLF.Desktop.TestFixtures;

// Only linked by the two isolated test executables. Frame times are UI
// callbacks, not a claim about swap-chain presentation or monitor refresh.
internal sealed class WindowSampling
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("PCLLF_WINDOW_SAMPLE") == "1";
    private static readonly string[] Pages = ["system", "appearance", "download", "experiments"];
    private readonly List<Reading> rows = [];
    private readonly long start = Stopwatch.GetTimestamp();
    private Counters previous = Counters.Read();

    private sealed record Counters(long Timestamp, double Cpu, long Allocated, long Private, long Resident,
        long Managed, int Handles, int FullCollections)
    {
        internal static Counters Read()
        {
            using var process = Process.GetCurrentProcess();
            return new(Stopwatch.GetTimestamp(), process.TotalProcessorTime.TotalMilliseconds,
                GC.GetTotalAllocatedBytes(), process.PrivateMemorySize64, process.WorkingSet64,
                GC.GetTotalMemory(false), process.HandleCount, GC.CollectionCount(2));
        }
    }

    private sealed record Reading(string Stage, double EndMs, double DurationMs, double CpuMs,
        long AllocatedBytes, long PrivateBytes, long WorkingSetBytes, long ManagedBytes, int Handles,
        int FullCollections, double[] CallbackMs);

    private void Record(string stage, List<double>? frames = null)
    {
        var after = Counters.Read();
        rows.Add(new(stage, Stopwatch.GetElapsedTime(start, after.Timestamp).TotalMilliseconds,
            Stopwatch.GetElapsedTime(previous.Timestamp, after.Timestamp).TotalMilliseconds,
            after.Cpu - previous.Cpu, after.Allocated - previous.Allocated,
            after.Private, after.Resident, after.Managed, after.Handles,
            after.FullCollections - previous.FullCollections, frames?.ToArray() ?? []));
        previous = after;
    }

    internal async Task Run(string host, double scale, double width, double height, Func<Task> nextFrame,
        Action<int> open, Action<bool> minimize, Func<bool> visible)
    {
        async Task<double> Frame(long started)
        {
            await nextFrame().WaitAsync(TimeSpan.FromSeconds(5));
            return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        if (!visible()) throw new InvalidOperationException("Unusable initial window.");
        Record("ready", [await Frame(Stopwatch.GetTimestamp())]);
        using var process = Process.GetCurrentProcess();
        double processReadyMs = (DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds;
        await Task.Delay(2000);
        Record("arrived");
        await Task.Delay(3000);
        Record("idle");
        for (int i = 0; i < 12; i++)
        {
            long page = Stopwatch.GetTimestamp();
            open(i % Pages.Length);
            var frames = new List<double> { await Frame(page) };
            while (Stopwatch.GetElapsedTime(page).TotalMilliseconds < 350)
                frames.Add(await Frame(Stopwatch.GetTimestamp()));
            Record(Pages[i % Pages.Length], frames);
        }
        await Task.Delay(1500);
        Record("settled");
        // Include the normal 8s post-navigation reclaim policy in the sample.
        await Task.Delay(8500);
        Record("idleAfterNavigation");
        minimize(true);
        await Task.Delay(1800);
        if (visible()) throw new InvalidOperationException("Failed to minimize fixture.");
        Record("minimized");
        var at = Stopwatch.GetTimestamp();
        minimize(false);
        var latency = await Frame(at);
        if (!visible()) throw new InvalidOperationException("Failed to resume fixture.");
        Record("restore", [latency]);
        await Task.Delay(1500);
        Record("resumed");
        Console.WriteLine("PCLLF_SAMPLE " + JsonSerializer.Serialize(new
        {
            host, scale, width, height, processReadyMs, runtime = Environment.Version.ToString(),
            os = Environment.OSVersion.Version.ToString(), cores = Environment.ProcessorCount, rows
        }));
    }
}
