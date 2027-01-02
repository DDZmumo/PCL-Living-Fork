// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    internal async Task ResetPage(Route page)
    {
        var label = Group.For(page).Pages.First(p => p.Page == page).Label;
        var token = Token;
        var selected = vm.Selected;
        if (!await vm.Confirm("初始化本页设置", $"将「{label}」中的设置恢复为默认值？")) return;
        if (token.IsCancellationRequested || page == Route.GameOptions && !ReferenceEquals(selected, vm.Selected)) return;
        var defaults = new WorkspaceData();
        switch (page)
        {
            case Route.GameOptions when vm.Selected != null:
                var instance = Data.For(vm.Selected);
                instance.Memory = 0; instance.Fullscreen = null; instance.Wallpaper = null;
                instance.AutomaticMemory = false; instance.GarbageCollector = null;
                instance.PersonalIndependent = false;
                instance.AutoServer = "";
                instance.DisableModUpdates = false;
                instance.CompactBeforeLaunch = null;
                instance.Information = instance.WindowTitle = instance.JvmArguments = instance.GameArguments = "";
                vm.ApplyGamePreferences();
                break;
            case Route.Launch:
                Data.CompactBeforeLaunch = false;
                Data.Isolation = defaults.Isolation; Data.Priority = defaults.Priority;
                Data.WindowTitle = ""; Data.Information = defaults.Information;
                Data.Visibility = null; Data.Minimize = false; Data.Memory = defaults.Memory;
                Data.Fullscreen = false; Data.WindowMode = 1; Data.AutomaticMemory = false;
                Data.WindowWidth = defaults.WindowWidth; Data.WindowHeight = defaults.WindowHeight;
                Data.JvmArguments = Data.GameArguments = ""; Data.GarbageCollector = defaults.GarbageCollector;
                vm.AutoFill = vm.ShowLog = false; vm.CheckMods = Data.ConfirmStop = true;
                break;
            case Route.Appearance:
                vm.Expanded = false; Data.Motion = true; Data.VisualMode = 1;
                Data.Wallpaper = ""; vm.PanelOpacity = Data.Opacity = defaults.Opacity;
                Data.HiddenFeatures = []; vm.RevealHidden = false;
                Data.RecentWorlds = defaults.RecentWorlds; vm.UpdateRecent();
                ResetAppearance();
                vm.ApplyGamePreferences();
                break;
            case Route.DownloadSettings:
                Data.Parallelism = defaults.Parallelism;
                Data.DownloadLimitKiB = defaults.DownloadLimitKiB;
                Data.GameFilesSource = defaults.GameFilesSource;
                Data.GameListSource = defaults.GameListSource;
                Data.ApplyDownloadSettings();
                break;
            case Route.System:
                Data.DebugDetails = defaults.DebugDetails;
                Data.ShowModUpdateBanner = defaults.ShowModUpdateBanner;
                Data.DefaultChinese = defaults.DefaultChinese;
                Data.BackgroundNotifications = defaults.BackgroundNotifications;
                Data.AnnouncementPreference = defaults.AnnouncementPreference;
                Data.CacheFolder = defaults.CacheFolder;
                break;
            case Route.Experiments: Data.Timing = Data.FastPrepare = false; break;
            default: return;
        }
        if (!vm.TrySave()) return;
        vm.Redraw();
        vm.Notify("已初始化" + label + "设置！");
    }
}
