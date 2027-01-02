// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Desktop.Backend;

public readonly record struct MemoryOptimizationResult(long Available, long Released);

// Scoped to the desktop session, not to a page. Navigating away cannot start a
// second optimization while the first one is waiting for the system prompt.
public sealed class ToolboxMemory
{
    private readonly Func<bool> elevated;
    private readonly Func<long> available;
    private readonly Action optimize;
    private readonly Func<int> runHelper;
    private int running;

    internal ToolboxMemory(Func<bool> elevated, Func<long> available, Action optimize, Func<int> runHelper)
    {
        this.elevated = elevated;
        this.available = available;
        this.optimize = optimize;
        this.runHelper = runHelper;
    }

    public Task<MemoryOptimizationResult>? TryStart(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return null;
        return Run();

        async Task<MemoryOptimizationResult> Run()
        {
            try
            {
                return await Task.Run(() =>
                {
                    long released = LegacyMemoryOptimizationOperation.Execute(elevated(), available, optimize, runHelper);
                    return new MemoryOptimizationResult(available(), released);
                }, token).ConfigureAwait(false);
            }
            finally { Volatile.Write(ref running, 0); }
        }
    }
}
