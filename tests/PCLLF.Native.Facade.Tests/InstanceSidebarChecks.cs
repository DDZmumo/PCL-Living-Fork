using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class InstanceSidebarChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        using var files = new FileTaskScope(environment);
        var main = FileTaskShell.Install();
        string root = Path.Combine(files.Root, "sidebar", "versions", "fixture");
        Directory.CreateDirectory(root);
        var owner = new ModMinecraft.McInstance(root);
        LauncherInstanceContext.Instance = owner;
        owner.Load();
        owner.DisplayType = ModMinecraft.McInstanceCardType.API;
        main.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceKeybindings);
        var items = main.GlassInstanceNavigation.Sidebar();
        for (int poll = 0; poll < 300; poll++)
            Native.Check(ReferenceEquals(items, main.GlassInstanceNavigation.Sidebar()),
                "Polling an unchanged instance rebuilt the sidebar and its commands.");
        Native.Check(items.Any(item => item.Label == "按键管理" && item.IsSelected && item.IconData.Length > 0),
            "The native sidebar lost the selected keybinding route or its icon.");
        var modRefresh = items.Single(item => item.Label == "模组").Actions.Single();
        var screenshotRefresh = items.Single(item => item.Label == "截图").Actions.Single();
        Native.Check(modRefresh.ToolTip == screenshotRefresh.ToolTip && modRefresh.IconData == screenshotRefresh.IconData,
            "The mod sidebar row does not use the shared resource refresh action.");
        Native.Check(main.GlassInstanceNavigation.GetPage(FormMain.PageSubType.InstanceKeybindings) is PageInstanceKeybindings,
            "The sidebar does not mount the native keybinding page.");
        main.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceLogin);
        Native.Check(!ReferenceEquals(items, main.GlassInstanceNavigation.Sidebar()) &&
            main.GlassInstanceNavigation.Sidebar().Any(item => item.Label == "登录方式" && item.IsSelected) &&
            main.GlassInstanceNavigation.GetPage(FormMain.PageSubType.InstanceLogin) is PageInstanceLogin,
            "The instance sign-in tab did not route to its own page.");
        environment.AssertNoForbiddenIo();
    }
}
