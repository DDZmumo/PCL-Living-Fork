// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Globalization;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace PCLCS;

/// <summary>CE shares a single folder as a JSON array of raw project IDs, without platform or metadata.</summary>
public static class FavoriteShare {
    private static ResourcePlatforms Provider(string id) =>
        int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth;

    public static ResourceFavoriteIdentity[] Parse(string code) {
        if (code.Length > 256 * 1024) throw new InvalidDataException();
        var ids = JsonSerializer.Deserialize<string[]>(code);
        if (ids is null || ids.Length == 0 || ids.Length > ResourceFavoriteStore.MaxCount) throw new InvalidDataException();
        var seen = new HashSet<ResourceFavoriteIdentity>();
        foreach (var raw in ids) {
            if (string.IsNullOrEmpty(raw) || !ResourceFavoriteIdentity.TryCreate(Provider(raw), raw, out var id))
                throw new InvalidDataException();
            seen.Add(id);
        }
        return seen.ToArray();
    }

    public static string Encode(IEnumerable<ResourceFavoriteIdentity> entries) {
        var ids = entries.Distinct().ToArray();
        // CE uses Int32.TryParse. Never silently turn a numeric Modrinth ID into a different project.
        if (ids.Any(id => Provider(id.ProjectId) != id.Platform)) throw new InvalidDataException();
        return JsonSerializer.Serialize(ids.Select(id => id.ProjectId));
    }

    public static ResourceFavorite[] Resolve(ResourceFavoriteIdentity[] ids, IReadOnlyList<ResourceFavorite> local,
        Func<IEnumerable<string>, ResourcePlatforms, IEnumerable<ResourceProjectModelData>> fetch,
        Func<ResourceProjectModelData, IEnumerable<ResourceVersionModelData>?>? cached = null,
        Action<Exception>? report = null, CancellationToken cancellation = default) {
        var known = local.ToDictionary(item => item.Identity);
        foreach (var platform in ids.Where(id => !known.ContainsKey(id)).GroupBy(id => id.Platform)) {
            foreach (var batch in platform.Chunk(50)) {
                cancellation.ThrowIfCancellationRequested();
                try {
                    foreach (var project in fetch(batch.Select(id => id.ProjectId), platform.Key)) {
                        cancellation.ThrowIfCancellationRequested();
                        if (!ResourceFavorite.TryIdentify(project, out var id) || !batch.Contains(id)) continue;
                        known.TryAdd(id, ResourceFavorite.Capture(project, cached?.Invoke(project)));
                    }
                } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
                    throw;
                } catch (Exception ex) {
                    // Keep previously resolved entries. The user explicitly approves any partial import.
                    report?.Invoke(ex);
                }
            }
        }
        cancellation.ThrowIfCancellationRequested();
        return ids.Where(known.ContainsKey).Select(id => known[id]).ToArray();
    }
}
