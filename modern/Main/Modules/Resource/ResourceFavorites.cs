// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Threading.Tasks;
using System.Windows;
using MeloongCore;
using PCLCS;

namespace PCL;

/// <summary>One project store for online rows, recognized instance resources and the favorites page.</summary>
internal static class ResourceFavorites {
    internal static ResourceFavoriteStore Store => ResourceFavoriteStore.LauncherWide;
    internal static int PendingCount => Store.PendingToggleCount;
    internal static bool CanFavorite(ResourceProject project) => project is not null &&
        (project.Types & ResourceFavorite.SupportedTypes) != 0 && (project.Types & ~ResourceFavorite.SupportedTypes) == 0 &&
        ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out _);
    internal static bool IsFavorite(ResourceProject project) => CanFavorite(project) &&
        ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out var identity) && Store.Contains(identity);
    internal static bool IsBusy(ResourceProject project) => project is not null &&
        ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out var identity) && Store.IsTogglePending(identity);
    internal static async void Toggle(ResourceProject project, ResourceVersion knownLocalVersion = null) {
        if (!CanFavorite(project) || !ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out var identity)) return;
        using var operation = Store.TryBeginToggle(identity);
        if (operation is null) return;
        try {
            var metadata = project.ToJson(); metadata["FavoriteDisplayName"] = project.TranslatedName;
            bool hasCachedFiles = ResourceVersion.ProjectFilesCache.TryGetValue(ResourceProjectKey.Get(project.Platform, project.Id), out var values);
            var cached = hasCachedFiles ? values.ToArray() : Array.Empty<ResourceVersion>();
            static IEnumerable<string> VersionLabels(ResourceVersion value) =>
                value is null ? Array.Empty<string>() :
                value.ExactGameVersions is { Count: > 0 } exact ? exact :
                value.GameVersions ?? (IEnumerable<string>)Array.Empty<string>();
            var gameVersions = project.KnownGameVersions
                .Concat(cached.SelectMany(VersionLabels))
                .Concat(VersionLabels(knownLocalVersion))
                .Where(ResourceFavoriteFilter.IsGameVersionLabel).Distinct(StringComparer.Ordinal).ToArray();
            if (gameVersions.Length > 0) metadata["KnownGameVersions"] = new JArray(gameVersions);
            ModLoaders loaders = cached.Aggregate(project.ModLoaders, (current, value) => current | value.ModLoaders) | (knownLocalVersion?.ModLoaders ?? ModLoaders.None);
            if (loaders != ModLoaders.None) metadata["ModLoaders"] = (int)loaders;
            Dictionary<string, ModLoaders> versionLoaders = new(StringComparer.Ordinal);
            bool partialVersionLoaders = false;
            if (hasCachedFiles) {
                var cachedPairs = ResourceFavorite.BuildVersionLoaders(cached, out bool cachedPartial);
                foreach (var pair in cachedPairs)
                    versionLoaders[pair.Key] = pair.Value;
                partialVersionLoaders = cachedPartial;
                if (knownLocalVersion is not null) {
                    var localPairs = ResourceFavorite.BuildVersionLoaders(new[] { knownLocalVersion }, out bool localPartial, requireDownloadAvailable: false);
                    foreach (var pair in localPairs)
                        versionLoaders[pair.Key] = versionLoaders.TryGetValue(pair.Key, out ModLoaders existing) ? existing | pair.Value : pair.Value;
                    if (localPartial) partialVersionLoaders = true;
                }
            } else {
                foreach (var pair in project.KnownVersionLoaders)
                    versionLoaders[pair.Key] = pair.Value;
                partialVersionLoaders = project.KnownVersionLoadersPartial;
                if (knownLocalVersion is not null) {
                    var localPairs = ResourceFavorite.BuildVersionLoaders(new[] { knownLocalVersion }, out bool localPartial, requireDownloadAvailable: false);
                    if (localPartial) partialVersionLoaders = true;
                    if (localPairs.Count > 0) {
                        bool hadProjectOnly = project.KnownVersionLoaders.Count == 0 && (project.KnownGameVersions.Count > 0 || project.ModLoaders != ModLoaders.None);
                        if (hadProjectOnly) partialVersionLoaders = true;
                        foreach (var pair in localPairs)
                            versionLoaders[pair.Key] = versionLoaders.TryGetValue(pair.Key, out ModLoaders existing) ? existing | pair.Value : pair.Value;
                    }
                }
            }
            ResourceFavorite.WriteVersionLoaders(metadata, versionLoaders, partialVersionLoaders);
            ResourceFavorite value = ResourceFavorite.FromMetadata(metadata, DateTime.UtcNow);
            var result = await Task.Run(() => {
                bool success = Store.TryToggle(value, out _, out Exception error);
                return (success, error);
            }).ConfigureAwait(false);
            if (!result.success) throw result.error;
        } catch (Exception error) {
            Logger.Warn(error, "保存资源收藏失败，已保留原收藏文件", LogBehavior.None);
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                ModMain.Hint(LauncherText.Get("收藏保存失败，已保留原收藏。可在收藏页查看详情。"), ModMain.HintType.Red, false));
        }
    }
    // Loaded/unloaded subscriptions keep all visible copies of a project synchronized,
    // without retaining recycled rows or rebuilding the local mod list.
    internal static void Observe(FrameworkElement owner, EventHandler<EventArgs> refresh) {
        bool attached = false;
        EventHandler<EventArgs> forward = (sender, args) => {
            if (!attached || owner.Dispatcher.HasShutdownStarted) return;
            if (owner.Dispatcher.CheckAccess()) refresh(sender, args);
            else owner.Dispatcher.BeginInvoke(new Action(() => { if (attached) refresh(sender, args); }));
        };
        owner.Loaded += (_, _) => {
            if (attached) return;
            attached = true;
            WeakEventManager<ResourceFavoriteStore, EventArgs>.AddHandler(Store, nameof(ResourceFavoriteStore.Changed), forward);
            refresh(Store, EventArgs.Empty);
        };
        owner.Unloaded += (_, _) => {
            if (!attached) return;
            attached = false;
            WeakEventManager<ResourceFavoriteStore, EventArgs>.RemoveHandler(Store, nameof(ResourceFavoriteStore.Changed), forward);
        };
    }
}
