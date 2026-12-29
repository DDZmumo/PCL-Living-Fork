// SPDX-License-Identifier: MPL-2.0
#nullable enable annotations
using System.Windows;
using System.Windows.Controls;

namespace PCL;

internal static class ClassicTools
{
    internal const string MapGlyph = "M1,3 L6,1 11,3 16,1 V14 L11,16 6,14 1,16 Z M2.5,4 V14 L5.3,12.9 V2.9 Z M6.7,2.9 V12.9 L10.3,14.2 V4.2 Z M11.7,4.2 V14.2 L14.5,13 V3 Z";

    internal static void AddEntries(Panel menu, Action<FrameworkElement> onCheck)
    {
        var existing = menu.Children.OfType<MyListItem>().ToArray();
        menu.Children.Clear();
        Caption("工具", true);
        Add("LivingAgent", "M8,0 L10,6 16,8 10,10 8,16 6,10 0,8 6,6 Z M14,0 L14.5,1.5 16,2 14.5,2.5 14,4 13.5,2.5 12,2 13.5,1.5 Z",
            .83, FormMain.PageSubType.OtherAgent);
        // This uses the shared visibility key for route 3, but remains an instance-picker command.
        Add("投影管理", ModBase.Logo.IconButtonOpen, .76, action: ChooseSchematicInstance).Tag = 3;
        Add("种子探索器", MapGlyph, .81, FormMain.PageSubType.OtherWorldExplorer).ToolTip = "地图预览 · 输入种子探索世界";
        Add("账号与皮肤库", ModBase.Logo.IconButtonEdit, .78, action: OpenAccounts);
        Restore(FormMain.PageSubType.OtherTest);
        Caption("帮助与信息", false);
        Restore(FormMain.PageSubType.OtherHelp);
        var logs = Add("日志", ClassicLogsPage.Glyph, .86, FormMain.PageSubType.OtherLogs);
        var refresh = new MyIconButton { ToolTip = "刷新", Logo = ModBase.Logo.IconButtonRefresh, LogoScale = .85 };
        refresh.Click += (_, _) => ModMain.FrmMain?.RefreshLogs();
        logs.Buttons = new[] { refresh };
        Add(LauncherText.Get("友情链接"), ClassicLinksPage.Glyph, .86, FormMain.PageSubType.OtherLinks);
        Restore(FormMain.PageSubType.OtherAbout);

        void Restore(FormMain.PageSubType route)
        {
            if (existing.FirstOrDefault(item => item.Tag?.ToString() == ((int)route).ToString()) is { } item)
                menu.Children.Add(item);
        }

        void Caption(string title, bool first) => menu.Children.Add(new TextBlock {
            Text = title, Margin = new Thickness(13, first ? 2 : 16, 5, 4), Opacity = .6, FontSize = 12, IsHitTestVisible = false });

        MyListItem Add(string title, string icon, double scale, FormMain.PageSubType? route = null, Action? action = null)
        {
            var item = new MyListItem { Title = title, Logo = icon, LogoScale = scale, Height = 36, MinPaddingRight = 35,
                IsScaleAnimationEnabled = false, Type = route.HasValue ? MyListItem.CheckType.RadioBox : MyListItem.CheckType.Clickable };
            if (route.HasValue) {
                item.Tag = (int)route.Value;
                item.Check += (_, _) => onCheck(item);
            } else item.Click += (_, _) => action!();
            menu.Children.Add(item);
            return item;
        }
    }

