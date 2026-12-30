// SPDX-License-Identifier: MPL-2.0
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public JavaSelectionSession JavaSelection { get; } = new();
}

/// <summary>Concurrent lookups, even from different shell model types, join a single search and installation.</summary>
public sealed class JavaSelectionSession {
    internal readonly SemaphoreSlim Lookup = new(1, 1);
    internal int CompletedSearches;
    internal int Initialized;
    internal RedoableWorker<List<LegacyJavaRuntime>>? Index;
    private RedoableWorker? refresh;

    public RedoableWorker RefreshWorker(Platform.IJavaDiscovery? discovery) =>
        LazyInitializer.EnsureInitialized(ref refresh, () => new RedoableWorker((c, p) =>
            JavaUtils.RefreshListAsync(c.GetValueOrDefault(), p, discovery).Run()));
}
