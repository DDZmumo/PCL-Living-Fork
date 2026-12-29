// SPDX-License-Identifier: MPL-2.0
extern alias classicWpf;
extern alias classic;
using PCLCS;
using GlassSegmentBar = PCL.GlassSegmentBar;
using System.Windows;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Modern = PCLCS.ModpackModeController<object, string, object>;
using Classic = classicWpf::PCLCS.ModpackModeController<object, string, object>;

namespace PCLLF.Native.Facade.Tests;

internal static class ModpackPolicyChecks {
    // Attach the real panels to a page-sized test surface. No dialogs or native input.
    private static void CheckPanels(bool classic) {
        string shell = classic ? "classic" : "modern";
        var surface = new System.Windows.Controls.Border { Padding = new Thickness(18) };
        if (classic) classic::PCL.ModModpackMode.StylePackPanel(surface);
        else {
            surface.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
            new PCL.GlassPageResources(surface).ApplyPalette();
        }
        surface.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "GlassPresentationPopup");
        var source = new ModpackPolicy();
        var current = source;
        int windowCount = System.Windows.Application.Current.Windows.Count;
        void Close() => surface.Child = null;
        void Changed(ModpackPolicy value) => current = value;
        void ShowEditor() => surface.Child = classic
            ? classic::PCL.WorkbenchPackPolicyPanel.Shared.Editor(current, Changed, Close)
            : PCL.WorkbenchPackPolicyPanel.Shared.Editor(current, Changed, Close);
        void ShowRestrictions(Action<bool>? confirm, Action? personalize = null) => surface.Child = classic
            ? classic::PCL.WorkbenchPackPolicyPanel.Shared.Restrictions(source, Close, confirm, personalize)
            : PCL.WorkbenchPackPolicyPanel.Shared.Restrictions(source, Close, confirm, personalize);
        ShowEditor();
        Layout("editor", 708);
        if (classic) {
            Native.Check(Descendants<classic::PCL.MyButton>(surface).Any(b => b.Text == "完成") &&
                Descendants<classic::PCL.MyCard>(surface).Any(), "Classic policy editor lost its native controls");
        } else {
            Native.Check(Descendants<PCL.GlassSettingRow>(surface).Count() == ModpackPolicy.Rules.Count &&
                Descendants<Button>(surface).Single(b => Equals(b.Content, "完成")).Style == PCL.GlassDialogControls.Style("GlassPrimaryCommand"),
                "Modern policy editor lost its shared settings rows or command style");
            var categories = Descendants<System.Windows.Controls.RadioButton>(surface).ToArray();
            Native.Check(categories.Length == ModpackPolicy.Rules.Select(rule => rule.Group).Distinct().Count() &&
                categories.All(item => item.Tag is System.Windows.Media.Geometry icon && !icon.Bounds.IsEmpty &&
                    item.ContentTemplate == surface.FindResource("GlassResourceSelectionCommand")),
                "Policy category icons or shared labels are missing.");
            void CheckCategoryRows() {
                var positions = categories.Select(item => item.TranslatePoint(default, surface)).ToArray();
                Native.Check(positions.GroupBy(point => point.Y).Select(row => row.Count()).SequenceEqual(new[] { 5, 4 }) &&
                    positions.Skip(5).Select(point => point.X).SequenceEqual(positions.Take(4).Select(point => point.X)) &&
                    categories.All(item => Equals(item.Content, System.Windows.Automation.AutomationProperties.GetName(item))),
                    "Policy categories should show full names in two aligned rows.");
            }
            CheckCategoryRows();
            Layout("editor-compact", 606);
            CheckCategoryRows();
        }
        var picker = Descendants<ComboBox>(surface).Single(field =>
            System.Windows.Automation.AutomationProperties.GetName(field) == "规则分类");
        var fields = Descendants<FrameworkElement>(surface).Where(element =>
            classic ? element is classic::PCL.WorkbenchPackPolicyPanel.AccessChoices : element is GlassSegmentBar)
            .ToDictionary(System.Windows.Automation.AutomationProperties.GetName);
        Native.Check(fields.Count == ModpackPolicy.Rules.Count, "Missing inline options");
        var protect = Descendants<CheckBox>(surface).Single();
        Native.Check(!protect.IsEnabled && protect.IsChecked == false, "Preview-only mode may not authorize changes");
        foreach (string name in ModpackPolicy.Rules.Select(r => r.Group).Distinct()) {
            Click(surface, name);
            Native.Check(Equals(picker.SelectedItem, name), "Group not selected: " + name);
            foreach (var rule in ModpackPolicy.Rules) {
                bool shown = true;
                for (FrameworkElement? element = fields[rule.Title]; element is not null; element = element.Parent as FrameworkElement)
                    shown &= element.Visibility == Visibility.Visible;
                Native.Check(shown == (rule.Group == name), "Incorrect visible group for " + rule.Title);
            }
        }
        Click(surface, "模组管理");
        Layout("mods", 324);
        Click(surface, "整包更新");
        Layout("updates", 485);
        Native.Check(picker.Visibility == Visibility.Visible && Equals(picker.SelectedItem, "整包更新"), "Narrow picker lost selection");
        var online = fields["在线更新"];
        if (online is classic::PCL.WorkbenchPackPolicyPanel.AccessChoices choices) {
            choices.Children.OfType<System.Windows.Controls.RadioButton>().Single(choice => Equals(choice.Content, "允许")).IsChecked = true;
        } else {
            var bar = (GlassSegmentBar)online;
            Click(bar, "允许");
            Native.Check(bar.SelectedLabel == "允许", "Permission segment did not update.");
        }
        Native.Check(protect.IsEnabled, "Update override is not configurable");
        protect.IsChecked = true;
        Native.Check(current.UpdateProtected && !source.UpdateProtected, "Live changes mutated the initial policy");
        Click(surface, "完成");
        Native.Check(surface.Child is null && current[PackFeature.OnlineUpdate] == PackAccess.Allow, "Editor did not close");
        ShowEditor();
        Click(surface, "恢复推荐");
        Native.Check(!current.UpdateProtected && !Descendants<CheckBox>(surface).Single().IsEnabled, "Reset left a stale override");
        Click(surface, "取消");
        Native.Check(surface.Child is null && current.UpdateProtected, "Cancel lost the initial options");
        foreach (bool? expected in new bool?[] { null, false, true }) {
            bool? result = null;
            ShowRestrictions(value => result = value);
            Native.Check(classic ? Descendants<classic::PCL.MyHint>(surface).Any() :
                Descendants<Button>(surface).Single(b => Equals(b.Content, "我已了解风险，解除限制")).Style ==
                    PCL.GlassDialogControls.Style("GlassCautionCommand"), "Missing workbench-specific unlock warning");
            Layout("unlock", 608);
            var remember = Descendants<CheckBox>(surface).Single();
            Native.Check(remember.IsChecked == false, "Remember must be opt-in");
            remember.IsChecked = expected == true;
            Click(surface, expected is null ? "取消" : "我已了解风险，解除限制");
            Native.Check(expected == result && surface.Child is null, "Unlock choice changed");
        }
        bool opened = false;
        ShowRestrictions(null, () => opened = true);
        Layout("restrictions", 608);
        if (!classic) {
            var rows = Descendants<PCL.GlassSettingRow>(surface).ToArray();
            Native.Check(rows.Length > 0 && rows.All(row => {
                var center = row.ActualHeight / 2;
                var status = row.Children.OfType<System.Windows.Controls.TextBlock>().Single();
                return row.Margin.Top >= 8 && row.Margin.Top == row.Margin.Bottom &&
                    Math.Abs(row.Title.TranslatePoint(new Point(0, row.Title.ActualHeight / 2), row).Y - center) < 1 &&
                    Math.Abs(status.TranslatePoint(new Point(0, status.ActualHeight / 2), row).Y - center) < 1;
            }), "Restriction labels must be centered between row separators.");
        }
        Click(surface, "打开可用的个性化设置");
        Native.Check(opened, "Allowed personalization has no direct route");
        Native.Check(windowCount == System.Windows.Application.Current.Windows.Count, "Inline panel opened another window");

