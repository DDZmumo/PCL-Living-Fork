// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCL;

public static partial class ModLauncherUpdate {
    private const string IgnoredUpdateTagKey = "ToolLauncherUpdateIgnoredTag";
    private static string ReadIgnoredTag() => Settings.Get<string>(IgnoredUpdateTagKey);

    private static LauncherDeferredUpdateSession.Policy DeferredUpdatePolicy() =>
        new(FormMain.CurrentUpdateLogIdentity, (int)PreferredUpdateChannel(), (int)PreferredUpdateSource());

    internal static LauncherDeferredUpdateSession.Check CaptureDeferredUpdateCheck() =>
        Updates.Deferred.Capture(DeferredUpdatePolicy());

    internal static string DeferredUpdateTag() =>
        Updates.DeferredUpdateTag(DeferredUpdatePolicy(), CurrentVersion, ReadIgnoredTag);

    internal static LauncherDeferredUpdateSession.Offer ReadDeferredUpdate() =>
        Updates.ReadDeferredUpdate(DeferredUpdatePolicy(), CurrentVersion);

    internal static void RememberDeferredUpdate(LauncherDeferredUpdateSession.Check check, JObject release, UpdateSource source) {
        if (Updates.Deferred.Complete(check, DeferredUpdatePolicy(), release, (int)source))
            RefreshDeferredUpdateIndicator();
    }

    internal static void ClearDeferredUpdate(LauncherDeferredUpdateSession.Check check) =>
        RememberDeferredUpdate(check, null, (UpdateSource)check.Policy.PreferredSource);

    internal static void ResetDeferredUpdateIndicator() {
        Updates.Deferred.Invalidate();
        RefreshDeferredUpdateIndicator();
    }

    private static void RefreshDeferredUpdateIndicator() {
        if (UpdateHost is { } host) host.RefreshUpdateIndicator();
        else ModBase.RunInUi(RefreshDeferredUpdateButton);
    }

    internal static void ReopenDeferredUpdate() {
        var pending = ReadDeferredUpdate();
        if (pending is not null)
            RequestSelectedUpdate(pending.Release, (UpdateSource)pending.Source);
        else CheckForUpdates(false); // A saved ignored tag may predate this process's catalogue.
    }
}
