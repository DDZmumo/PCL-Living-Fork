// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Windows;

namespace PCLCS.Agent;

/// <summary>
/// STA-safe WPF clipboard access
/// used by the Main agent platform bridge without coupling PCLLF.WPF.Core to Agent NuGet packages.
/// </summary>
public static class WindowsAgentPlatformHelpers
{
    public static Task<string?> ReadClipboardTextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RunOnStaAsync(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);
    }

    public static Task WriteClipboardTextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RunOnStaAsync(() =>
        {
            Clipboard.SetText(text ?? string.Empty);
            return true;
        });
    }

    private static Task<T> RunOnStaAsync<T>(Func<T> action)
    {
        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            if (dispatcher.CheckAccess())
            {
                return Task.FromResult(action());
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return Task.FromResult(action());
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(action()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

}