        void Layout(string name, int width) {
            surface.Width = width;
            surface.Height = double.NaN;
            for (int i = 0; i < 2; i++) {
                surface.Measure(new System.Windows.Size(width, double.PositiveInfinity));
                surface.Arrange(new Rect(0, 0, width, surface.DesiredSize.Height));
                surface.UpdateLayout();
            }
            if (Environment.GetEnvironmentVariable("PCLLF_MODPACK_PREVIEW") is { Length: > 0 } dir)
                VisualAssetChecks.Render(surface, Path.Combine(dir, shell + "-" + name + ".png"), width, (int)Math.Ceiling(surface.ActualHeight));
        }

        static void Click(FrameworkElement dialog, string caption) {
            if (Descendants<classic::PCL.MyButton>(dialog).SingleOrDefault(b => b.Text == caption) is { } button)
                button.PerformClick();
            else if (Descendants<System.Windows.Controls.RadioButton>(dialog).SingleOrDefault(b =>
                System.Windows.Automation.AutomationProperties.GetName(b) == caption) is { } filter) filter.IsChecked = true;
            else Descendants<Button>(dialog).Single(x => Equals(x.Content, caption) ||
                System.Windows.Automation.AutomationProperties.GetName(x) == caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static IEnumerable<T> Descendants<T>(DependencyObject root) {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) {
                if (child is T match) yield return match;
                foreach (var descendant in Descendants<T>(child)) yield return descendant;
            }
        }
    }

