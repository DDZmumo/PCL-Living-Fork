// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS;

public sealed partial class ResourceFavorite {
    public static bool TryIdentify(ResourceProjectModelData? project, out ResourceFavoriteIdentity id) {
        id = default;
        return project is not null && (project.Types & SupportedTypes) != 0 && (project.Types & ~SupportedTypes) == 0 &&
            ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out id);
    }

    // A cache miss is distinct from an authoritative empty version list. Only in the former
    // case can the project's own version-loader pairs be used as the starting point.
    public static ResourceFavorite Capture(ResourceProjectModelData project,
        IEnumerable<ResourceVersionModelData>? cachedVersions = null, ResourceVersionModelData? local = null) {
        if (!TryIdentify(project, out _)) throw new InvalidDataException("收藏缺少有效的平台项目身份。");
        var metadata = project.ToJson();
        metadata["FavoriteDisplayName"] = project.TranslatedName;
        var cached = cachedVersions?.ToArray() ?? [];
        static IEnumerable<string> VersionLabels(ResourceVersionModelData? value) =>
            value?.ExactGameVersions is { Count: > 0 } exact ? exact : value?.GameVersions ?? (IEnumerable<string>)[];
        var labels = project.KnownGameVersions.Concat(cached.SelectMany(VersionLabels)).Concat(VersionLabels(local))
            .Where(ResourceFavoriteFilter.IsGameVersionLabel).Distinct(StringComparer.Ordinal).ToArray();
        if (labels.Length > 0) metadata["KnownGameVersions"] = new JArray(labels);
        var loaders = cached.Aggregate(project.ModLoaders, (all, value) => all | value.ModLoaders) | (local?.ModLoaders ?? ModLoaders.None);
        if (loaders != ModLoaders.None) metadata["ModLoaders"] = (int)loaders;

        bool partial = project.KnownVersionLoadersPartial;
        var known = cachedVersions is null ? project.KnownVersionLoaders : BuildVersionLoaders(cached, out partial);
        Dictionary<string, ModLoaders> pairs = new(known, StringComparer.Ordinal);
        if (local is not null) {
            var localPairs = BuildVersionLoaders([local], out bool localPartial, requireDownloadAvailable: false);
            partial |= localPartial || (cachedVersions is null && known.Count == 0 && localPairs.Count > 0 &&
                (project.KnownGameVersions.Count > 0 || project.ModLoaders != ModLoaders.None));
            foreach (var pair in localPairs) pairs[pair.Key] = pairs.GetValueOrDefault(pair.Key) | pair.Value;
        }
        WriteVersionLoaders(metadata, pairs, partial);
        return FromMetadata(metadata, DateTime.UtcNow);
    }
}

public sealed partial class ResourceFavoriteStore {
    public bool IsFavorite(ResourceProjectModelData? project) =>
        ResourceFavorite.TryIdentify(project, out var id) && Contains(id);

    public bool IsBusy(ResourceProjectModelData? project) =>
        ResourceFavorite.TryIdentify(project, out var id) && IsTogglePending(id);

    /// <returns>The new state, or null if another view already owns this edit.</returns>
    public async Task<bool?> ToggleAsync(ResourceProjectModelData project, IEnumerable<ResourceVersionModelData>? cached = null,
        ResourceVersionModelData? local = null, CancellationToken cancellation = default) {
        cancellation.ThrowIfCancellationRequested();
        if (!ResourceFavorite.TryIdentify(project, out var id)) return null;
        using var lease = TryBeginToggle(id);
        if (lease is null) return null;
        var value = ResourceFavorite.Capture(project, cached, local);
        return await Task.Run(() => Toggle(value, cancellation), cancellation).ConfigureAwait(false);
    }

    /// <summary>Apply the user's explicit menu decision against the latest on-disk folder set.</summary>
    public async Task<bool> SetProjectAsync(ResourceProjectModelData project, string? group, bool add, bool createGroup,
        IEnumerable<ResourceVersionModelData>? cached = null, ResourceVersionModelData? local = null,
        CancellationToken cancellation = default) {
        cancellation.ThrowIfCancellationRequested();
        if (!ResourceFavorite.TryIdentify(project, out var id)) return false;
        using var lease = TryBeginToggle(id);
        if (lease is null) return false;
        if (createGroup && !add) throw new ArgumentException("不能从尚未创建的收藏夹移除项目。", nameof(createGroup));
        if (createGroup || group is { Length: > 0 }) group = ValidateGroupName(group!);
        var value = add ? ResourceFavorite.Capture(project, cached, local) : null;
        await Task.Run(() => Change(data => {
            if (!add) {
                if (group is not null) return data.RequireGroup(group).Remove(id);
                if (data.Projects.RemoveAll(item => item.Identity == id) == 0) return false;
                foreach (var members in data.Groups.Values) members.Remove(id);
                return true;
            }

            // A deleted group must not be silently re-created. A concurrent creation of the
            // same name must not receive a project intended for a new, private group.
            var selected = createGroup ? data.AddGroup(group!) : string.IsNullOrEmpty(group) ? null : data.RequireGroup(group);
            bool inserted = !data.Projects.Any(item => item.Identity == id);
            if (inserted) data.Projects.Insert(0, value!);
            return selected?.Add(id) == true || inserted;
        }, cancellation), cancellation).ConfigureAwait(false);
        return true;
    }
}
