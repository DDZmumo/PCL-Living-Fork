// SPDX-License-Identifier: MPL-2.0
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS;

/// <summary>Shared by the two presentation assemblies. Never enqueue a UI thread wait for a pixel worker.</summary>
public static class UiComputation {
    private static readonly SemaphoreSlim Slots = new(2, 2);

    public static async Task<T> RunAsync<T>(Func<CancellationToken, T> compute, CancellationToken token) {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try {
            return await Task.Run(() => compute(token), token).ConfigureAwait(false);
        } finally { Slots.Release(); }
    }
}
