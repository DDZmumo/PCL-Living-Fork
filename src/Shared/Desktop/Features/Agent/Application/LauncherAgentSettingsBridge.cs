// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PCLLF.Agent.Core.Bridges;

namespace PCL;

/// <summary>
/// Marshals live launcher setting reads and writes onto the WPF UI dispatcher so onChanged hot-reload
/// callbacks and open setup pages stay completely synchronized.
/// </summary>
internal sealed class LauncherAgentSettingsBridge : ILauncherSettingsBridge
{
#if PCLLF_CLASSIC
    public LauncherShellKind ActiveShell => LauncherShellKind.Classic;
#else
    public LauncherShellKind ActiveShell => LauncherShellKind.GlassWorkbench;
#endif

    public Task<string?> ResolveInstancePathAsync(string? instanceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InvokeUiAsync(() => SelectedOrNamed(instanceId)?.PathVersion);
    }

    private static ModMinecraft.McInstance? SelectedOrNamed(string? id)
    {
        var selected = ModMinecraft.McInstanceSelected;
        if (string.IsNullOrWhiteSpace(id) || string.Equals(id, selected?.PathVersion, StringComparison.OrdinalIgnoreCase))
            return selected;
        return LauncherAgentWorkspaceBridge.ResolveInstance(id);
    }

    private static ModMinecraft.McInstance? Owner(string key, string? id)
    {
        if (!Settings.Entries.TryGetValue(key, out var setting) || setting.Source != Settings.Sources.Instance)
            return null;
        return SelectedOrNamed(id) ?? throw new InvalidOperationException("请先选择有效的游戏实例。");
    }

    public Task<object?> GetSettingAsync(string key, string? instanceId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InvokeUiAsync<object?>(() => Settings.Get(key, Instance: Owner(key, instanceId)));
    }

    public Task SetSettingAsync(string key, object? value, string? instanceId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InvokeUiAsync(() =>
        {
            var instance = Owner(key, instanceId);

            if (instance is not null)
            {
                Settings.SetInstanceUserPreference(key, value, Instance: instance);
            }
            else
            {
                Settings.Set(key, value);
            }

            return true;
        });
    }

    internal static Task<T> InvokeUiAsync<T>(Func<T> action)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            if (dispatcher.CheckAccess())
            {
                return Task.FromResult(action());
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        return Task.FromResult(action());
    }
}
