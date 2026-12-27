// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows.Media;
using MeloongCore;
using PCLCS.Applications;
using PCLLF.Presentation.Launch;

namespace PCL;

internal sealed partial class OnboardingBackend
{
#if NEURO_SCENE
    internal const string OnboardingStepSetting = PCLCS.LfRegistryStorage.NeuroOnboardingStep;
    internal const string OnboardingTourSetting = PCLCS.LfRegistryStorage.NeuroOnboardingTour;
#else
    internal const string OnboardingStepSetting = "UiOnboardingStep";
    internal const string OnboardingTourSetting = "UiOnboardingTour";
#endif
    private static readonly object OnboardingProgressSync = new();

    public OnboardingProgress ReadProgress()
    {
        try
        {
            lock (OnboardingProgressSync)
            {
                var step = (OnboardingStep)Settings.Get<int>(OnboardingStepSetting);
                if (!Enum.IsDefined(step)) step = OnboardingStep.NotOffered;
                return new(step, Settings.Get<int>(OnboardingTourSetting));
            }
        }
        catch (Exception error)
        {
            Logger.Warn(error, "读取新手引导进度失败");
            return new(OnboardingStep.NotOffered);
        }
    }

    public void SaveProgress(OnboardingProgress progress)
    {
        try
        {
            lock (OnboardingProgressSync)
            {
                SaveOnboardingSetting(OnboardingTourSetting, progress.TourIndex);
                SaveOnboardingSetting(OnboardingStepSetting, (int)progress.Step);
            }
        }
        catch (Exception error)
        {
            Logger.Warn(error, "保存新手引导进度失败");
        }
    }

    private static void SaveOnboardingSetting(string key, int value)
    {
        // Set writes changes synchronously. An equal cached value can also be
        // a default or the result of a failed write, so save it explicitly.
        bool matchesCache = Settings.Get<int>(key) == value;
        Settings.Set(key, value);
        if (matchesCache)
            Settings.Entries[key].Save();
    }

    public OnboardingAccount ReadAccount()
    {
        try
        {
            if (GlassSkinSites.RoleSelectionPending)
                return new(false, "", "外置登录", null);

            var account = LauncherApplicationServices.Accounts.ReadSnapshot();
            var (kind, method) = account.Provider switch
            {
                AccountProvider.Microsoft => ("Ms", "正版登录"),
                AccountProvider.Nide => ("Nide", "统一通行证"),
                AccountProvider.Auth => ("Auth", ReadOnboardingExternalServerName()),
                _ => ("Legacy", "离线登录")
            };
            if (kind != "Legacy" && !account.Authenticated)
                return new(false, "", method, null);

            var skins = LauncherSkinSessions.Skins;
            LegacySkinRequest? request = kind == "Legacy" ? null : skins.Input(kind);
            string name = request is { } input ? input.Name : skins.OfflineAccountName();
            if (string.IsNullOrWhiteSpace(name))
                return new(false, "", method, null);

            ImageSource? avatar = null;
            try { avatar = LauncherSkinSessions.Avatar(kind, request ?? skins.Input(kind)); }
            catch (Exception error) { Logger.Warn(error, "读取新手引导账号头像失败"); }

            return new(true, FormatOnboardingAccountText(name, 100), method, avatar);
        }
        catch (Exception error)
        {
            Logger.Warn(error, "读取新手引导账号失败");
            return new(false, "", "", null);
        }
    }

    private static string ReadOnboardingExternalServerName()
    {
        try
        {
            string? name = GlassSkinSites.CurrentForLaunch()?.Site.Name;
            if (!string.IsNullOrWhiteSpace(name))
                return FormatOnboardingAccountText(name, 60);
        }
        catch (Exception error)
        {
            Logger.Warn(error, "读取外置登录服务器名称失败");
        }
        return "外置登录";
    }

    private static string FormatOnboardingAccountText(string text, int maxLength)
    {
        string line = text.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        return line.Length <= maxLength ? line : line[..maxLength];
    }
}
