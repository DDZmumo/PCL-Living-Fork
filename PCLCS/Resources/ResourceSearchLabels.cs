// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS;

/// <summary>Labels for one query page. Preview rows and final rows share one provider request.</summary>
public sealed class ResourceSearchLabels {
    private readonly TaskCompletionSource<IReadOnlyDictionary<string, string>?> completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int started, canceled;

    public bool Canceled => Volatile.Read(ref canceled) != 0;
    public void Cancel() {
        Interlocked.Exchange(ref canceled, 1);
        completion.TrySetResult(null);
    }

    public async Task<string?> ReadAsync(string? projectId) {
        if (projectId is null || Canceled) return null;
        var values = await completion.Task.ConfigureAwait(false);
        return !Canceled && values != null && values.TryGetValue(projectId, out string? label) ? label : null;
    }

    public async Task LoadAsync<TProject, TResult>(ResourceSearchEngine<TProject, TResult> engine,
        ResourceSearchRequestData<TProject, TResult> request, Func<bool> superseded)
        where TProject : ResourceProjectModelData where TResult : ResourceSearchResultData<TProject> {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        bool Stopped() => Canceled || superseded();
        try {
            int size = request.PresentationPageSize;
            if (!request.ShowVersionLoaders || size <= 0 || request.TargetResultCount <= 0 || Stopped()) {
                Cancel();
                return;
            }
            int last = Math.Max(0, (request.Storage.Results.Count - 1) / size);
            int page = Math.Min(last, (request.TargetResultCount - 1) / size);
            TProject[] projects = request.Storage.Results.Skip(page * size).Take(size).ToArray();
            // A reused search form may be edited while its previous HTTP request
            // is still running. Capture the query and the page before dispatch.
            var snapshot = new ResourceSearchRequestData<TProject, TResult>(request.Type, request.Storage, request.TargetResultCount) {
                PresentationPageSize = size, Sources = request.Sources, GameVersion = request.GameVersion, ModLoaders = request.ModLoaders
            };
            var labels = await Task.Run(() => engine.PageLoaderLabels(snapshot, projects, Stopped)).ConfigureAwait(false);
            if (Stopped()) Cancel();
            else completion.TrySetResult(labels);
        } catch (Exception error) {
            Cancel();
            Logger.Warn(error, "无法显示 Modrinth 搜索结果的加载器");
        }
    }
}
