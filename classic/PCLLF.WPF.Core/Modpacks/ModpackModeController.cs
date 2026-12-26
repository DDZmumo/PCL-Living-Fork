// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLCS;

// LF-only ModModpackMode.vb at f4aa0fae62c3ee8af24c81e61844c8fdd13c8983,
// under MPL-2.0 for PCLLF-original code; absent from fixed PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8.
// No equivalent CE stable 1a7653127d578efdb2a9388999a3fdc67d9e49d5 pack-mode
// implementation is reused. Original LF page identities and WPF views are hosted.
public sealed partial class ModpackModeController<TPage, TFolder, TInstance>
    where TPage : class where TInstance : class {
    public const string SettingKey = "LivingModpackMode", ExportMarkerKey = "LivingModpackExported";
    private readonly ModpackModeHost<TPage, TFolder, TInstance> host;
    public TPage? CompactSettings;
    public int FolderScopeRevision;
    public ModpackModeController(ModpackModeHost<TPage, TFolder, TInstance> host) { this.host = host; }
    public bool CanEnable => host.Setting(ExportMarkerKey);
    public TPage LauncherSettingsPage() {
        if (!Enabled) {
            TPage? page = host.SystemPage();
            if (page is null) { page = host.CreateSystemPage(); host.SetSystemPage(page); }
            return page;
        }
        return CompactSettings ??= host.CreateCompactPage();
    }
    public static bool ConfirmChange(bool current, bool desired, Func<bool, bool> confirm) => current == desired ? current : confirm(desired) ? desired : current;
    private int Message(string text, string title, string button1 = "确定", string button2 = "", bool warn = false) =>
        host.Message(new ModpackMessage { Text = text, Title = title, Button1 = button1, Button2 = button2, IsWarn = warn });
    public bool ShowWarning(bool enable) {
        string message = enable ?
            "开启 PCL Living Fork 整合包模式后，将隐藏下载和更多，版本选择仅显示本目录的整合包游戏，不提供新建、添加或导入入口，设置也会精简。\r\n\r\n原有的其他游戏文件夹和收藏记录会保留。之后可在 设置 → 启动器 中关闭此模式。是否继续？" :
            "关闭 PCL Living Fork 整合包模式后，将恢复普通启动器界面，允许选择版本并使用下载、更多和完整设置。\r\n\r\n修改版本或组件可能影响整合包正常运行；关闭模式不会删除游戏文件。是否继续？";
        return Message(message, enable ? "开启整合包模式" : "关闭整合包模式", enable ? "开启" : "关闭", "取消", true) == 1;
    }
    public void OnChanged(object? value) => host.RunInUi(() => {
        host.RefreshHidden(); ApplyVisibility(); host.UpdateTitle(); host.RefreshLaunchButtons(); RefreshFolderScope();
        if (host.CurrentPageIsSetup()) host.ChangeToSystemPage();
    });
    public string? DisplayTitle(string? title) => Enabled ? (string.IsNullOrWhiteSpace(title) ? host.LauncherDisplayName() : title) + " - 整合包模式" : title;
    public void ApplyVisibility(Window? main = null) {
        main ??= host.MainWindow();
        bool active = Enabled, force = host.ForceShow();
        if (main is not null) ApplyHeader(host.Header(main));
        ModpackModeSetupView? setup = host.Setup();
        if (setup is not null) {
            setup.Launch.Visibility = active || force || !host.Setting("UiHiddenSetupLaunch") ? Visibility.Visible : Visibility.Collapsed;
            setup.System.Visibility = active || force || !host.Setting("UiHiddenSetupSystem") ? Visibility.Visible : Visibility.Collapsed;
            setup.UI.Visibility = Restricted(PackFeature.Personalization) || (!force && host.Setting("UiHiddenSetupUi")) ? Visibility.Collapsed : Visibility.Visible;
            setup.Link.Visibility = Visibility.Collapsed;
            int visible = new[] { setup.Launch, setup.System, setup.UI }.Count(item => item.Visibility == Visibility.Visible);
            setup.ItemsPanel.Visibility = active || force || visible >= 2 ? Visibility.Visible : Visibility.Collapsed;
            // The classic title adapter also resolves LF's extra sections after the legacy rows.
            setup.SystemTitle(active ? "启动器" : "其他");
            IEnumerable<UIElement>? buttons = setup.SystemButtons();
            if (buttons is not null) foreach (UIElement button in buttons) button.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        }
        ModpackModeLaunchView? launch = host.Launch();
        if (launch is not null) {
            bool showManagement = force || !host.Setting("UiHiddenFunctionSelect");
            launch.Version.Visibility = showManagement && Policy?.Locked(PackFeature.Switch) != true ? Visibility.Visible : Visibility.Collapsed;
            if (!showManagement) launch.More.Visibility = Visibility.Collapsed;
            ApplyLaunchLayout(launch.More);
        }
        ApplyInstanceVisibility();
    }
    public void ApplyInstanceVisibility() {
        Visibility hidden = HideModDownload ? Visibility.Collapsed : Visibility.Visible;
        ModpackModeInstanceView view = host.Instance();
        bool isMmc = view.IsMmcContext?.Invoke() == true;
        if (view.Export is not null) view.Export.Visibility = (Policy is null && isMmc) || !Restricted(PackFeature.Export) ? Visibility.Visible : Visibility.Collapsed;
        view.RefreshOverview(); view.RefreshModify();
        if (view.ModDownload is not null) {
            view.ModDownload.Visibility = hidden; view.ModHintDownload!.Visibility = hidden;
            HideButtonColumn(view.ModDownload); HideButtonColumn(view.ModHintDownload);
            view.ModEmptyHint!(Policy?.Locked(PackFeature.Mods) == true ? "作者已将模组设为只读。可在设置 → 启动器解除限制。" : HideModDownload ? "你可以从本地文件安装 Mod，或打开 Mod 文件夹。" :
                "你可以下载新的 Mod，或者从已经下载好的文件安装 Mod。\n如果你已经安装了 Mod，可能是版本隔离设置有误，请在设置中调整版本隔离选项。");
        }
        view.RefreshDisabledDownload?.Invoke();
        view.RefreshInstanceSidebar?.Invoke();
    }
    public void HideButtonColumn(FrameworkElement button) {
        if (button.Parent is not Grid parent) return;
        ColumnDefinition column = parent.ColumnDefinitions[Grid.GetColumn(button)];
        column.SharedSizeGroup = HideModDownload ? null : "Button";
        column.Width = HideModDownload ? new GridLength(0) : GridLength.Auto;
    }
    public void ApplyHeader(ModpackModeHeaderView view) {
        bool active = Enabled, force = host.ForceShow();
        bool Hidden(string key) => !force && LauncherVisibility.PageHidden(key, host.Setting, classic: true);
        view.Download.Visibility = BlocksPage(host.Routes.Download) || Hidden("UiHiddenPageDownload") ? Visibility.Collapsed : Visibility.Visible;
        view.Link.Visibility = BlocksPage(host.Routes.Link) || Hidden("UiHiddenPageLink") ? Visibility.Collapsed : Visibility.Visible;
        view.Other.Visibility = BlocksPage(host.Routes.Other) || Hidden("UiHiddenPageOther") ? Visibility.Collapsed : Visibility.Visible;
        if (view.Favorites is not null) view.Favorites.Visibility = BlocksPage(host.Routes.Favorites) || Hidden("UiHiddenPageFavorites") ? Visibility.Collapsed : Visibility.Visible;
        view.Setup.Visibility = active || !Hidden("UiHiddenPageSetup") ? Visibility.Visible : Visibility.Collapsed;
        view.Panel.Visibility = active || view.Download.Visibility == Visibility.Visible || view.Link.Visibility == Visibility.Visible ||
            view.Setup.Visibility == Visibility.Visible || view.Other.Visibility == Visibility.Visible || view.Favorites?.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        view.SetupText("设置");
    }
    public static void ApplyLaunchLayout(FrameworkElement more) { Grid.SetColumn(more, 3); Grid.SetColumnSpan(more, 1); }
    public List<TFolder> CreatePackFolderList() => new() { host.CreateFolder("整合包文件夹", host.PackFolder(host.BaseFolder())) };
    public bool AllowsInstance(string folder) => !Enabled || host.IsPackVersion(host.BaseFolder(), folder);
    public void RefreshFolderScope() {
        int revision = Interlocked.Increment(ref FolderScopeRevision);
        bool packMode = Enabled;
        string folder = host.MinecraftFolder();
        string? selectedName = host.ReadSelectedName(folder);
        host.ForceInstanceRefresh(); host.StartFolderList(); host.RefreshSelect();
        host.RunInNewThread(() => {
            try {
                host.WaitFolderList(); host.RunInstanceList(folder);
                List<TInstance> instances = host.Instances().Where(instance => !host.InstanceError(instance)).ToList();
                TInstance? selected = instances.FirstOrDefault(instance => string.Equals(host.InstanceName(instance) ?? "", selectedName ?? "", StringComparison.Ordinal)) ?? instances.FirstOrDefault();
                host.RunInUi(() => {
                    if (revision != FolderScopeRevision || packMode != Enabled || !PathUtils.IsSame(folder, host.MinecraftFolder())) return;
                    host.SelectInstance(selected); host.RefreshLaunchPage(true, false); host.RefreshLaunchButtons();
                });
            } catch (Exception error) { if (!error.IsCanceled()) Logger.Warn(error, "刷新整合包文件夹范围失败"); }
        }, "Refresh Modpack Folder Scope");
    }
    public void ConfigureExport(string exportRoot, bool includeLauncher, bool packMode) {
        if (!includeLauncher) return;
        host.WriteIni(Path.Combine(exportRoot, "PCL", "Setup.ini"), ExportMarkerKey, true);
        host.WriteIni(Path.Combine(exportRoot, "PCL", "Setup.ini"), SettingKey, packMode);
    }
}