    internal static void OpenHelp(string location) => ModBase.RunInThread(() =>
    {
        try {
            ModMain.HelpEntry entry;
            if (LauncherContentActions.RemoteHelpAddress(location) is { } address) {
                var markup = new UriBuilder(address) { Path = address.AbsolutePath[..^5] + ".xaml" };
                entry = new ModMain.HelpEntry(address.AbsoluteUri,
                    () => LauncherContentDownload.FetchTextAsync(address.AbsoluteUri, LauncherContentDownload.HelpMetadataBytes).GetAwaiter().GetResult(),
                    () => LauncherContentDownload.FetchTextAsync(markup.Uri.AbsoluteUri, LauncherContentDownload.MarkupBytes).GetAwaiter().GetResult());
                if (entry.IsEvent) throw new InvalidDataException("联网帮助链接需要指向一个帮助页面。");
            } else {
                string name = LauncherContentActions.LocalHelpName(location) ?? throw new InvalidDataException("帮助地址无效。");
                if (ModMain.HelpLoader.State != ModBase.LoadState.Finished) ModMain.HelpLoader.WaitForExit(ModBase.GetUuid());
                entry = ModMain.HelpLoader.Output.FirstOrDefault(item => MatchesHelpName(item, name)) ??
                    throw new FileNotFoundException("没有找到已加载的帮助条目。");
            }
            if (!entry.IsEvent || entry.EventType != CustomEvent.EventType.打开帮助) PageOtherHelp.OnItemClick(entry);
        } catch (Exception error) { Logger.Warn(error, "无法打开自定义帮助条目", LogBehavior.Toast); }
    });

    private static bool MatchesHelpName(ModMain.HelpEntry entry, string name) => new[] {
        Path.Combine(Paths.Base, "PCL", "Help"), Path.Combine(ModBase.PathTemp, "Help")
    }.Any(root => string.Equals(Path.GetRelativePath(root, entry.RawPath), name, StringComparison.OrdinalIgnoreCase));

    private static void ChooseSchematicInstance()
    {
        var instances = LauncherSchematicApplication.Instances();
        if (instances.Length == 0) { ModMain.Hint("当前没有可用的游戏实例。"); return; }
        int index = 0;
        if (instances.Length > 1) {
            int? selected = ModMain.MyMsgBoxSelect(instances.Select(instance => (IMyRadio)new MyRadioBox {
                Text = instance.Name, Checked = ReferenceEquals(instance, ModMinecraft.McInstanceSelected)
            }), "选择投影所在的实例", "打开", "取消");
            if (selected is not int result || result < 0 || result >= instances.Length) return;
            index = result;
        }
        if (ModMinecraft.McInstanceLock.BlocksNavigation(instances[index])) return;
        PageInstanceLeft.Instance = instances[index];
        ModMain.FrmMain.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceSchematics);
    }

    private static void OpenAccounts() => ClassicAccountsPage.Open(ModMain.FrmMain);
}

internal sealed class ClassicLinksPage : MyPageRight
{
    internal const string Glyph =
        "M8,5 L11,2 A5,5 0 0 1 18,9 L15,12 L13.6,10.6 L16.6,7.6 A3,3 0 0 0 12.4,3.4 L9.4,6.4 Z " +
        "M5,8 L2,11 A5,5 0 0 0 9,18 L12,15 L10.6,13.6 L7.6,16.6 A3,3 0 0 1 3.4,12.4 L6.4,9.4 Z " +
        "M6,12.6 L12.6,6 L14,7.4 L7.4,14 Z";

    internal ClassicLinksPage()
    {
        var scroll = new MyScrollViewer {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
        PanScroll = "PanLinks";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, scroll);
        Child = PCLLF.Classic.ClassicFrontend.CreateLinks(scroll, address => ModBase.OpenWebsite(address));
        AnimationSections = scroll.Content as Panel;
        PageEntering += scroll.ScrollToHome;
    }
}

internal static class LauncherMarkup
{
    internal static System.Xml.Linq.XElement PrepareFragment(string text) => PCLLF.Classic.ClassicFrontend.PrepareMarkup(text);
    internal static UIElement LoadFragment(System.Xml.Linq.XElement root) => PCLLF.Classic.ClassicFrontend.LoadMarkup(root);
    internal static UIElement ParseFragment(string text) => PCLLF.Classic.ClassicFrontend.RenderCustomContent(text);
    internal static string ExpandPublicTokens(string text, Func<string, string> escape) => PCLLF.Classic.ClassicFrontend.ExpandTokens(text, escape);
}