    private sealed class SelectedBackup : IResourcePageBackupGroup<object> {
        public FrameworkElement Element { get; } = new System.Windows.Controls.Border();
        public string FolderName => "world";
        public IEnumerable<string> SelectedIds => ["fixture-backup"];
        public void ClearSelection(bool animate) { }
        public void Bind(object owner, string name, List<Newtonsoft.Json.Linq.JObject> points) { }
        public void PrefixTitle(string name) { }
    }

    private static void CheckMissingLoaderActions(ModpackPolicy policy) {
        var createRule = policy[PackFeature.Create];
        var switchRule = policy[PackFeature.Switch];
        var hint = new System.Windows.Controls.TextBlock();
        int installs = 0, launches = 0, selections = 0;
        var page = new InstanceModDisabledController {
            Download = new Button(), Version = new Button(), Hint = hint,
            Modpack = () => true, DownloadHidden = () => true, HiddenForceShow = () => false,
            SelectShowHidden = () => false, Resize = () => { },
            DownloadPage = () => installs++, LaunchPage = () => launches++, SelectPage = () => selections++
        };
        foreach (bool create in new[] { true, false })
        foreach (bool select in new[] { true, false }) {
            policy[PackFeature.Create] = create ? PackAccess.Allow : PackAccess.Disabled;
            policy[PackFeature.Switch] = select ? PackAccess.Allow : PackAccess.Disabled;
            page.Loaded();
            Native.Check((page.Download.Visibility == Visibility.Visible) == create &&
                (page.Version.Visibility == Visibility.Visible) == select &&
                hint.Text.Contains("转到下载页面") == create && hint.Text.Contains("版本选择") == select,
                "Missing-loader actions did not match create and switch rules");
            installs = launches = selections = 0;
            page.OpenDownload();
            page.OpenVersions();
            Native.Check(installs == (create ? 1 : 0) && launches == (select ? 1 : 0) && selections == launches,
                "Missing-loader navigation ignored policy");
        }
        policy[PackFeature.Create] = createRule;
        policy[PackFeature.Switch] = switchRule;
    }

    private static void CheckReadOnlyRename(ModpackPolicy policy) {
        int prompts = 0, denials = 0;
        var page = new ResourcePageController<object, InstanceResourceEntryData, object>(2, new(), new() {
            IsLocked = _ => false, HasRunningGame = () => false, ModpackEnabled = () => true,
            Hint = (_, _) => denials++,
            Input = (_, _, _, _, _) => { prompts++; policy[PackFeature.ResourcePacks] = PackAccess.ReadOnly; return "new.zip"; }
        }, null!) { Owner = new object(), CurrentRoot = "resourcepacks" };
        var entry = new InstanceResourceEntryData { Name = "old.zip" };
        policy[PackFeature.ResourcePacks] = PackAccess.ReadOnly;
        Native.Call(page.GetType(), "RenameEntry", page, entry);
        Native.Check(prompts == 0 && denials == 1 && !page.Busy, "Read-only rename opened the prompt");
        policy[PackFeature.ResourcePacks] = PackAccess.Allow;
        Native.Call(page.GetType(), "RenameEntry", page, entry);
        Native.Check(prompts == 1 && denials == 2 && !page.Busy, "Rename ignored permissions restored inside the prompt");
        policy[PackFeature.ResourcePacks] = PackAccess.Allow;
    }

