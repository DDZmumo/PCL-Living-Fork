// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MeloongCore;
using PCLLF.Wpf.Glass;
using Folder = PCL.ModMinecraft.McFolder;

namespace PCL;

internal sealed partial class GlassShellIntegration
{
    private GlassInstanceSelectionPage? _instanceSelection;
    private readonly Dictionary<FormMain.PageSubType, GlassLocalResourcesPage> _localResources = new();
    private GlassLocalResourcesPage? _activeLocalResources;

    private static bool IsLocalResourceRoute(FormMain.PageType route, FormMain.PageSubType sub) =>
        route == FormMain.PageType.InstanceSetup && sub is >= FormMain.PageSubType.InstanceSaves and <= FormMain.PageSubType.InstanceSchematics;

    internal bool RefreshLocalResources()
    {
        if (_activeLocalResources is not { } resources || _owner.PageCurrent.Page != FormMain.PageType.InstanceSetup ||
            _directPage?.SubPage != _owner.PageCurrentSub) return false;
        resources.Refresh();
        return true;
    }

    private void OpenLocalResources(FormMain.PageSubType sub)
    {
        if (!_localResources.TryGetValue(sub, out var page))
        {
            page = new GlassLocalResourcesPage(_owner, (InstanceResourceKind)((int)sub - (int)FormMain.PageSubType.InstanceSaves));
            page.Scroll.ScrollChanged += (_, e) => { if (e.VerticalChange != 0) _owner.RefreshBackToTop(); };
            _localResources.Add(sub, page);
        }
        _activeLocalResources = page;
        page.Open(_owner.GlassPreviewState is null);
        View.SetPageContent(page);
    }
    internal bool ShowHiddenInstances
    {
        get => _instanceSelection?.ShowHidden == true;
        set { if (_instanceSelection is not null) _instanceSelection.ShowHidden = value; }
    }

    private void OpenInstanceSelection()
    {
        if (_instanceSelection is null)
        {
            _instanceSelection = new GlassInstanceSelectionPage(_owner);
            _instanceSelection.Scroll.ScrollChanged += (_, e) => { if (e.VerticalChange != 0) _owner.RefreshBackToTop(); };
        }
        _instanceSelection.Open(_owner.GlassPreviewState is null);
        View.SetPageContent(_instanceSelection);
    }

    private static IReadOnlyList<GlassSidebarItem> GameFolderSidebar()
    {
        bool packMode = ModModpackMode.Enabled;
        IReadOnlyList<Folder> folders = LauncherGameFolders.Read();
        var rows = new List<GlassSidebarItem> { new() { Label = LauncherText.Get("文件夹列表"), IsHeader = true } };
        foreach (Folder folder in folders)
        {
            Action<FrameworkElement>? menu = packMode ? null : target => ShowFolderMenu(folder, target, folders.Count == 1);
            rows.Add(new GlassSidebarItem {
                Label = folder.Name,
                ToolTip = folder.Location,
                IconData = ModBase.Logo.IconButtonOpen,
                IsSelected = packMode || PathUtils.IsSame(folder.Location, ModMinecraft.McFolderSelected),
                Invoked = () => LauncherGameFolders.Change(folder),
                ContextRequested = menu is null ? null : target => ShowFolderMenu(folder, target, folders.Count == 1, atPointer: true),
                Actions = menu is null ? Array.Empty<GlassSidebarAction>() : [
                    new GlassSidebarAction { ToolTip = LauncherText.Get("文件夹操作"), IconData = ModBase.Logo.IconButtonSetup, TargetInvoked = menu }
                ]
            });
        }
        if (packMode) {
            if (ModModpackMode.Policy?.Locked(PCLCS.PackFeature.Import) == false)
                rows.Add(Command("安装整合包", ResourceBrowserCatalog.Find(FormMain.PageSubType.DownloadPack)!.Icon, ModModpack.ModpackInstall));
            return rows;
        }
        rows.Add(new GlassSidebarItem { Label = LauncherText.Get("添加或导入"), IsHeader = true });
        const string plus = "M11,3 H13 V11 H21 V13 H13 V21 H11 V13 H3 V11 H11 Z";
        if (!Directory.Exists(Path.Combine(Paths.Base, ".minecraft")))
            rows.Add(Command("新建游戏文件夹", plus, LauncherGameFolders.Create));
        rows.Add(Command("添加已有文件夹", ModBase.Logo.IconButtonOpen, LauncherGameFolders.Add));
        rows.Add(Command("安装整合包", ResourceBrowserCatalog.Find(FormMain.PageSubType.DownloadPack)!.Icon, ModModpack.ModpackInstall));
        return rows;

        static GlassSidebarItem Command(string title, string icon, Action run) =>
            new() { Label = LauncherText.Get(title), IconData = icon, Invoked = run, IsCommand = true };
    }

    private static readonly DependencyProperty DismissFolderMenuProperty =
        DependencyProperty.RegisterAttached("DismissFolderMenu", typeof(Action), typeof(GlassShellIntegration));

