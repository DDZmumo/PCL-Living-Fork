// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Threading.Tasks;
using PCLCS.Applications;

namespace PCL;

public static partial class ModLauncherUpdate
{
    internal sealed class CurrentReleaseNotes
    {
        internal string Version = "", Markdown = "", Url = "";
        internal bool FromRelease;
    }

    internal static bool UsesPublishedReleaseNotes(string version, bool prerelease, ModBase.BuildTypes buildType) =>
        LauncherUpdateVersion.UsesPublishedReleaseNotes(version, prerelease, buildType == ModBase.BuildTypes.Release);

    internal static CurrentReleaseNotes ReadCurrentReleaseNotes(string version, string summary, UpdateSource source, UpdateTransport transport = null)
    {
        var notes = Updates.ReadCurrentReleaseNotes(version, summary, (LauncherUpdateSource)source, transport ?? new UpdateTransport());
        return new CurrentReleaseNotes { Version = notes.Version, Markdown = notes.Markdown, Url = notes.Url, FromRelease = notes.FromRelease };
    }

    internal static bool TryShowCurrentReleaseNotes(bool automatic, string summary, UpdateTransport transport = null)
    {
        if (automatic && FormMain.IsCurrentUpdateLogSuppressed) return true;
        // Automatic notes open once the startup splash has gone, using what it preloaded when available.
        if (automatic && !GlassStartupPreload.WaitForInterface()) return true;
        CurrentReleaseNotes preloaded = automatic ? GlassStartupPreload.TakeNotes() : null;
        CurrentReleaseNotes notes = preloaded is { FromRelease: true } ? preloaded
            : UsesPublishedReleaseNotes(ModBase.VersionBaseName, ModBase.ReleaseBaselineIsPrerelease, ModBase.BuildType)
            ? ReadCurrentReleaseNotes(ModBase.VersionBaseName, summary, PreferredUpdateSource(), transport)
            : new CurrentReleaseNotes { Version = ModBase.VersionBaseName, Markdown = summary ?? "", Url = ModBase.LauncherReleasesUrl };
        var content = new LauncherReleaseNotes(notes.Version, notes.Markdown, notes.Url, notes.FromRelease);
        var presentation = PresentAsync();
        // Startup waits on its worker. A direct dispatcher call must leave the dispatcher free
        // to finish a pending handoff or close a different update dialog.
        if (presentation.IsCompleted || System.Windows.Application.Current?.Dispatcher.CheckAccess() != true)
            presentation.GetAwaiter().GetResult();
        return true;

        async Task PresentAsync() {
            try {
                await UpdateHost.ShowReleaseNotesAsync(content, automatic, preloaded is { FromRelease: true } ? ThisShell : null)
                    .ConfigureAwait(false);
            } catch (OperationCanceledException) { }
            catch (Exception error) { MeloongCore.Logger.Warn(error, "无法打开启动器更新说明"); }
            finally {
                if (preloaded is { FromRelease: true }) GlassStartupPreload.TakeNotesView();
            }
        }
    }

    private static void ShowReleaseNotes(LauncherReleaseNotes notes, bool automatic, bool reusePreloaded)
    {
        if (automatic && FormMain.IsCurrentUpdateLogSuppressed) return;
        ReleaseNotesPromptView prebuilt = reusePreloaded ? GlassStartupPreload.TakeNotesView() : null;
        string caption = "基于 PCL 官方开源版的第三方版本。\r\n" +
            (notes.FromRelease ? "以下为当前版本的完整发布说明。" : "以下为当前版本的本地简述。");
        int choice = ModMain.MyMsgBoxConfirmContent(caption, ModBase.LauncherDisplayName + " " + notes.Version + " 更新说明", "确定",
            () => prebuilt ?? new ReleaseNotesPromptView(notes.Markdown, FormMain.IsCurrentUpdateLogSuppressed, FormMain.PersistUpdateLogSuppression),
            CancelText: "查看发布页", IsWarn: false);
        if (choice == 2) ModBase.OpenWebsite(notes.Url);
    }
}