    private static void CheckBackupDeletion(ModpackPolicy policy) {
        static ResourcePageButton Control() => new(new Button(), () => "", _ => { });
        var view = new ResourcePageView<object, InstanceResourceEntryData, object> {
            Root = new System.Windows.Controls.Border(), BtnBackupAll = Control(), BtnBackupRestore = Control(),
            BtnDelete = Control(), BtnUpdate = Control(), BtnExport = Control(), LabSelect = new(),
            RefreshSelectionBar = (count, _, _) => count
        };
        int started = 0;
        var controller = new ResourcePageController<object, InstanceResourceEntryData, object>(0, view,
            new() { BackupBusy = () => false, Hint = (_, _) => { }, StartBackup = (_, _, _) => started++ }, null!) {
            Owner = new object()
        };
        var groups = (Dictionary<string, IResourcePageBackupGroup<object>>)Native.Get(controller, "BackupGroups")!;
        groups["world"] = new SelectedBackup();
        policy[PackFeature.Maps] = PackAccess.ReadOnly;
        Native.Call(controller.GetType(), "RefreshBackupActions", controller);
        controller.DeleteSelected();
        Native.Check(!view.BtnDelete.IsEnabled && !view.BtnBackupRestore.IsEnabled && started == 0,
            "Read-only backup deletion reached the operation host");
        policy[PackFeature.Maps] = PackAccess.Allow;
        Native.Call(controller.GetType(), "RefreshBackupActions", controller);
        controller.DeleteSelected();
        Native.Check(view.BtnDelete.IsEnabled && started == 1, "Allowed backup deletion remained unavailable");
    }

