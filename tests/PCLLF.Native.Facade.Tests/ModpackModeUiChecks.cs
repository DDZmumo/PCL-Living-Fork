// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using PCL;
using PCLCS;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;
using ModeController = PCLCS.ModpackModeController<System.Windows.FrameworkElement, PCL.ModMinecraft.McFolder, PCL.ModMinecraft.McInstance>;

namespace PCLLF.Native.Facade.Tests;

internal static partial class ModpackModeChecks {
    // Exercise the native controller and current Glass controls. The old shell's static
    // page fields, MyRadioButtons and absolute grid row numbers are no longer present.
    private static (PageInstanceExport Export, FrameworkElement Overview) CheckUi(Scope scope) {
        object marker = Entry("LivingModpackExported"), entry = Entry("LivingModpackMode");
        M(62, Native.Get(marker, "Source")!.ToString() == "Normal" && Equals(Native.Get(marker, "DefaultValue"), false));
        scope.SetCache("LivingModpackMode", true);
        M(64, !Enabled);
        scope.SetCache("LivingModpackExported", true);
        M(68, Native.Get(entry, "Source")!.ToString() == "Normal" && Equals(Native.Get(entry, "DefaultValue"), false));
        foreach (bool current in new[] { false, true }) foreach (bool accepted in new[] { false, true }) {
            int calls = 0;
            bool result = ModModpackMode.ConfirmChange(current, !current, desired => { calls++; M(48, desired != current); return accepted; });
            M(50, calls == 1 && result == (accepted ? !current : current));
            bool same = ModModpackMode.ConfirmChange(current, current, _ => { calls++; return false; });
            M(52, calls == 1); M(53, same == current);
        }
        var service = (ModeController)Native.Field(Mode, "Service").GetValue(null)!;
        var header = new ModpackModeHeaderView { Panel = new StackPanel(), Download = new Border(), Link = new Border(),
            Setup = new Border(), Favorites = new Border(), Other = new Border(), SetupText = _ => { } };
        var setup = new ModpackModeSetupView { Launch = new Border(), System = new Border(), UI = new Border(),
            Link = new Border(), ItemsPanel = new Border(), SystemTitle = _ => { }, SystemButtons = () => null };
        var launch = new ModpackModeLaunchView { Version = new Border(), More = new Border() };
        scope.Replace(scope.Host, "Setup", new Func<ModpackModeSetupView?>(() => setup));
        scope.Replace(scope.Host, "Launch", new Func<ModpackModeLaunchView?>(() => launch));
        var overview = scope.Keep(new PageInstanceOverall());
        var owner = new ModMinecraft.McInstance(Path.Combine(scope.Launcher, ".minecraft", "versions", "fixture"));
        var lead = new GlassInstanceHeader(owner) { Info = "synthetic header details" };
        Native.Set(overview, "InstanceHeaderItem", lead);
        Native.Set(overview, "OriginalHeaderInfo", lead.Info);
        scope.Global("FrmInstanceOverall", overview);
        var mods = scope.Keep(new PageInstanceMod());
        scope.Global("FrmInstanceMod", mods);
        var options = scope.Keep(new GlassLaunchOptionsPage(null!, owner));
        var isolation = (System.Windows.Controls.ComboBox)Native.Get(options, "_instanceIsolation")!;
        var preferences = Native.Entries.Keys.Cast<string>().Where(key => key.StartsWith("UiHidden", StringComparison.Ordinal))
            .ToDictionary(key => key, Cached);
        foreach (bool force in new[] { false, true }) {
            Native.Field(typeof(LauncherAppearanceSettings), "<HiddenForceShow>k__BackingField").SetValue(null, force);
            scope.SetCache("LivingModpackMode", true);
            CheckWarnings(true);
            M(102, service.CanChangeMinecraft("26.2", "26.2") && !service.CanChangeMinecraft("26.2", "26.1"));
            M(104, service.DisplayTitle("LivingPCL") == "LivingPCL - 整合包模式" && service.DisplayTitle("Custom") == "Custom - 整合包模式");
            service.ApplyVisibility(); service.ApplyHeader(header);
            M(107, Hidden(header.Download) && Hidden(header.Link) && Hidden(header.Other) && Visible(header.Setup) && Visible(header.Panel));
            M(108, Hidden(setup.UI) && Hidden(setup.Link) && Visible(setup.Launch) && Visible(setup.System));
            M(109, Visible(launch.Version)); M(110, Grid.GetColumnSpan(launch.More) == 1);
            M(111, Hidden(Part<UIElement>(overview,"BtnManageDelete")) && Hidden(Part<UIElement>(overview,"BtnDisplayStar")) && lead.Info == "");
            M(112, lead.Children.OfType<Image>().Single().Stretch == System.Windows.Media.Stretch.Uniform);
            M(113, ModModpackMode.NormalizeInstancePage(FormMain.PageSubType.InstanceExport) == FormMain.PageSubType.InstanceOverall &&
                ModModpackMode.NormalizeInstancePage(FormMain.PageSubType.InstanceModify) == FormMain.PageSubType.InstanceModify);
            M(116, service.NormalizeInstancePage(2) == 2 && service.NormalizeInstancePage(5) == 0);
            foreach (string name in new[] { "BtnManageDownload", "BtnHintDownload" }) M(117, Hidden(Part<UIElement>(mods, name)));
            M(120, Visible(isolation) && isolation.IsEnabled);
            foreach (var route in new[] { FormMain.PageType.Download, FormMain.PageType.Other, FormMain.PageType.Link, FormMain.PageType.Favorites })
                M(125, ModModpackMode.BlocksPage(route));
            foreach (var route in new[] { FormMain.PageType.Launch, FormMain.PageType.Setup, FormMain.PageType.InstanceSetup })
                M(129, !ModModpackMode.BlocksPage(route));
            var page = scope.Keep(service.LauncherSettingsPage());
            M(133, page is PageSetupModpack);
            Native.Check(ModModpackMode.NormalizeSetupPage(FormMain.PageSubType.SetupUpdate) == FormMain.PageSubType.SetupSystem,
                "Pack mode still routes to launcher updates.");
            var folders = (System.Collections.IEnumerable)Native.Static("PCL.GlassShellIntegration", "GameFolderSidebar")!;
            var folder = folders.Cast<object>().Single(x => !(bool)Native.State(x.GetType(),"IsHeader").GetValue(x)!);
            M(137, Native.State(folder.GetType(),"ContextRequested").GetValue(folder) is null && !((System.Collections.IEnumerable)Native.State(folder.GetType(),"Actions").GetValue(folder)!).Cast<object>().Any());
            string root = Path.Combine(scope.Launcher, ".minecraft");
            M(139, Native.Full((string)Native.State(folder.GetType(),"ToolTip").GetValue(folder)!) == Native.Full(root));
            foreach (string relative in new[] { @"versions\Allowed\", @"versions\Nested\Other\", @"unrelated\Other\" })
                M(142, service.AllowsInstance(Path.Combine(root,relative)) == (relative == @"versions\Allowed\"));
            object? shared = Cached("LaunchFolders");
            M(146, service.CreatePackFolderList().Count == 1 && Equals(shared, Cached("LaunchFolders")));
            Native.Call(page.GetType(), "PageLoaded", page);
            M(149, Enabled && Part<TextBlock>(page, "LabBrand").Text == ModBase.LauncherDisplayName &&
                Part<TextBlock>(page, "LabVersion").Text == ModBase.VersionBaseName);
            var inline = Part<ContentControl>(page, "PackPolicySlot");
            int windows = System.Windows.Application.Current.Windows.Count;
            var versionPanel = Part<StackPanel>(page, "VersionContents");
            var actions = versionPanel.Children.OfType<WrapPanel>().Single();
            var detailsButton = Part<Button>(page, "BtnViewPackPolicy");
            var unlockButton = Part<Button>(page, "BtnUnlockPack");
            Native.Check(actions.Children.Contains(detailsButton) && actions.Children.Contains(unlockButton) &&
                versionPanel.Children.Contains(inline), "Modpack actions must stay inside the launcher version card.");
            detailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var details = inline.Content;
            unlockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(details is FrameworkElement && inline.Content is FrameworkElement &&
                !ReferenceEquals(details, inline.Content) && Enabled && windows == System.Windows.Application.Current.Windows.Count,
                "Viewing a rule or opening unlock must remain on this page and leave restrictions enabled");
            M(150, Part<GlassSettingGroup>(page, "CardLauncher").Title.Length > 0);
            M(151, page.FindName("CheckModpackMode") == null && unlockButton.IsEnabled);
            foreach (string name in new[] { "BtnSystemUpdate","ComboSystemActivity","BtnSystemSettingImp","BtnSystemSettingExp","CardDebug" })
                M(152, page.FindName(name) is null);
            M(153, page.FindName("TextSystemCache") is not null);
            scope.SetCache("LivingModpackMode", false);
            CheckWarnings(false);
            M(156, service.CanChangeMinecraft("26.2", "26.1")); M(157, service.DisplayTitle("LivingPCL") == "LivingPCL");
            service.ApplyVisibility(); service.ApplyHeader(header);
            M(161, Visible(header.Download) && Visible(header.Other));
            M(162, Visible(setup.UI) && Visible(launch.Version));
            M(163, Visible(Part<UIElement>(overview,"BtnManageDelete")) && Visible(Part<UIElement>(overview,"BtnDisplayStar")) && lead.Info == "synthetic header details");
            M(164, Visible(isolation));
        }
        var system = scope.Keep((PageSetupSystem)service.LauncherSettingsPage());
        M(166, system.FindName("CheckModpackMode") is CheckBox);
        system.RefreshModpackSwitch(); M(171, Visible(Part<CheckBox>(system,"CheckModpackMode")));
        scope.SetCache("LivingModpackExported", false);
        system.RefreshModpackSwitch();
        M(174, Hidden(Part<CheckBox>(system,"CheckModpackMode")) && Hidden(Part<UIElement>(system,"LabModpackMode")));
        // The normal shell moved the version label to its dedicated updates page.
        using (var updates = new GlassLauncherUpdatePage()) {
            object view = Native.Get(updates, "_view")!;
            Native.Call(view.GetType(), "Pull", view);
            M(177, ((TextBlock)Native.Get(view, "_subtitle")!).Text == ModBase.VersionBaseName &&
                ModBase.VersionBaseName.Length > 0);
        }
        M(236, Part<FrameworkElement>(system, "LabModpackMode").Parent is not null);
        M(237, system.FindName("PanDonate") is null);
        foreach (var pair in preferences) M(178, Equals(pair.Value, Cached(pair.Key)));
        var export = scope.Keep(new PageInstanceExport());
        var option = Part<CheckBox>(export,"CheckOptionsModpackMode");
        M(181, option.IsChecked == true && ((ExportOption)option.Tag).DefaultChecked);
        var launcher = Part<CheckBox>(export, "CheckOptionsPcl");
        launcher.IsChecked = false; M(183, Hidden((UIElement)option.Parent));
        launcher.IsChecked = true; M(185, Visible((UIElement)option.Parent));
        return (export, overview);

        static bool Hidden(UIElement element) => element.Visibility == Visibility.Collapsed;
        static bool Visible(UIElement element) => element.Visibility == Visibility.Visible;
        static void CheckWarnings(bool active) {
            foreach (string action in new[] { "update", "delete", "install" }) foreach (bool accept in new[] { false, true }) {
                int calls = 0;
                bool result = ModModpackMode.ConfirmModAction(action, value => { calls++; M(39,value == action); return accept; });
                M(41, result == (active ? accept : true) && calls == (active ? 1 : 0));
            }
        }
    }
}
