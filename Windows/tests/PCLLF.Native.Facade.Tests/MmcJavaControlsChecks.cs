using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MeloongCore;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class MmcJavaControlsChecks
{
    private static (GlassInstanceJavaPage Page, Button[] Modes) Create()
    {
        var view = new GlassInstanceJavaPage(() => { });
        var tiles = Tree(view).OfType<UniformGrid>().Single(grid => grid.Columns == 2);
        var buttons = tiles.Children.OfType<Button>().ToArray();
        Native.Check(buttons.Select(AutomationProperties.GetName).SequenceEqual(
            new[] { "自动选择", "指定版本范围", "实例文件夹中的 Java", "指定 Java" }),
            "Missing or reordered instance Java modes.");
        return (view, buttons);
    }

    internal static void Run(FixtureEnvironment environment)
    {
        Create();
        environment.AssertNoForbiddenIo();
    }

    internal static void RunSelector(FixtureEnvironment environment)
    {
        using var scope = new FileTaskScope(environment);
        var previous = ConfigProviders.Default;
        ConfigProviders.Default = new JsonConfigProvider(Path.Combine(scope.Root, "java-list.json"));
        try
        {
            var path = Path.Combine(scope.Root, "versions", "java-modes");
            Directory.CreateDirectory(path);
            var owner = new ModMinecraft.McInstance(path);
            var (page, modes) = Create();
            // Bind the actual settings reader without starting discovery on this machine.
            Native.Set(page, "_instance", owner);
            foreach (var selected in new[] { 0, 1, 2, 3, 0 })
            {
                Settings.SetInstanceUserPreference("VersionArgumentJavaV2", selected, owner);
                page.Reload();
                for (int i = 0; i < modes.Length; i++)
                    Native.Check(Equals(modes[i].Tag, i == selected) &&
                        !string.IsNullOrEmpty(AutomationProperties.GetItemStatus(modes[i])) == (i == selected),
                        $"Instance Java mode {selected} failed to select exactly one tile.");
                Native.Check((((FrameworkElement)Native.Get(page, "_rangeEditor")!).Visibility == Visibility.Visible) == (selected == 1) &&
                    (((FrameworkElement)Native.Get(page, "_chooser")!).Visibility == Visibility.Visible) == (selected == 3),
                    "Wrong Java version range or runtime picker visibility.");
            }
            environment.AssertNoForbiddenIo();
        }
        finally { ConfigProviders.Default = previous; }
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var leaf in Tree(child)) yield return leaf;
    }
}