    internal static void Run(FixtureEnvironment fixture) {
        var provider = PackGuard.ReadPolicy;
        var mode = PackGuard.ModeEnabled;
        try {
            CheckPanels(false);
            CheckPanels(true);
        } finally { PackGuard.ReadPolicy = provider; PackGuard.ModeEnabled = mode; }
        var policy = new ModpackPolicy();
        Native.Check(ModpackPolicy.Rules.Select(r => r.Group).Distinct().Count() == 9, "Missing policy group");
        Native.Check(ModpackPolicy.Rules.Select(r => r.Feature).Order().SequenceEqual(Enum.GetValues<PackFeature>()), "Policy catalog mismatch");
        foreach (var rule in ModpackPolicy.Rules) {
            foreach (var value in rule.Choices) {
                policy[rule.Feature] = value;
                Native.Check(ModpackPolicy.Parse(policy.Serialize())[rule.Feature] == value, "Lost option " + rule.Title);
            }
            policy[rule.Feature] = rule.Default;
        }
        foreach (var invalid in new[] { "{}", policy.Serialize().Replace("\"version\":1", "\"version\":2"),
                 policy.Serialize().Replace("\"Mods\":\"Warn\"", "\"Mods\":\"Hidden\"") }) {
            try { ModpackPolicy.Parse(invalid); throw new InvalidOperationException("Accepted invalid policy"); }
            catch (FormatException) { }
        }
        policy[PackFeature.Mods] = PackAccess.ReadOnly;
        policy[PackFeature.OnlineUpdate] = PackAccess.Allow;
        policy[PackFeature.LocalUpdate] = PackAccess.Preview;
        string? Reason(bool online, params string[] changes) => policy.UpdateRefusal(online, false, false, changes);
        Native.Check(Reason(true, "config/example.txt") is null, "Unrelated update blocked");
        Native.Check(Reason(true, @"Mods\a.jar") is not null && Reason(true, ".minecraft/mods/b.jar") is not null, "Mod protection skipped");
        Native.Check(policy.UpdateRefusal(true, true, false, []) is not null &&
                     policy.UpdateRefusal(true, false, true, []) is not null, "Runtime changes not checked");
        policy[PackFeature.Java] = policy[PackFeature.Jvm] = policy[PackFeature.Theme] = PackAccess.ReadOnly;
        string[] launchFiles = [@"PCL\config.json", ".minecraft/pcl/Setup.ini"];
        Native.Check(launchFiles.All(ModpackPolicy.ReplacesLaunchSettings) &&
            !ModpackPolicy.ReplacesLaunchSettings("config/example.json") &&
            policy.UpdateRefusal(true, false, false, launchFiles, launchFiles.Any(ModpackPolicy.ReplacesLaunchSettings)) is not null,
            "Settings-only changes escaped protection");
        var disabled = new PackUpdateChangeData<PackUpdateFileData> {
            Relative = "config/example", LocalRelative = "mods/a.jar", DisableAfterUpdate = true, AllowAuthor = false,
            DisabledDestination = "mods/a.jar.disabled"
        };
        Native.Check(!disabled.ApplyAuthor && disabled.AffectedPaths().Contains(disabled.DisabledDestination) &&
            policy.UpdateRefusal(true, false, false, disabled.AffectedPaths()) is not null, "Disable-only update escaped Mod protection");
        disabled.LocalRelative = "config/other";
        Native.Check(policy.UpdateRefusal(true, false, false, disabled.AffectedPaths()) is not null, "Disabled destination was ignored");
        policy.UpdateProtected = true;
        Native.Check(Reason(true, "mods/a.jar") is null && Reason(false, "mods/a.jar") is not null &&
                     policy.Locked(PackFeature.Mods), "Update permission escaped its scope");
        policy[PackFeature.LocalUpdate] = PackAccess.Disabled;
        Native.Check(Reason(false, "config/example.txt") is not null, "Disabled method allowed");
        policy[PackFeature.Download] = PackAccess.Allow;
        policy[PackFeature.Memory] = PackAccess.ReadOnly;
        string root = Path.Combine(fixture.Root, "pack-policy");
        string path = ModpackPolicy.PathIn(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, policy.Serialize());
        bool marker = true, enabled = true;
        int prompts = 0;
        var host = new ModpackModeHost<object, string, object> {
            Routes = new ModpackModeRoutes { SetupSystem = 3, LauncherUpdate = 4, Download = 2, Other = 3, Link = 4, Favorites = 5, InstanceExport = 8, InstanceOverall = 9 },
            Setting = key => key == Modern.ExportMarkerKey ? marker : enabled,
            SetSetting = (_, value) => enabled = value, BaseFolder = () => root,
            MainWindow = () => null, Message = _ => 1,
            RunInUi = _ => { }, Instance = () => new ModpackModeInstanceView()
        };
        var controller = new Modern(host);
        var classic = new Classic(new() {
            Setting = host.Setting, BaseFolder = host.BaseFolder, MainWindow = host.MainWindow,
            Routes = new() { SetupSystem = 3, LauncherUpdate = 4, Download = 2, Other = 3, Link = 4, Favorites = 5 }
        });
        Native.Check(!controller.BlocksPage(2) && controller.BlocksPage(3) && !classic.BlocksPage(2) &&
            classic.BlocksPage(3), "Navigation differs between shells");
        Native.Check(controller.NormalizeSetupPage(4) == 3 && classic.NormalizeSetupPage(4) == 3,
            "Pack mode should route launcher updates to the version card in both shells.");
        Native.Check(!controller.ConfirmModAction("安装", _ => true) && !controller.CanChangeMinecraft("1", "2"),
            "Read-only mutation was accepted");
        Native.Check(controller.NormalizeInstancePage(8) == 9, "Disabled export route left open");
        bool check = false;
        void Toggle(bool desired) => controller.Toggle(() => desired, value => check = value, true);
        Toggle(false);
        Native.Check(check && enabled && controller.Enabled, "Cancel changed mode");
        var previous = PackGuard.ReadPolicy;
        var previousMode = PackGuard.ModeEnabled;
        try {
            PackGuard.ReadPolicy = () => controller.Policy;
            PackGuard.ModeEnabled = () => controller.Enabled;
            Native.Check(controller.BlocksRoute(2, 0) && controller.BlocksRoute(2, 2) && controller.BlocksRoute(2, 3) &&
                !controller.BlocksRoute(2, 5) && controller.Policy!.FirstDownloadRoute() == 4 &&
                controller.Policy.ResolveDownloadRoute(0) == 4 && controller.Policy.ResolveDownloadRoute(2) == 2,
                "Visible download navigation ignored blocked subpages");
            Native.Check(!controller.BlocksRoute(3, 0) && !controller.BlocksRoute(4, 0) && !controller.BlocksRoute(5, 0) &&
                controller.NormalizeSetupPage(2) == 2 && classic.NormalizeSetupPage(2) == 2, "Hidden entries blocked direct navigation");
            controller.Policy![PackFeature.Switch] = PackAccess.Disabled;
            string currentPath = Path.Combine(root, "versions", "current");
            Native.Check(PackGuard.CanSelectInstance(currentPath, currentPath) &&
                !PackGuard.CanSelectInstance(Path.Combine(root, "outside"), currentPath) &&
                !PackGuard.CanSelectInstance(null, currentPath), "Switch lock allowed a new selection or rejected the current one");
            controller.Policy[PackFeature.Switch] = PackAccess.Allow;
            CheckBackupDeletion(controller.Policy!);
            CheckReadOnlyRename(controller.Policy!);
            controller.Policy![PackFeature.Download] = PackAccess.Hidden;
            CheckMissingLoaderActions(controller.Policy);
            int target = 0;
            var resources = new ResourcePageController<object, InstanceResourceEntryData, object>(2,
                new() { GetSearch = () => "" },
                new() { ModpackEnabled = () => true, UpdatesSupported = _ => true, Navigate = (kind, _, _) => target = kind },
                null!) { Owner = new object() };
            resources.DownloadNew();
            Native.Check(target == 2, "Hidden navigation blocked a permitted resource download");
            controller.Policy[PackFeature.ResourcePacks] = PackAccess.ReadOnly;
            target = 0;
            resources.DownloadNew();
            Native.Check(target == 0, "Read-only resource opened download route");
            controller.Policy[PackFeature.ResourcePacks] = PackAccess.Allow;
            Native.Check(!PackGuard.CanOfferInstall(true, true), "Disabled create shortcut still visible");
            controller.Policy[PackFeature.Create] = PackAccess.Allow;
            Native.Check(PackGuard.CanOfferInstall(true, false) && !PackGuard.CanOfferInstall(false, false) &&
                PackGuard.CanOfferInstall(false, true), "Navigation preference overrode install permissions");
            Native.Check(controller.BlocksPage(2) && !controller.BlocksRoute(2, 0) &&
                controller.BlocksRoute(2, 2) && !controller.BlocksRoute(2, 5) && controller.BlocksRoute(2, 99),
                "Download tab visibility must not override individual install permissions");
            controller.Policy[PackFeature.Arguments] = PackAccess.ReadOnly;
            foreach (string prefix in new[] { "Launch", "Version" }) {
                foreach (string suffix in new[] { "ArgumentTitle", "ArgumentInfo", "ArgumentIndieV2", "ArgumentPriority",
                    "ArgumentWindowWidth", "ArgumentWindowHeight", "ArgumentWindowType", "ArgumentVisible",
                    "AdvanceGraphicCard", "AdvanceDisableLUA", "AdvanceDisableKeybindPatch", "AdvanceAssetsV2", "AdvanceGame", "ServerEnter" })
                    Native.Check(ModpackPolicy.Setting(prefix + suffix) == PackFeature.Arguments && PackGuard.ProtectsSetting(prefix + suffix),
                        "Unprotected game option: " + prefix + suffix);
                foreach (var (key, feature) in new[] { ("ArgumentRamType", PackFeature.Memory), ("RamType", PackFeature.Memory),
                    ("AdvanceGC", PackFeature.Jvm), ("AdvanceDisableJLW", PackFeature.Java) })
                    Native.Check(ModpackPolicy.Setting(prefix + key) == feature && PackGuard.ProtectsSetting(prefix + key),
                        "Missing setting mapping: " + prefix + key);
            }
            Native.Check(PackGuard.ProtectsSetting("UiShellStyle"), "Theme did not protect the shell");
            var editor = new System.Windows.Controls.TextBox();
            PackPolicyPanel.ApplySetting(editor, "VersionRamCustom");
            Native.Check(!editor.IsEnabled && PackGuard.ProtectsSetting("LaunchRamType") && !PackGuard.ProtectsSetting("LoginType"), "Settings mapping");
            controller.Policy[PackFeature.Create] = PackAccess.Disabled;
            controller.ConfirmUnlock(false);
            check = controller.Enabled;
            PackPolicyPanel.ApplySetting(editor, "VersionRamCustom");
            Native.Check(!check && enabled && !controller.Enabled && !classic.Enabled && new Modern(new() { Session = new PackSession(), Setting = host.Setting }).Enabled && editor.IsEnabled,
                "Temporary unlock was persisted");
            bool modsCanceled = false, allowedCanceled = false, completedCanceled = false;
            using var creation = new CancellationTokenSource();
            using var installWriter = PackGuard.TrackWriter(PackFeature.Create, creation.Cancel);
            using var modWriter = PackGuard.TrackWriter(PackFeature.Mods, () => modsCanceled = true);
            using var allowedWriter = PackGuard.TrackWriter(PackFeature.ResourcePacks, () => allowedCanceled = true);
            PackGuard.TrackWriter(PackFeature.Mods, () => completedCanceled = true).Dispose();
            host.Message = _ => { prompts++; return 2; };
            Toggle(true);
            Native.Check(!modsCanceled && !allowedCanceled, "Canceling the prompt canceled active work");
            Native.Check(prompts == 1 && !check && !controller.Enabled && !classic.Enabled && enabled && host.Session.TemporarilyUnlocked,
                "Canceling re-enable changed temporary unlock");
            host.Message = _ => 1;
            Toggle(true);
            Native.Check(creation.IsCancellationRequested, "Install continued after restoring the create restriction");
            Native.Check(check && controller.Enabled && classic.Enabled, "Cannot restore temporary unlock");
            Native.Check(modsCanceled && !allowedCanceled && !completedCanceled, "Only active restricted operations should be canceled");
            controller.ConfirmUnlock(true);
            check = controller.Enabled;
            Native.Check(!enabled && !new Modern(host).Enabled && !classic.Enabled, "Persistent unlock lost");
            host.Message = _ => { prompts++; return 2; };
            Toggle(true);
            Native.Check(prompts == 2 && !check && !enabled && !controller.Enabled && !classic.Enabled,
                "Canceling re-enable changed remembered unlock");
            host.Message = _ => 1;
            Toggle(true);
            Native.Check(enabled && controller.Enabled && classic.Enabled, "Cannot restore remembered unlock");
            marker = false;
            Native.Check(controller.Policy is null && !controller.BlocksPage(3) && !PackGuard.Locked(PackFeature.Minecraft), "Ordinary launcher affected");
            marker = true;
            host.BaseFolder = () => Path.Combine(root, "legacy");
            Native.Check(controller.Policy is null && controller.BlocksRoute(2, 0) && controller.CanChangeMinecraft("1", "1") &&
                PackGuard.Locked(PackFeature.Loader) && PackGuard.Locked(PackFeature.Minecraft) && !PackGuard.Locked(PackFeature.Memory),
                "Legacy fallback changed");
            string broken = Path.Combine(root, "broken");
            Directory.CreateDirectory(Path.Combine(broken, "PCL"));
            File.WriteAllText(ModpackPolicy.PathIn(broken), "{invalid");
            host.BaseFolder = () => broken;
            Native.Check(controller.Policy is null && PackGuard.Locked(PackFeature.Loader) &&
                PackGuard.Locked(PackFeature.Minecraft) && PackGuard.Locked(PackFeature.Create),
                "Malformed policy lost the legacy restrictions");
            string repaired = ModpackPolicy.PathIn(broken);
            File.WriteAllText(repaired, policy.Serialize());
            Native.Check(controller.Policy?.Locked(PackFeature.Memory) == true, "Repaired policy stayed unreadable");
            var originalStamp = File.GetLastWriteTimeUtc(repaired);
            policy[PackFeature.Memory] = PackAccess.Allow;
            File.WriteAllText(repaired, policy.Serialize());
            File.SetLastWriteTimeUtc(repaired, originalStamp);
            Native.Check(!PackGuard.Locked(PackFeature.Memory), "Replaced policy stayed stale");
            File.Delete(repaired);
            Native.Check(controller.Policy is null, "Deleted policy stayed cached");
            File.WriteAllText(repaired, policy.Serialize());
            Native.Check(controller.Policy is not null, "Added policy stayed missing");
            controller.ConfirmUnlock(false);
            Native.Check(!PackGuard.Locked(PackFeature.Loader) && !PackGuard.Locked(PackFeature.Minecraft),
                "Fallback restrictions survived explicit unlock");
        } finally {
            host.Session.TemporarilyUnlocked = false;
            PackGuard.ReadPolicy = previous;
            PackGuard.ModeEnabled = previousMode;
        }
    }
}
