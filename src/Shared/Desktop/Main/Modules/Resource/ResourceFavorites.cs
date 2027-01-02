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
    internal static ResourceFavoriteStore Store { get; } = LauncherApplicationServices.Session.OpenResourceFavorites(
        System.IO.Path.Combine(Paths.Base, "PCL", "ResourceFavorites.json"));
    internal static int PendingCount => Store.PendingToggleCount;
    internal static bool CanFavorite(ResourceProject project) => ResourceFavorite.TryIdentify(project, out _);
    internal static bool IsFavorite(ResourceProject project) => Store.IsFavorite(project);
    internal static bool IsBusy(ResourceProject project) => Store.IsBusy(project);
    internal static IEnumerable<ResourceVersionModelData> CachedVersions(ResourceProjectModelData project) =>
        ResourceFavorite.TryIdentify(project, out var id) && ResourceVersion.ProjectFilesCache.TryGetValue(id.ToString(), out var values)
            ? values : null;

    internal static async void Toggle(ResourceProject project, ResourceVersion knownLocalVersion = null) {
        try {
            await Store.ToggleAsync(project, CachedVersions(project), knownLocalVersion).ConfigureAwait(false);
        } catch (Exception error) {
            Logger.Warn(error, "保存资源收藏失败，已保留原收藏文件", LogBehavior.None);
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted) return;
            try {
                await dispatcher.InvokeAsync(() =>
                    ModMain.Hint(LauncherText.Get("收藏保存失败，已保留原收藏。可在收藏页查看详情。"), ModMain.HintType.Red, false));
            } catch (OperationCanceledException) when (dispatcher.HasShutdownStarted) { }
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
