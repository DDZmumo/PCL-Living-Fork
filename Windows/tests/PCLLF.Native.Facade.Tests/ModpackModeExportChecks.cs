using System.Collections;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;
internal static partial class ModpackModeChecks {
    private static void CheckExportMode(Scope scope, PageInstanceExport export) {
        foreach (bool enabled in new[] { true,false }) {
            string destination = Path.Combine(scope.Root,"mode-export-" + enabled), config = Path.Combine(destination,"PCL","Setup.ini");
            Put(config,"Unrelated:preserve\r\nLivingModpackMode:" + (!enabled) + "\r\n"); Call("ConfigureExport",destination,true,enabled); string text = File.ReadAllText(config);
            M(194,text.Contains("Unrelated:preserve",StringComparison.Ordinal) && text.Contains("LivingModpackExported:True",StringComparison.Ordinal) && text.Contains("LivingModpackMode:" + enabled,StringComparison.Ordinal));
        }
        string without = Path.Combine(scope.Root,"no-launcher"); Call("ConfigureExport",without,false,true); M(198,!Directory.Exists(without)); M(199,Equals(Cached("LivingModpackMode"),false));
        CheckInlineConfig(scope, export);
        Native.Check(!export.IsLoaded, "Mode export page was loaded or started a real export.");
    }
    private static void CheckInlineConfig(Scope scope, PageInstanceExport export) {
        var button = Part<System.Windows.Controls.Button>(export, "BtnEditPackPolicy");
        var slot = Part<ContentControl>(export, "PackPolicySlot");
        int windows = System.Windows.Application.Current.Windows.Count;
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Native.Check(slot.Content is FrameworkElement && System.Windows.Application.Current.Windows.Count == windows,
            "Editor did not open inside export page");
        object controller = Native.Get(export, "PageController")!;
        var host = (ModpackExportPageHost<ModMinecraft.McInstance, ExportOption, ModLoader.LoaderCombo<string>>)Native.Get(controller, "host")!;
        string path = Path.Combine(scope.Root, "export_config.txt");
        host.ReadConfigPath = () => path;
        host.WriteConfigPath = host.Explorer = host.HintGreen = _ => { };
        host.SaveFile = (_, _, _, _) => path;
        host.SelectConfig = (_, _) => path;
        host.ErrorAlert = (ex, message) => throw new InvalidOperationException(message, ex);
        var type = controller.GetType();
        host.Instance = () => null!;
        host.GameRoot = _ => scope.Root;
        host.Modable = _ => true;
        host.Version = _ => new McVersion("26.2", true);
        Native.Call(type, "RefreshOptions", controller);
        var settings = new[] { "CheckOptionsPclCustom", "CheckOptionsModpackMode", "CheckOptionsPcl" }
            .Select(name => Part<CheckBox>(export, name)).ToArray();
        foreach (var setting in settings) setting.IsChecked = false;
        Native.Call(type, "RefreshOptions", controller);
        Native.Check(settings.All(setting => setting.IsChecked == false), "Refreshing file rules reset launcher choices");
        foreach (var setting in settings.Reverse()) setting.IsChecked = true;
        if (slot.Content is null) button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var policy = Native.Property(type, "Policy");
        static IEnumerable<T> Fields<T>(DependencyObject parent) where T : DependencyObject {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()) {
                if (child is T control) yield return control;
                foreach (var other in Fields<T>(child)) yield return other;
            }
        }
        GlassSegmentBar ModRule() => Fields<GlassSegmentBar>((FrameworkElement)slot.Content!).Single(x =>
            System.Windows.Automation.AutomationProperties.GetName(x) == ModpackPolicy.Rules.Single(rule => rule.Feature == PackFeature.Mods).Title);
        void SelectModRule(string label) {
            var button = Fields<System.Windows.Controls.Button>(ModRule()).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == label);
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }
        SelectModRule("只读");
        var original = (ModpackPolicy)policy.GetValue(controller)!;
        Native.Check(original[PackFeature.Mods] == PackAccess.ReadOnly, "Inline editor did not update export policy");
        Native.Property(type, "RulesOverrides").SetValue(controller, new List<string> { "config/*" });
        Native.Call(type, "ExportConfig", controller);
        SelectModRule("允许");
        object? draft = slot.Content;
        string saved = File.ReadAllText(path);
        var errors = host.ErrorAlert;
        int failures = 0;
        host.ErrorAlert = (_, _) => failures++;
        var name = Part<System.Windows.Controls.TextBox>(export, "TextExportName");
        name.Text = "unsaved";
        File.WriteAllText(path, saved.Replace("VersionIsolation:True", "VersionIsolation:invalid")
            .Replace("VersionIsolation:False", "VersionIsolation:invalid"));
        Native.Call(type, "ImportConfig", controller);
        Native.Check(failures == 1 && name.Text == "unsaved" && ReferenceEquals(draft, slot.Content) &&
            ((ModpackPolicy)policy.GetValue(controller)!)[PackFeature.Mods] == PackAccess.Allow,
            "Failed preset import replaced the existing draft");
        host.ErrorAlert = errors;
        File.WriteAllText(path, saved);
        Native.Call(type, "ImportConfig", controller);
        Native.Check(((ModpackPolicy)policy.GetValue(controller)!)[PackFeature.Mods] == PackAccess.ReadOnly &&
            slot.Content is null && Part<StackPanel>(export, "PanOptions").Visibility == Visibility.Collapsed,
            "Preset did not restore policy and file list together");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Native.Check(slot.Content is FrameworkElement && Equals(ModRule().SelectedLabel, "只读") && Part<FrameworkElement>(export, "CardPackLauncher").Visibility == Visibility.Visible,
            "Editor unavailable with imported rules");
        if (Environment.GetEnvironmentVariable("PCLLF_MODPACK_PREVIEW") is { Length: > 0 } dir) {
            var card = Part<FrameworkElement>(export, "CardPackLauncher");
            card.Measure(new System.Windows.Size(734, double.PositiveInfinity));
            VisualAssetChecks.Render(card, Path.Combine(dir, "export-card.png"), 734, (int)Math.Ceiling(card.DesiredSize.Height));
        }
    }
    private static void CheckComponents(Scope scope, FrameworkElement overview) {
        string mods = Path.Combine(scope.Root,"component-mods"); Directory.CreateDirectory(mods);
        foreach (var item in new[] { ("renamed.jar","fabric-api","0.155.2"),("unrelated.jar","fixture-only","1.0") }) {
            using ZipArchive zip = ZipFile.Open(Path.Combine(mods,item.Item1),ZipArchiveMode.Create); using StreamWriter writer = new(zip.CreateEntry("fabric.mod.json").Open()); writer.Write("{\"id\":\"" + item.Item2 + "\",\"version\":\"" + item.Item3 + "\"}");
        }
        Put(Path.Combine(mods,"broken.jar"),"broken-archive"); Put(Path.Combine(mods,"inactive.jar.disabled"),"inactive");
        Type summary = Native.Type("PCL.InstalledComponentSummary"); IDictionary local = (IDictionary)Native.Call(summary,"ReadLocalMods",null,mods)!; M(208,local.Count == 1 && (string)local["fabric-api"]! == "0.155.2");
        McVersion version = new("26.2",true); version.ModLoaderVersions[ModLoaders.Fabric] = "0.19.3";
        object rows = Native.Call(summary,"Describe",null,version,null,local)!; object[] items = ((IEnumerable)rows).Cast<object>().ToArray(); M(212,string.Join(',',items.Select(item => (string)Native.Get(item,"Name")!)) == "Minecraft,Fabric,Fabric API");
        Native.Check(items.All(item => item.GetType().Assembly == Native.Main), "Installed-component cards do not use genuine Main records.");
        scope.SetCache("LivingModpackMode",true); Call("ApplyInstanceVisibility"); Native.Call(overview.GetType(),"ShowInstalledComponents",overview,rows);
        UIElementCollection cards = Part<Panel>(overview,"PanInstalledComponents").Children; M(217,cards.Count == 3 && cards.Cast<UIElement>().All(card => !card.IsHitTestVisible));
    }
}