    private static GlassSurface? ShowFolderMenu(Folder folder, FrameworkElement target, bool onlyFolder, bool atPointer = false)
    {
        if (!target.IsLoaded || !target.IsVisible || target.ActualWidth <= 0 || target.ActualHeight <= 0 ||
            Window.GetWindow(target) is not FormMain window) return null;
        var host = window.GlassView.BodyContentRoot;
        if (!target.IsDescendantOf(host) || !host.IsVisible) return null;
        // Resolve both points in the launcher's coordinate space. A separate
        // desktop popup could be moved to a monitor edge on a sidebar refresh.
        var row = target.TransformToAncestor(host).TransformBounds(new Rect(target.RenderSize));
        if (!row.IntersectsWith(new Rect(host.RenderSize))) return null;
        // Keyboard and automation can open a second menu without an outside pointer event.
        (host.GetValue(DismissFolderMenuProperty) as Action)?.Invoke();
        var pointer = Mouse.GetPosition(host);
        bool onRow = atPointer && row.Contains(pointer);
        var commands = new StackPanel();
        var menu = GlassPageResources.Plate(commands, new Thickness());
        menu.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        var palette = new GlassPageResources(menu, target);
        menu.CornerRadius = new CornerRadius(13);
        menu.BlurRadius = 28;
        menu.Padding = new Thickness(6);
        menu.MinWidth = 174;
        menu.HorizontalAlignment = HorizontalAlignment.Left;
        menu.VerticalAlignment = VerticalAlignment.Top;
        menu.SetValue(GlassLauncherView.PreventWindowDragProperty, true);
        GlassMaterial.SetMinimumBackdropOpacity(menu, .9);
        KeyboardNavigation.SetTabNavigation(menu, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(menu, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetAutomationId(menu, "Instances.FolderMenu");
        AutomationProperties.SetName(menu, folder.Name + " · " + LauncherText.Get("文件夹操作"));

        void Add(string name, string glyph, Action command, bool danger = false)
        {
            string ink = danger ? "GlassPresentationDangerText" : "GlassPresentationText";
            var icon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(glyph), Stretch = Stretch.Uniform, Width = 16, Height = 16,
                Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center
            };
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ink);
            var caption = new TextBlock {
                Text = LauncherText.Get(name), FontFamily = GlassControls.BodyFont, FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center, Style = null
            };
            caption.SetResourceReference(TextBlock.ForegroundProperty, ink);
            var button = new Button {
                Style = palette.Style("GlassPresentationRowButton"), MinHeight = 35,
                Padding = new Thickness(11, 5, 12, 5), Margin = new Thickness(0, 1, 0, 1),
                Content = new DockPanel { Children = { icon, caption } }
            };
            AutomationProperties.SetName(button, caption.Text);
            button.Click += (_, _) => {
                if (menu.Parent != host) return;
                Close();
                if (target.IsLoaded && target.IsVisible) command();
            };
            commands.Children.Add(button);
        }
        Add("打开", ModBase.Logo.IconButtonOpen, () => LauncherGameFolders.Open(folder));
        Add("刷新", ModBase.Logo.IconButtonRefresh, () => LauncherGameFolders.Refresh(folder));
        Add("重命名", ModBase.Logo.IconButtonEdit, () => LauncherGameFolders.Rename(folder));
        if (folder.Type == Folder.Types.RenamedVanilla)
            Add("复原名称", ModBase.Logo.IconButtonReset, () => LauncherGameFolders.Remove(folder));
        var line = new Border { Height = 1, Margin = new Thickness(9, 4, 9, 4) };
        line.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        commands.Children.Add(line);
        if (folder.Type == Folder.Types.Custom)
            Add("移出列表", GlassSelectionDock.DisableIcon, () => LauncherGameFolders.Remove(folder));
        bool clear = onlyFolder && folder.Type != Folder.Types.Custom && PathUtils.IsSame(folder.Location, Path.Combine(Paths.Base, ".minecraft"));
        Add(clear ? "清空" : "删除", ModBase.Logo.IconButtonDelete, () => LauncherGameFolders.Delete(folder), danger: true);

        Panel.SetZIndex(menu, 100);
        host.Children.Add(menu);
        palette.ApplyPalette();
        menu.Measure(new Size(host.ActualWidth, host.ActualHeight));
        double x = onRow ? pointer.X : row.Left;
        double y = (onRow ? pointer.Y : row.Bottom) + 4;
        if (y + menu.DesiredSize.Height > host.ActualHeight - 8)
            y = (onRow ? pointer.Y : row.Top) - menu.DesiredSize.Height - 4;
        menu.Margin = new Thickness(
            Math.Clamp(x, 8, Math.Max(8, host.ActualWidth - menu.DesiredSize.Width - 8)),
            Math.Clamp(y, 8, Math.Max(8, host.ActualHeight - menu.DesiredSize.Height - 8)), 0, 0);
        host.SetValue(DismissFolderMenuProperty, (Action)Close);
        window.PreviewMouseDown += Outside;
        window.PreviewMouseWheel += Wheel;
        window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(Escape), handledEventsToo: true);
        window.Deactivated += Dismiss;
        host.SizeChanged += Dismiss;
        target.Unloaded += Dismiss;
        if (window.IsActive) ((Button)commands.Children[0]).Focus();
        return menu;

        void Outside(object sender, MouseButtonEventArgs e) { if (!menu.IsMouseOver) Close(); }
        void Wheel(object sender, MouseWheelEventArgs e) => Close();
        void Dismiss(object? sender, EventArgs e) => Close();
        void Escape(object sender, KeyEventArgs e) {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
            if (window.IsActive && target.IsLoaded && target.IsVisible) target.Focus();
        }
        void Close() {
            if (menu.Parent != host) return;
            host.ClearValue(DismissFolderMenuProperty);
            window.PreviewMouseDown -= Outside;
            window.PreviewMouseWheel -= Wheel;
            window.PreviewKeyDown -= Escape;
            window.Deactivated -= Dismiss;
            host.SizeChanged -= Dismiss;
            target.Unloaded -= Dismiss;
            host.Children.Remove(menu);
        }
    }
}
