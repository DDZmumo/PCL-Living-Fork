// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
extern alias classicWpf;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using ClassicAnimation = classic::PCL.ModAnimation;
using ClassicMotion = classicWpf::PCLLF.Wpf.Motion.MotionPreferences;
using ClassicWindowing = classicPresentation::PCLLF.Presentation.Windowing;

namespace PCLLF.Native.Facade.Tests;

internal static class OriginalClassicFrontendChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string? linksPath = Environment.GetEnvironmentVariable("PCLLF_LINKS_PREVIEW");
        bool links = !string.IsNullOrWhiteSpace(linksPath);
        string? output = links ? linksPath : Environment.GetEnvironmentVariable("PCLLF_CLASSIC_ABOUT_PREVIEW");
        if (!string.IsNullOrWhiteSpace(output))
        {
            CaptureClassicMore(environment, output, links);
            environment.AssertNoForbiddenIo();
            return;
        }
        var classic = Assembly.Load("PCLLF.Classic");
        Native.Check(classic.GetType("PCL.FormMain")?.BaseType == typeof(Window) &&
            classic.GetType("PCL.FormMain") != typeof(PCL.FormMain), "The classic window must come from the restored frontend.");
        Native.Check(new[] { "PageLoginNide", "PageLoginNideSkin", "PageLoginAuth" }.All(page => classic.GetType("PCL." + page) is null) &&
            classic.GetType("PCL.PageLoginAuthSkin") is not null, "Classic must expose only the current skin-site account panel.");
        foreach (string page in new[] { "FormMain", "Pages/PageLaunch/PageLaunchLeft", "Pages/PageLaunch/PageLaunchRight",
            "Pages/PageSetup/PageSetupUI", "Pages/PageDownload/PageDownloadInstall", "Pages/PageInstance/PageInstanceResources" })
            CheckResource("PCLLF.Classic", page);
        foreach (string view in new[] { "Controls/MyButtonView", "Controls/MyListItemView", "Dialogs/MyMsgTextView" })
            CheckResource("PCLLF.Classic.Presentation", view);
        CheckControlAccess();
        CheckListLogos();
        CheckAccountRules();
        CheckExternalLoginDrop();
        CheckMicrosoftCapePreview();
        CheckHighResolutionCapeSelection(environment);
        CheckJavaVendors();
        CheckJavaSearchCancel(environment);
        CheckLaunchSettings();
        CheckSettingsSections();
        CheckClassicInstanceTools(environment);
        CheckResourceSortMenus(environment);
        CheckFavoritesReentry(environment);
        CheckRetiredHomepagePreset(classic);
        CheckResource("PCLLF.Classic", "Themes/Generic");
        CheckResource("PCLLF.Classic", "Glass/SharedPresentationResources");
        CheckContentShellRouting();
        DesktopCompatibilityChecks.WebP(environment.Root, classicFirst: true);
        CheckRecentWorldSelection(environment.Root);
        CheckHomepageTheme();
        CheckClassicAgent(environment);
        environment.AssertNoForbiddenIo();
    }

    // Render the real classic page under its own resources. The isolated child
    // deliberately avoids starting the launcher's account, update or game services.
    private static void CaptureClassicMore(FixtureEnvironment environment, string output, bool links)
    {
        VisualAssetChecks.VerifyChild(environment);
        Directory.CreateDirectory(output);
        var app = Application.Current;
        var resources = app.Resources;
        var active = LauncherText.Active;
        var selected = LauncherText.Selected;
        var settings = classic::PCL.Settings.Entries.Values.Select(entry => (entry.ValueCache, Saved: entry.ValueCache.ToArray())).ToArray();
        int animation = ClassicAnimation.AniControlEnabled;
        try
        {
            ClassicAnimation.AniControlEnabled = animation + 1;
            void Cache(string key, object value) => classic::PCL.Settings.Entries[key].ValueCache[""] = value;
            Cache("UiBackgroundMode", 0);
            Cache("UiBackgroundColorful", true);
            Cache("UiBackgroundOpacity", 1000);
            Cache("UiPanelOpacity", 1000);
            string key = links ? "links" : "about";
            string[] languages = links
                ? [LauncherText.Normalize(Environment.GetEnvironmentVariable("PCLLF_LINKS_PREVIEW_LANGUAGE"))]
                : ["zh-CN", "en-US"];
            foreach (var language in languages)
            {
                LauncherText.Initialize(language);
                app.Resources = new classic::PCL.ClassicApplicationResources();
                Cache("UiLauncherColorMode", 0);
                classic::PCL.ModSecret.ThemeRefresh(0);
                FrameworkElement page = links ? new classic::PCL.ClassicLinksPage() : new classic::PCL.PageOtherAbout();
                var root = new Grid { Children = { page } };
                root.SetResourceReference(Panel.BackgroundProperty, "ColorBrushBackground");
                var window = new Window { Content = root, Width = 540, Height = 600, Left = -30000, Top = -30000,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    foreach (bool dark in new[] { false, true })
                    {
                        Cache("UiLauncherColorMode", dark ? 1 : 0);
                        classic::PCL.ModSecret.ThemeRefresh(0);
                        VisualAssetChecks.Pump(() => classic::PCL.ModTheme.IsDarkTheme == dark, $"classic {key} palette");
                        foreach (int width in new[] { 540, 820 })
                        {
                            window.Width = width;
                            window.Height = width == 540 ? 600 : 720;
                            window.UpdateLayout();
                            VisualAssetChecks.Observe(350);
                            VisualAssetChecks.Drain();
                            var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                                96, 96, PixelFormats.Pbgra32);
                            image.Render(root);
                            string name = $"classic-{key}-{language}-{(dark ? "dark" : "light")}-{width}.png";
                            VisualAssetChecks.Save(image, Path.Combine(output, name));
                            Console.WriteLine($"{name} {image.PixelWidth}x{image.PixelHeight}");
                            var elements = GlassFeedbackChecks.Visuals(page).ToArray();
                            if (links)
                            {
                                Native.Check(elements.OfType<classic::PCL.MyScrollViewer>().Any(),
                                    "Classic Links must use the classic scroll viewer.");
                                LinksPageChecks.CheckCards(page);
                                continue;
                            }
                            var names = elements.OfType<TextBlock>().Where(label => label.IsVisible).Select(label => label.Text).ToList();
                            Native.Check(names.Contains("龙腾猫跃") && names.IndexOf("龙腾猫跃") < names.IndexOf("PCL Living Fork") &&
                                names.Contains("HerobrineXia") && names.Contains("DDZmumo"), "Classic About credits or author order changed.");
                            Native.Check(elements.OfType<classic::PCL.MyCard>().Count(card => card.IsVisible) >= 2 &&
                                elements.OfType<classic::PCL.MyScrollViewer>().Any(), "Classic About did not use the classic page controls.");
                            var actions = elements.OfType<Button>().Where(button => button.IsVisible).Select(AutomationProperties.GetName).ToList();
                            foreach (string text in new[] { "支持原作者", "项目仓库" })
                                Native.Check(actions.Contains(LauncherText.Get(text)) || names.Contains(LauncherText.Get(text)),
                                    "Missing classic About action " + text);
                        }
                    }
                    if (links)
                    {
                        LinksPageChecks.CheckClicks(useClassic: true);
                        continue;
                    }
                    var headers = GlassFeedbackChecks.Visuals(page).OfType<Expander>().ToArray();
                    Native.Check(headers.Length == 4 && headers.All(e => !e.IsExpanded && e.Content is null),
                        "Classic About must defer the four detail sections.");
                    var licenses = headers.Single(e => AutomationProperties.GetName(e) == LauncherText.Get("许可与版权声明"));
                    licenses.IsExpanded = true;
                    VisualAssetChecks.Pump(() => GlassFeedbackChecks.Visuals(licenses).OfType<Button>()
                        .Any(b => Equals(b.Content, LauncherText.Get("保存对应源码"))), "classic About source export action");
                    var offline = GlassFeedbackChecks.Visuals(licenses).OfType<Expander>()
                        .Single(e => AutomationProperties.GetName(e) == LauncherText.Get("离线许可与来源"));
                    offline.IsExpanded = true;
                    VisualAssetChecks.Pump(() => GlassFeedbackChecks.Visuals(offline).OfType<TextBox>().Any(t =>
                        t.IsReadOnly && t.Text.Contains("MPL")), "classic About bundled notices");
                }
                finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }
            }
        }
        finally
        {
            LauncherText.Initialize(active);
            LauncherText.Select(selected);
            app.Resources = resources;
            ClassicAnimation.AniControlEnabled = animation;
            foreach (var (cache, saved) in settings)
            {
                cache.Clear();
                foreach (var pair in saved) cache[pair.Key] = pair.Value;
            }
        }
        Console.WriteLine(links ? "PASS classic Links cards and classic theme changes."
            : "PASS classic About bilingual credits, actions, classic controls, lazy licenses and bundled notices.");
    }


    private static void CheckClassicAgent(FixtureEnvironment environment)
    {
        var app = Application.Current;
        var previous = app.Resources;
        var storage = classic::PCL.LauncherAgentConfigStore.Storage;
        var config = Native.Field(typeof(PCLLF.Agent.Core.Conversation.AgentConfigurationStore), "_cached");
        var prior = config.GetValue(storage);
        var motion = ClassicMotion.Suppressed;
        Window? window = null;
        try {
            ClassicMotion.Suppressed = true;
            app.Resources = new classic::PCL.ClassicApplicationResources();
            var cpuSetting = classic::PCL.Settings.Entries["UiPreviewForceCpu"].ValueCache;
            bool cached = cpuSetting.TryGetValue("", out object? oldCpu);
            try {
                cpuSetting[""] = true;
                using var forced = new classic::PCL.GlassVoxelStage();
                cpuSetting[""] = false;
                using var automatic = new classic::PCL.GlassVoxelStage();
                Native.Check(forced.ForceCpu && !automatic.ForceCpu, "Classic previews used stale renderer settings.");
            } finally {
                if (cached) cpuSetting[""] = oldCpu!; else cpuSetting.TryRemove("", out _);
            }
            var disabled = new PCLLF.Agent.Core.Conversation.LauncherAgentConfig { Enabled = false };
            config.SetValue(storage, disabled);
            var more = new classic::PCL.PageOtherLeft();
            var menu = more.PanItem;
            Native.Check(menu.Children.OfType<TextBlock>().Select(t => t.Text).SequenceEqual(["工具", "帮助与信息"]),
                "Classic More sections missing.");
            foreach (var (id, title) in new[] { (0, "帮助"), (1, "关于与鸣谢"), (2, "工具百宝箱"), (4, "日志"), (5, "LivingAgent"), (6, "种子探索器"), (7, "友情链接") })
            {
                var item = more.NavigationItem((classic::PCL.FormMain.PageSubType)id);
                Native.Check(item.Title == title && item.Type == classic::PCL.MyListItem.CheckType.RadioBox &&
                    classicPresentation::PCLCS.LegacyAuxiliaryNavigationHost.NormalizeOther(id) == id, "Classic sidebar misrouted " + title);
            }
            var history = new PCLLF.Agent.Core.Conversation.LauncherAgentChatHistoryStore(Path.Combine(environment.Root, "classic-agent"),
                classic::PCL.LauncherApplicationServices.Session.Platform.Credentials!);
            history.SaveThread(new PCLLF.Agent.Core.Conversation.AgentChatThreadRecord { Title = "跨界面测试", Messages = [new() { Text = "测试历史" }] });
            using var conversation = new PCLLF.Agent.Core.Conversation.AgentConversation(storage, history,
                classic::PCL.LauncherAgentRuntimeHost.CreateBridges());
            using var session = new classic::PCL.ClassicAgentSession(conversation);
            var original = new classic::PCL.MyScrollViewer { Content = new TextBlock { Text = "经典主页" } };
            var home = (classic::PCL.GlassHomePage)session.CreateHome(original);
            var picture = new DrawingGroup();
            using (var dc = picture.Open()) {
                dc.DrawRectangle(Brushes.LightSkyBlue, null, new Rect(0, 0, 670, 460));
                for (int x = -400; x < 700; x += 90)
                    dc.DrawLine(new Pen(Brushes.Indigo, 42), new Point(x, 0), new Point(x + 380, 460));
            }
            var image = new DrawingImage(picture);
            image.Freeze();
            var wallpaper = new Grid { Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill } };
            var panel = new Border { Child = home };
            var root = new Grid { Children = { wallpaper, panel } };
            classicPresentation::PCLLF.Presentation.Controls.ClassicFrost.SetBackdrop(root, wallpaper);
            window = new Window { Content = root, Width = 670, Height = 460, Left = -26000, Top = -26000,
                WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
            void Capture(string name)
            {
                if (Environment.GetEnvironmentVariable("PCLLF_CHAT_TEST_RENDER") is not { Length: > 0 } output) return;
                Directory.CreateDirectory(output);
                window.UpdateLayout();
                var view = (FrameworkElement)window.Content;
                var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                VisualAssetChecks.Save(bitmap, Path.Combine(output, $"classic-{name}.png"));
            }
            window.Show();
            VisualAssetChecks.Drain();
            var bar = (Grid)Native.Get(home, "_topBar")!;
            Native.Check(bar.Visibility == Visibility.Collapsed && original.IsVisible &&
                ReferenceEquals(session.ActiveScroll, original), "Disabled Agent hid classic homepage or its scroll owner.");
            var settings = (classic::PCL.GlassAgentSettingsPage)session.SettingsView;
            var settingsPage = new classic::PCL.MyPageRight { Child = settings, AnimationSections = (Grid)settings.Content };
            panel.Child = settingsPage;
            session.OpenSettings();
            VisualAssetChecks.Drain();
            Native.Check(session.SettingsView is classic::PCL.GlassAgentSettingsPage { IsVisible: true, ActualWidth: > 400 },
                "Failed to display Agent settings in classic detail page.");
            Native.Check(ReferenceEquals(classicWpf::PCLLF.Wpf.Glass.GlassMaterial.GetWallpaperSource(session.SettingsView), image) &&
                ReferenceEquals(classicWpf::PCLLF.Wpf.Glass.GlassMaterial.GetWallpaperHost(session.SettingsView), wallpaper), "Settings lost the classic wallpaper.");
            var light = new Dictionary<string, object>();
            void Palette(bool dark)
            {
                var roles = new Dictionary<string, string> {
                    ["1"] = "#DCE2EB", ["3"] = "#91AAFF", ["7"] = "#2B3851", ["Gray5"] = "#586275", ["Gray6"] = "#3C4656",
                    ["OnAccent"] = "#141B2B", ["TextSecondary"] = "#B4BECD", ["Card"] = "#F5252932", ["Popup"] = "#2B303B",
                    ["HalfWhite"] = "#55252932", ["White"] = "#252932", ["SuccessText"] = "#8ED8AF", ["DangerText"] = "#FFB3BA"
                };
                foreach (var (role, value) in roles) {
                    string key = "ColorBrush" + role;
                    if (dark) {
                        light[key] = app.Resources[key];
                        app.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
                    } else app.Resources[key] = light[key];
                }
                classic::PCL.ModTheme.NotifyThemeChanged();
                VisualAssetChecks.Drain();
            }
            Capture("settings");
            Palette(true);
            settings.RefreshPalette();
            if (!SystemParameters.HighContrast) Native.Check(
                settings.FindResource("GlassPresentationText") is SolidColorBrush { Color.R: 220 } &&
                settings.FindResource("GlassPresentationAccent") is SolidColorBrush { Color.R: 145 } &&
                settings.FindResource("GlassPresentationFieldFocused") is SolidColorBrush { Color.R: 37 },
                "Classic controls lost the dark palette on re-entry.");
            Capture("settings-dark");
            CheckClassicMotion(settingsPage, 4);
            var logs = new classic::PCL.ClassicLogsPage(window);
            panel.Child = logs;
            var before = logs.GetAllAnimControls((FrameworkElement)logs.Child).ToArray();
            logs.Present(new(GameRunOutcome.Normal, "测试实例", "1.21.1", DateTime.Today, DateTime.Today.AddMinutes(9), 0,
                "游戏已正常退出。", []), new([], "本次运行日志与 4 份历史日志"));
            VisualAssetChecks.Drain();
            Native.Check(before.Length == 2 && before.SequenceEqual(logs.GetAllAnimControls((FrameworkElement)logs.Child)),
                "Late log results replaced animated classic cards.");
            Capture("logs-dark");
            Palette(false);
            Capture("logs");
            CheckClassicMotion(logs, 2);
            var bridges = classic::PCL.LauncherAgentRuntimeHost.CreateBridges();
            Native.Check(bridges.Settings?.ActiveShell == PCLLF.Agent.Core.Bridges.LauncherShellKind.Classic &&
                bridges.Workspace.GetType().Assembly == typeof(classic::PCL.FormMain).Assembly &&
                bridges.Accounts?.GetType().Assembly == typeof(classic::PCL.FormMain).Assembly, "Classic Agent targeted the wrong shell.");
            panel.Child = home;
            config.SetValue(storage, disabled with { Enabled = true });
            var previousMode = PCLCS.PackGuard.ModeEnabled;
            try {
                PCLCS.PackGuard.ModeEnabled = () => true;
                home.RefreshAgentAvailability();
                home.SetActiveMode(true);
                Native.Check(bar.Visibility == Visibility.Collapsed && Native.Get(home, "_agentChatView") == null,
                    "Pack mode still exposed Living despite the shared home guard.");
            } finally { PCLCS.PackGuard.ModeEnabled = previousMode; }
            home.RefreshAgentAvailability();
            home.SetActiveMode(true);
            var chat = (classic::PCL.GlassAgentChatView)Native.Get(home, "_agentChatView")!;
            VisualAssetChecks.Pump(() => chat.IsHistoryReady && chat.IsVisible, "Classic LivingAgent chat");
            Native.Check(bar.IsVisible && !original.IsVisible && ReferenceEquals(session.ActiveScroll, chat.Scroll) &&
                chat.Conversation.Threads.Any(t => t.Title == "跨界面测试"),
                "Classic chat did not restore shared history.");
            var composer = (classicWpf::PCLLF.Wpf.Glass.GlassSurface)Native.Get(chat, "_composerShell")!;
            window.UpdateLayout();
            var send = (Button)Native.Get(chat, "_actionCircleButton")!;
            double sendRight = send.TranslatePoint(new Point(send.ActualWidth, 0), root).X;
            Native.Check(send.ActualWidth > 0 && sendRight <= root.ActualWidth - 15 - 40,
                "Classic send button overlaps the floating action column.");
            Native.Check(ReferenceEquals(composer.WallpaperSource, image) && ReferenceEquals(composer.WallpaperHost, wallpaper)
                && composer.BlurRadius > 0 && classicWpf::PCLLF.Wpf.Glass.GlassMaterial.GetOpacityMultiplier(composer) < 1, "Classic chat lost the frost layer.");
            Capture("chat");
            var dialog = new classic::PCL.MyMsgText(new classic::PCL.ModMain.MyMsgBoxConverter {
                Title = "Minecraft 出现错误", Text = "测试报告", Button1 = "确定"
            });
            Native.Check(dialog.PanBtn.Children.OfType<classic::PCL.MyButton>().Any(btn => btn.Text == "Agent 审查"),
                "Missing classic Agent crash action.");
            session.OpenCrashDiagnosis("测试报告");
            Native.Check(((TextBox)Native.Get(chat, "_inputBox")!).Text.Contains("测试报告"), "Missing diagnostic prompt.");
            config.SetValue(storage, disabled);
            home.RefreshAgentAvailability();
            VisualAssetChecks.Drain();
            Native.Check(!bar.IsVisible && original.IsVisible && !chat.IsVisible, "Disabling Agent failed to restore original homepage.");
            var off = new classic::PCL.MyMsgText(new classic::PCL.ModMain.MyMsgBoxConverter {
                Title = "Minecraft 出现错误", Text = "测试报告", Button1 = "确定"
            });
            Native.Check(!off.PanBtn.Children.OfType<classic::PCL.MyButton>().Any(btn => btn.Text == "Agent 审查"),
                "Disabled Agent still available from classic crash dialog.");
        } finally {
            window?.Close();
            ClassicMotion.Suppressed = motion;
            config.SetValue(storage, prior);
            app.Resources = previous;
        }
    }

    private static bool WindowsAllowsMotion => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal static void CheckClassicMotion(classic::PCL.MyPageRight page, int sections)
    {
        var priorProfile = ClassicMotion.Profile;
        bool suppressed = ClassicMotion.Suppressed;
        var groups = ClassicAnimation.AniGroups;
        var last = Native.Field(typeof(ClassicAnimation), "AniLastTick");
        object? tick = last.GetValue(null);
        var speed = classic::PCL.Settings.Entries["SystemDebugAnim"].ValueCache;
        bool cached = speed.TryGetValue("", out var original);
        var body = (FrameworkElement)page.Child;
        var targets = page.GetAllAnimControls(body).ToArray();
        Native.Check(!ClassicAnimation.AniRunning && targets.Length == sections && targets.All(t => t is not TextBlock),
            "Classic page should transition as complete sections.");
        try {
            ClassicAnimation.AniGroups = new();
            speed[""] = 9;
            string transition = "PageRight PageChange " + page.PageUuid;
            void Finish()
            {
                for (int i = 0; i < 36 && ClassicAnimation.AniIsRun(transition); i++) {
                    last.SetValue(null, classic::PCL.ModBase.GetTimeMs());
                    ClassicAnimation.AniTimer(40);
                }
                Native.Check(!ClassicAnimation.AniIsRun(transition), "Classic page transition did not finish.");
            }
            foreach (var profile in new[] { VisualProfile.Quality, VisualProfile.Performance }) {
                ClassicMotion.SetProfile(profile);
                bool animate = profile == VisualProfile.Quality && WindowsAllowsMotion;
                Native.Check(ClassicMotion.AllowsAnimation == animate, $"Classic {profile} ignored the motion policy.");
                if (profile == VisualProfile.Quality && !animate)
                    Console.WriteLine("SKIP classic animated entrance under Windows accessibility settings. Checking immediate display.");
                for (int cycle = 0; cycle < 2; cycle++) {
                    page.PageState = classic::PCL.MyPageRight.PageStates.ContentEnter;
                    page.TriggerEnterAnimation(body);
                    if (animate)
                        Native.Check(targets.All(t => t.Opacity == 0 && t.RenderTransform is TranslateTransform { Y: -16 }), "Classic entrance skipped.");
                    else
                        Native.Check(targets.All(t => t.IsHitTestVisible && t.Opacity == 1 && t.RenderTransform is not TranslateTransform),
                            "Reduced-motion sections were hidden, displaced or inactive before the first tick.");
                    Finish();
                    Native.Check(targets.All(t => t.IsHitTestVisible && t.Opacity > .99), "Classic sections did not reappear.");
                    page.PageOnExit();
                    Finish();
                    Native.Check(body.Visibility == Visibility.Collapsed, "Classic page remained visible after exit.");
                    if (!animate)
                        Native.Check(targets.All(t => !t.IsHitTestVisible && t.Opacity == 1 && t.RenderTransform is not TranslateTransform),
                            "Reduced-motion exit faded or moved sections, or left them interactive.");
                }
            }
        } finally {
            ClassicMotion.SetProfile(priorProfile);
            ClassicMotion.Suppressed = suppressed;
            ClassicAnimation.AniGroups = groups;
            last.SetValue(null, tick);
            if (cached) speed[""] = original!; else speed.TryRemove("", out _);
        }
    }

    private static void CheckMicrosoftCapePreview()
    {
        var type = typeof(classic::PCL.ClassicSkinLibraryView);
        object view = RuntimeHelpers.GetUninitializedObject(type);
        var target = new PCLCS.Applications.SkinLibraryTarget(PCLCS.Applications.AccountProvider.Microsoft, "Fixture", "fixture", "");
        Native.Set(view, "_account", new classic::PCL.SkinLibraryAccount(target, null, false, new(), null));
        Native.Set(view, "_kind", PCLCS.Applications.SkinTextureKind.Cape);
        var uri = new Uri($"https://example.invalid/{Guid.NewGuid():N}.png");
        var texture = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        var gallery = new classic::PCL.SkinGallery(new WrapPanel(), () => { });
        Native.Set(view, "_gallery", gallery);
        void Cache(object key) {
            var selection = Native.Field(gallery.GetType(), "_cape").FieldType;
            Native.Set(gallery, "_cape", Activator.CreateInstance(selection, Native.Flags, null,
                [key, Task.FromResult(texture), new CancellationTokenSource()], null));
        }
        try {
            var cape = new PCLCS.Applications.MicrosoftCape("owned", "Fixture cape", false, uri);
            Native.Set(view, "_microsoftCapes", new[] { cape });
            Native.Check(Native.Call(type, "ViewerCape", view) is null,
                "A Microsoft account with no active cape must preview a player without a cape.");
            Native.Set(view, "_selectedCape", "local");
            Cache("local");
            Native.Check(Native.Call(type, "ViewerCape", view) is null,
                "A previous local cape selection must not appear in the Microsoft account preview.");
            Cache(uri);
            Native.Set(view, "_microsoftCapes", new[] { cape with { Active = true } });
            Native.Check(ReferenceEquals(Native.Call(type, "ViewerCape", view), texture),
                "The active Microsoft cape must appear in the preview.");
        }
        finally { gallery.Close(); }
    }

    private static void CheckHighResolutionCapeSelection(FixtureEnvironment environment)
    {
        const int width = 1280, height = 640, stride = width * 4;
        var pixels = new uint[width * height];
        Array.Fill(pixels, 0xffadffffu);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride)));
        using var png = new MemoryStream();
        encoder.Save(png);
        var store = new SkinLibraryStore(Path.Combine(environment.Data, "classic-hd-cape"), _ => { });
        var cape = store.ImportTexture("Classic HD cape", png.ToArray(), SkinTextureKind.Cape);
        var service = (classic::PCL.SkinLibraryApplicationService)Activator.CreateInstance(typeof(classic::PCL.SkinLibraryApplicationService), Native.Flags,
            null, [store], null)!;
        var workerTexture = Task.Run(() => service.LoadPreview(cape.Id, SkinTextureKind.Cape).Texture).GetAwaiter().GetResult();
        Native.Check(workerTexture.IsFrozen, "The Classic preview fixture did not decode a real frozen PNG frame on its worker.");

        var settings = Native.Field(typeof(classic::PCL.Settings), "Backend").GetValue(null)!;
        var settingsHost = (PCLCS.LegacySettingsHost<classic::PCL.ModMinecraft.McInstance>)Native.Get(settings, "host")!;
        var readRegistry = settingsHost.ReadRegistry;
        var provider = classic::PCL.Settings.Entries["LoginType"].ValueCache;
        bool hadProvider = provider.TryGetValue("", out object? priorProvider);
        var application = Application.Current;
        var previousResources = application.Resources;
        classic::PCL.ClassicSkinLibraryView? view = null;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            settingsHost.ReadRegistry = (folder, key, fallback) => key == PCLCS.LfRegistryStorage.LoginTypeName ? "5" : readRegistry(folder, key, fallback);
            view = new classic::PCL.ClassicSkinLibraryView(true, () => null!);
            Native.Set(view, "_library", service);
            Native.Call(typeof(classic::PCL.ClassicSkinLibraryView), "Reload", view, false);
            var grid = (WrapPanel)Native.Get(view, "_grid")!;
            var tile = grid.Children.OfType<Border>().Single();
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Native.Check(Equals(Native.Get(view, "_selectedCape"), cape.Id) && ((TextBlock)Native.Get(view, "_name")!).Text == cape.Name,
                "Clicking the Classic cape tile did not update the selection and preview name.");
            VisualAssetChecks.Pump(() => SkinLibraryChecks.HasCapeMesh(view), "Classic selected HD cape");
            var viewer = Native.Get(view, "_viewer")!;
            var scene = (Model3DGroup)((ModelVisual3D)Native.Get(viewer, "_visual")!).Content;
            var swing = (AxisAngleRotation3D)Native.Get(viewer, "_capeSwing")!;
            var capePart = scene.Children.OfType<Model3DGroup>().Single(part => part.Transform is RotateTransform3D rotation && ReferenceEquals(rotation.Rotation, swing));
            var material = (DiffuseMaterial)capePart.Children.OfType<GeometryModel3D>().Single().Material;
            var bitmap = (BitmapSource)((ImageBrush)material.Brush).ImageSource;
            var sample = new byte[4];
            bitmap.CopyPixels(new Int32Rect(width / 2, height / 2, 1, 1), sample, 4, 0);
            Native.Check(material.IsFrozen && bitmap.PixelWidth == width && bitmap.PixelHeight == height && sample.SequenceEqual(new byte[] { 255, 255, 173, 255 }),
                "The Classic 3D cape lost its frozen material, resolution or pixels.");
            Console.WriteLine("PASS classic cape selection: clicked tile, worker-decoded HD texture, and rendered 3D cape material.");

            view.Leave();
            SkinLibraryChecks.CheckReleased(view);
            CheckBatchSkinSelection(environment, service);
        }
        finally {
            view?.Leave();
            settingsHost.ReadRegistry = readRegistry;
            if (hadProvider) provider[""] = priorProvider!; else provider.TryRemove("", out _);
            application.Resources = previousResources;
        }
    }

    private static void CheckBatchSkinSelection(FixtureEnvironment environment, classic::PCL.SkinLibraryApplicationService service)
    {
        string[] files = Enumerable.Range(0, 37).Select(i => {
            string file = Path.Combine(environment.Data, $"skin-{i:D2}.png");
            File.WriteAllBytes(file, SkinLibraryChecks.Png(64, 64, (byte)(80 + i)));
            return file;
        }).ToArray();
        var view = new classic::PCL.ClassicSkinLibraryView(false, () => null!);
        var type = view.GetType();
        Native.Set(view, "_library", service);
        var content = new StackPanel { Margin = new Thickness(25, 10, 25, 25) };
        foreach (var card in view.Cards) content.Children.Add(card);
        var scroll = new classic::PCL.MyScrollViewer { Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var window = SkinLibraryChecks.GalleryWindow(scroll);
        try {
            var grid = (WrapPanel)Native.Get(view, "_grid")!;
            var slim = (classic::PCL.MyRadioBox)Native.Get(view, "_slim")!;
            var classicModel = (classic::PCL.MyRadioBox)Native.Get(view, "_classic")!;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Native.Call(type, "Reload", view, false);
            var import = grid.Dispatcher.InvokeAsync(async () => {
                await (Task)Native.Call(type, "ImportFilesAsync", view, (object)files)!;
            }).Task.Unwrap();
            VisualAssetChecks.Pump(() => import.IsCompleted, "Classic skin batch import");
            import.GetAwaiter().GetResult();
            SkinLibraryChecks.CheckScrollingGallery(window, grid, 37, 80);
            scroll.ScrollToTop();
            window.UpdateLayout();
            // Restart thumbnail work and change models before the refreshed images arrive.
            var switches = grid.Dispatcher.InvokeAsync(() => {
                Native.Call(type, "Reload", view, false);
                var tiles = grid.Children.Cast<Border>().ToArray();
                Native.Check(tiles.Length == 37, "Batch import did not create every tile.");
                window.UpdateLayout();
                for (int index = 0; index < 20; index++) {
                    tiles[index].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    Native.Check(ReferenceEquals(tiles[^1], grid.Children[36]), "Selecting a skin replaced unrelated tiles.");
                    slim.SetChecked(true, true);
                    Native.Check(ReferenceEquals(tiles[^1], grid.Children[36]), "Switching model replaced unrelated tiles.");
                }
            }).Task;
            VisualAssetChecks.Pump(() => switches.IsCompleted, "Classic rapid model changes");
            switches.GetAwaiter().GetResult();
            VisualAssetChecks.Pump(() => SkinLibraryChecks.RightArmWidth(view) == 3, "Classic selected Slim model after rapid changes");
            Native.Check(service.List().Count(e => e.Model == SkinModel.Slim) == 20, "Batch model changes did not persist.");
            var repeated = grid.Dispatcher.InvokeAsync(async () => {
                for (int i = 0; i < 10; i++) {
                    classicModel.SetChecked(true, true);
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);
                    slim.SetChecked(true, true);
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);
                }
            }).Task.Unwrap();
            VisualAssetChecks.Pump(() => repeated.IsCompleted, "Classic skin model switch input");
            repeated.GetAwaiter().GetResult();
            VisualAssetChecks.Pump(() => SkinLibraryChecks.RightArmWidth(view) == 3, "Classic selected Slim model after repeated switches");
            Native.Check(Equals(Native.Get(view, "_selectedSkin"), "skin-19.png") && service.List()[19].Model == SkinModel.Slim,
                "Rapid switches left the last model out of sync.");
            SkinLibraryChecks.CheckScrollingGallery(window, grid, 37, 80, slimCount: 20);
            Console.WriteLine($"PASS Classic batch of 37 skins, 40 model switches, all thumbnails checked in {timer.ElapsedMilliseconds} ms.");
            view.Leave();
            SkinLibraryChecks.CheckReleased(view);
        } finally { view.Leave(); window.Close(); }
    }

    internal static void PreviewVisibility(FrameworkElement element, string name) {
        if (Environment.GetEnvironmentVariable("PCLLF_VISIBILITY_PREVIEW") is not { Length: > 0 } dir) return;
        if (!element.IsLoaded) {
            element.Measure(new Size(680, double.PositiveInfinity));
            element.Arrange(new Rect(0, 0, 680, element.DesiredSize.Height));
            element.UpdateLayout();
        }
        var bounds = new Rect(element.RenderSize);
        var viewbox = VisualTreeHelper.GetParent(element) is Visual parent
            ? element.TransformToAncestor(parent).TransformBounds(bounds) : bounds;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) {
            drawing.DrawRectangle(Brushes.WhiteSmoke, null, bounds);
            drawing.DrawRectangle(new VisualBrush(element) { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = viewbox }, null, bounds);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        VisualAssetChecks.Save(bitmap, System.IO.Path.Combine(dir, name + ".png"));
    }

    internal static void CheckJavaSearchCancel(FixtureEnvironment environment)
    {
        var app = Application.Current;
        var original = app.Resources;
        var context = SynchronizationContext.Current;
        try {
            app.Resources = new classic::PCL.ClassicApplicationResources();
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
            var page = new classic::PCL.PageSetupLaunch();
            var response = new TaskCompletionSource<IReadOnlyList<JavaRuntimePackage>>();
            int requests = 0;
            CancellationToken current = default;
            var view = new classic::PCL.ClassicJavaDownloadView(page, (_, _, _, _, token) => {
                requests++;
                current = token;
                return response.Task;
            });
            var timer = (System.Windows.Threading.DispatcherTimer)Native.Get(view, "_debounce")!;
            page.OpenJavaDownloadPanel();
            view.Start();
            try {
                page.TextJavaDownloadMajor.Text = "17";
                Native.Check(timer.IsEnabled && requests == 0, "Changing the Java filter did not schedule a search.");
                ((classic::PCL.MyButton)Native.Get(view, "_retry")!).PerformClick();
                Native.Check(requests == 1 && !current.IsCancellationRequested, "Manual Java search did not start.");
                page.BtnCancelJavaDownloadSearch.PerformClick();
                response.SetResult([]);
                VisualAssetChecks.Drain();
                Native.Check(current.IsCancellationRequested && !timer.IsEnabled && requests == 1 &&
                    page.BtnCancelJavaDownloadSearch.Visibility == Visibility.Collapsed,
                    "Canceling a manual Java search left a second request scheduled.");
                page.TextJavaDownloadMajor.Text = "21";
                VisualAssetChecks.Pump(() => requests == 2, "Resume automatic Java search after a new filter");
            } finally { view.Stop(); page.CloseJavaDownloadPanel(); }
        } finally {
            SynchronizationContext.SetSynchronizationContext(context);
            app.Resources = original;
        }
        environment.AssertNoForbiddenIo();
    }

    private static void CheckLaunchSettings()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var page = new classic::PCL.PageSetupLaunch();
            Native.Check(classic::PCL.SettingService.GetKey(page.CheckLaunchLog) == "LaunchShowLog",
                "The classic settings page did not use the shared log preference.");
            foreach (var (root, prefix) in new (DependencyObject, string)[] {
                (page, "Launch"), (new classic::PCL.PageInstanceSetup(), "Version") }) {
                var settings = Keys(root).ToList();
                int jlw = settings.IndexOf(prefix + "AdvanceDisableJLW");
                Native.Check(jlw >= 0 && settings.ElementAtOrDefault(jlw + 1) == prefix + "AdvanceDisableKeybindPatch",
                    $"Classic {prefix} settings lost the independent keybind switch below JLW.");
            }
            var cards = page.PanMain.Children.OfType<classic::PCL.MyCard>().Select(card => card.Title).ToArray();
            Native.Check(!cards.Contains("离线皮肤"), "Classic launch settings must not expose the old global skin editor.");
            Native.Check(cards.Contains("内存分配") && cards.Contains("高级选项"),
                "The classic launch page must retain the cards beside the old skin editor.");
            var appearance = new classic::PCL.PageSetupUI();
            var effects = appearance.PanMain.Children.OfType<classic::PCL.MyCard>().Single(card => card.Title == "视觉效果");
            var picker = LogicalTreeHelper.GetChildren(effects).OfType<classic::PCL.VisualProfilePicker>().Single();
            var profiles = classic::PCL.Settings.Entries[VisualProfiles.Key].ValueCache;
            bool cached = profiles.TryGetValue("", out var savedProfile);
            try {
                foreach (var mode in new[] { VisualProfile.Performance, VisualProfile.Quality, VisualProfile.Balanced }) {
                    profiles[""] = (int)mode;
                    classic::PCL.SettingService.RefreshSettings(effects);
                    appearance.RefreshProfileControls();
                    var choices = ((Panel)picker.Children[0]).Children.OfType<RadioButton>().ToArray();
                    Native.Check(choices.Length == 3 && AutomationProperties.GetAutomationId(choices.Single(c => c.IsChecked == true)) ==
                        VisualProfiles.Key + "." + mode && appearance.PanVisualizerControls.IsEnabled == (mode != VisualProfile.Performance),
                        "Classic visual settings not refreshed: " + mode);
                }
                PreviewVisibility(effects, "profiles-classic");
            } finally {
                if (cached) profiles[""] = savedProfile!; else profiles.TryRemove("", out _);
            }
            var originalTracks = classic::PCL.ModMusic.MusicAllList;
            try {
                var card = (classic::PCL.MyCard)appearance.FindName("CardMusic");
                var volume = (FrameworkElement)appearance.FindName("PanMusicVolume");
                classic::PCL.ModMusic.MusicAllList = null;
                appearance.MusicRefreshUI();
                Native.Check(card.Title == "背景音乐" && volume.Visibility == Visibility.Collapsed,
                    "Classic personalization must load before the source transfers its playlist.");
                classic::PCL.ModMusic.MusicAllList = ["track-a.wav", "track-b.wav"];
                appearance.MusicRefreshUI();
                Native.Check(card.Title == "背景音乐（2 首）" && volume.Visibility == Visibility.Visible,
                    "Classic personalization must reflect transferred tracks without scanning the directory.");
                classic::PCL.ModMusic.MusicAllList = [];
                appearance.MusicRefreshUI();
                Native.Check(card.Title == "背景音乐" && volume.Visibility == Visibility.Collapsed,
                    "Classic personalization retained a stale playlist.");
            } finally { classic::PCL.ModMusic.MusicAllList = originalTracks; }
            static bool HasCpuSwitch(DependencyObject control) =>
                control is classic::PCL.MyCheckBox box && classic::PCL.SettingService.GetKey(box) == "UiPreviewForceCpu" ||
                LogicalTreeHelper.GetChildren(control).OfType<DependencyObject>().Any(HasCpuSwitch);
            Native.Check(HasCpuSwitch(appearance), "Missing classic CPU preview toggle.");
            Native.Check(appearance.CardSwitch.Parent is StackPanel && appearance.CardSwitch.Visibility == Visibility.Visible &&
                appearance.CheckHiddenPageLink.Visibility == Visibility.Visible && appearance.CheckHiddenPageLink.IsEnabled &&
                classic::PCL.SettingService.GetKey(appearance.CheckHiddenPageLink) == "UiHiddenPageLink",
                "The classic visibility card or multiplayer preference is inaccessible.");
            static IEnumerable<string> Keys(DependencyObject root) {
                if (root is classic::PCL.MyCheckBox box && classic::PCL.SettingService.GetKey(box) is { Length: > 0 } key)
                    yield return key;
                foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                    foreach (string name in Keys(child)) yield return name;
            }
            PreviewVisibility(appearance.CardSwitch, "classic");
            var keys = Keys(appearance.CardSwitch).ToArray();
            var expected = PCLCS.LauncherVisibility.Main.Concat(PCLCS.LauncherVisibility.Setup)
                .Concat(PCLCS.LauncherVisibility.More).Concat(PCLCS.LauncherVisibility.Features).Select(item => item.Key);
            Native.Check(keys.Order().SequenceEqual(expected.Order()), "The classic and modern visibility controls use different settings.");
            Native.Check(!Native.Entries.Contains("UiLauncherLogo") && !Native.Entries.Contains("GlassUiLauncherLogo") &&
                !PCLCS.ShellScopedSettings.IsScoped("UiLauncherLogo"), "The retired logo splash setting is still registered.");
        }
        finally { application.Resources = originalResources; }
    }

    private static void CheckClassicInstanceTools(FixtureEnvironment environment)
    {
        var app = Application.Current;
        var previous = app.Resources;
        var oldInstance = classic::PCL.PageInstanceLeft.Instance;
        var oldLeft = classic::PCL.ModMain.FrmInstanceLeft;
        Window? window = null;
        try {
            app.Resources = new classic::PCL.ClassicApplicationResources();
            string game = Path.Combine(environment.Root, "classic-tools", "versions", "风暴恋人（新）");
            Directory.CreateDirectory(Path.Combine(game, "config"));
            Directory.CreateDirectory(Path.Combine(game, "mods"));
            Directory.CreateDirectory(Path.Combine(game, "resourcepacks"));
            Directory.CreateDirectory(Path.Combine(game, "saves", "新世界"));
            File.WriteAllText(Path.Combine(game, "config", "sample.cfg"), "fixture");
            File.WriteAllText(Path.Combine(game, "options.txt"), "fixture");
            File.WriteAllText(Path.Combine(game, "saves", "新世界", "level.dat"), "fixture");
            File.WriteAllText(Path.Combine(game, "servers.dat"), "fixture");
            var icon = ModpackExportChecks.IconFile(game);
            Directory.CreateDirectory(Path.Combine(game, "shaderpacks"));
            for (int i = 1; i <= 6; i++) {
                using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(game, "resourcepacks", $"Pack-{i}.zip"),
                    System.IO.Compression.ZipArchiveMode.Create);
                System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, icon, "pack.png");
            }
            File.WriteAllText(Path.Combine(game, "shaderpacks", "Aurora.zip"), "fixture");
            File.WriteAllText(Path.Combine(game, "mods", "demo.jar"), "fixture");
            var version = new McVersion("1.20.1");
            version.ModLoaderVersions[ModLoaders.Forge] = "47.4.18";
            var instance = new classic::PCL.ModMinecraft.McInstance(game) {
                Version = version, State = classic::PCL.ModMinecraft.McInstance.McInstanceState.Forge,
                Logo = classic::PCL.ModBase.PathImage + "Blocks/Anvil.png"
            };
            classic::PCL.PageInstanceLeft.Instance = instance;
            classic::PCL.ModMain.FrmInstanceLeft = new classic::PCL.PageInstanceLeft();
            var clone = new classic::PCL.PageInstanceClone();
            var export = new classic::PCL.PageInstanceExport();
            var controller = Native.Property(typeof(classic::PCL.PageInstanceExport), "Controller").GetValue(export)!;
            var host = Native.Get(controller, "host")!;
            Native.Set(host, "GameRoot", (Func<classic::PCL.ModMinecraft.McInstance,string>)(_ => game + Path.DirectorySeparatorChar));
            Native.Set(host, "JavaType", (Func<classic::PCL.ModMinecraft.McInstance,int>)(_ => 0));
            Native.Set(host, "Info", (Action<string>)(_ => {}));
            int saveRequests = 0;
            Native.Set(host, "ModpackEnabled", (Func<bool>)(() => false));
            Native.Set(host, "TaskNames", (Func<IEnumerable<string>>)(() => Array.Empty<string>()));
            Native.Set(host, "SaveFile", (Func<string, string, string?, List<(string, string)>, string?>)((_, _, _, formats) => {
                Native.Check(formats.Count == 1 && formats[0].Item1 == "zip", "Bundled launcher allowed a standalone format.");
                saveRequests++;
                return null;
            }));
            var canvas = new Grid { Background = new SolidColorBrush(Color.FromRgb(232, 240, 250)) };
            window = new Window { Content = canvas, WindowStyle = WindowStyle.None, Width = 820, Height = 940,
                ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000 };
            void Layout(string name) {
                window.UpdateLayout();
                VisualAssetChecks.Observe(320);
                if (Environment.GetEnvironmentVariable("PCLLF_EXPORT_PREVIEW") is { Length: > 0 } dir) {
                    var image = new RenderTargetBitmap((int)canvas.ActualWidth, (int)canvas.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(canvas);
                    VisualAssetChecks.Save(image, Path.Combine(dir, "classic-" + name + ".png"));
                }
            }
            canvas.Children.Add(clone);
            window.Show();
            Layout("clone");
            Native.Check(GlassFeedbackChecks.Visuals(clone).OfType<classic::PCL.ClassicWorkflowStep>().Count() == 3,
                "Classic clone lost a workflow step.");
            canvas.Children.Clear();
            canvas.Children.Add(export);
            Layout("export");
            Native.Check(!GlassFeedbackChecks.Visuals(export).OfType<TextBlock>().Any(label => label.IsVisible && label.Text == "未选择文件"),
                "Classic setting checkboxes were mistaken for a resource inventory.");
            var choices = ((System.Windows.Controls.Primitives.UniformGrid)export.FindName("ShareChoices")).Children.OfType<RadioButton>().ToArray();
            Native.Check(choices.Length == 3 && choices[2].IsChecked == true, "Classic default sharing choice is missing.");
            choices[0].IsChecked = true;
            Native.Check(!export.CheckOptionsPcl.Checked && export.CheckAdvancedModrinth.IsVisible, "Classic standalone choice was ignored.");
            choices[1].IsChecked = true;
            Native.Check(export.CheckOptionsPcl.Checked && !export.CheckOptionsModpackMode.Checked, "Classic free launcher selection was ignored.");
            choices[2].IsChecked = true;
            export.BtnExport.PerformClick();
            Native.Check(saveRequests == 1, "The fixed export command must reach the save dialog exactly once.");
            var picker = GlassFeedbackChecks.Visuals(export).OfType<Expander>().First(e => e.Content is Panel body &&
                body.Children.Contains((UIElement)export.PanOptionsResourcePacks.Parent));
            picker.IsExpanded = true;
            Layout("export-expanded");
            var rows = GlassFeedbackChecks.Visuals(picker).OfType<CheckBox>().Where(c => c.Content is DockPanel).ToArray();
            Native.Check(rows.Length == 4 && !export.CheckOptionsSaves.Checked && !export.CheckOptionsServers.Checked,
                "Classic resource paging or private defaults are wrong.");
            rows[0].IsChecked = false;
            VisualAssetChecks.Drain();
            Native.Check(export.PanOptionsResourcePacks.Children.OfType<classic::PCL.MyCheckBox>().Count(c => c.Checked) == 5,
                "The classic file choice did not reach the real export controller.");
            var resourceToggle = GlassFeedbackChecks.Visuals(export).OfType<CheckBox>().Single(check =>
                AutomationProperties.GetName(check) == "资源包");
            resourceToggle.IsChecked = false;
            VisualAssetChecks.Drain();
            Native.Check(!export.CheckOptionsResourcePacks.Checked && export.PanOptionsResourcePacks.Visibility == Visibility.Collapsed,
                "Classic resource toggle did not exclude all file rules.");
            resourceToggle.IsChecked = true;
            VisualAssetChecks.Drain();
            Native.Check(export.CheckOptionsResourcePacks.Checked && export.PanOptionsResourcePacks.Visibility == Visibility.Visible,
                "Classic resource toggle failed to restore file choices.");
            window.Width = 430;
            Layout("export-narrow");
            Native.Check(((System.Windows.Controls.Primitives.UniformGrid)export.FindName("ShareChoices")).Columns == 1, "Narrow classic share choices did not stack.");
            window.Width = 820;
            picker.IsExpanded = false;
            ((classic::PCL.MyButton)export.FindName("BtnEditPackPolicy")).PerformClick();
            export.PanBack.ScrollToBottom();
            Layout("export-policy");
            Native.Check(export.PackPolicySlot.IsExpanded && export.PackPolicySlot.ActualHeight > 100 &&
                !export.BtnEditPackPolicy.IsVisible, "Classic policy editor failed to expand.");
            choices[1].IsChecked = true;
            choices[2].IsChecked = true;
            Native.Check(export.PackPolicySlot.Content == null, "Changing the export mode retained an inactive policy editor.");
            VisualAssetChecks.Observe(400);
            foreach (var (role, color) in new Dictionary<string, string> {
                ["1"] = "#E0E5EF", ["2"] = "#A2C0FF", ["3"] = "#93B6FF", ["7"] = "#334560", ["Gray5"] = "#606C80", ["Gray6"] = "#404757",
                ["OnAccent"] = "#101621", ["Card"] = "#FF222831", ["TextSecondary"] = "#C0CAD9", ["HalfWhite"] = "#44212A37",
                ["White"] = "#242B35", ["Popup"] = "#252D39", ["Background"] = "#171C24"
            }) app.Resources["ColorBrush" + role] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            canvas.Background = new SolidColorBrush(Color.FromRgb(23,28,36));
            classic::PCL.ModTheme.NotifyThemeChanged();
            export.PanBack.ScrollToTop();
            Layout("export-dark");
            Native.Check(export.PanAllBack.FindResource("GlassPresentationText") is SolidColorBrush { Color.R: 224 } || SystemParameters.HighContrast,
                "Classic export did not follow the active text palette.");
            canvas.Children.Clear();
            canvas.Children.Add(clone);
            Layout("clone-dark");
        } finally {
            if (window != null) { window.Content = null; window.Close(); }
            classic::PCL.PageInstanceLeft.Instance = oldInstance;
            classic::PCL.ModMain.FrmInstanceLeft = oldLeft;
            app.Resources = previous;
        }
    }

    private static void CheckSettingsSections()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        try
        {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var pack = new classic::PCL.PageSetupModpack();
            var slot = (ContentControl)pack.FindName("PackPolicySlot");
            ((classic::PCL.MyButton)pack.FindName("BtnViewPackPolicy")).PerformClick();
            var details = slot.Content;
            ((classic::PCL.MyButton)pack.FindName("BtnUnlockPack")).PerformClick();
            Native.Check(details is FrameworkElement && slot.Content is FrameworkElement && !ReferenceEquals(details, slot.Content),
                "The classic modpack settings buttons did not open the details and unlock confirmation panels.");
            slot.Content = null;
            var sidebar = new classic::PCL.PageSetupLeft();
            var items = (Panel)sidebar.FindName("PanItem");
            Native.Check(items.Children.OfType<TextBlock>().Select(label => label.Text).SequenceEqual(new[] { "游戏", "资源与存档", "启动器" }),
                "The classic settings sidebar lost its section headings.");
            var labels = items.Children.OfType<classic::PCL.MyListItem>().Select(item => item.Title).ToArray();
            Native.Check(labels.Contains("下载与资源") && labels.Contains("备份与还原") && labels.Contains("通用") && labels.Contains("实验功能"),
                "The classic settings sidebar lost a launcher settings section.");

            var oldPrefs = LauncherVisibility.Setup.ToDictionary(o => o.Key, o => classic::PCL.Settings.Get<bool>(o.Key));
            try {
                foreach (var item in LauncherVisibility.Setup)
                    classic::PCL.Settings.Entries[item.Key].ValueCache[""] = item.Key != "UiHiddenSetupJava";
                sidebar.RefreshSections();
                var remaining = items.Children.OfType<classic::PCL.MyListItem>().Where(item => item.Visibility == Visibility.Visible).ToList();
                Native.Check(items.Visibility == Visibility.Visible && remaining.Count == 1 && remaining[0].Title == "Java" &&
                    remaining[0].Checked && items.Children.OfType<TextBlock>().Count(t => t.Visibility == Visibility.Visible) == 1,
                    "Classic settings did not recover a visible Java-only sidebar.");
                Console.WriteLine("PASS classic visibility fallback and empty section headings.");
            } finally {
                foreach (var item in oldPrefs) classic::PCL.Settings.Entries[item.Key].ValueCache[""] = item.Value;
                sidebar.RefreshSections();
            }

            var downloads = (FrameworkElement)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupDownload);
            var backups = (FrameworkElement)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupBackup);
            var general = (FrameworkElement)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupSystem);
            var language = (classic::PCL.PageSetupLanguage)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupLanguage);
            Native.Check(labels.Contains("语言") && language.FindName("Picker") is ComboBox { Items.Count: 2 } &&
                language.FindName("Sample") is TextBlock { Text: PCL.LauncherLanguage.Sample }, "Classic language page is incomplete.");
            var experiments = (classic::PCL.PageSetupExperiments)sidebar.PageGet(classic::PCL.FormMain.PageSubType.SetupExperiments);
            Native.Check(experiments.FindName("FastPrepare") is classic::PCL.MyCheckBox fast &&
                classic::PCL.SettingService.GetKey(fast) == "LaunchFastPrepare" &&
                experiments.FindName("LaunchTiming") is classic::PCL.MyCheckBox timing &&
                classic::PCL.SettingService.GetKey(timing) == "LaunchTiming" &&
                experiments.FindName("RenderingBackend") is classic::PCL.MyComboBox mode &&
                classic::PCL.SettingService.GetKey(mode) == (PCLLF.Wpf.Glass.UiEffects.Available ? "UiEffectsBackend" : null) &&
                Shown(experiments, "CardRendering") == PCLLF.Wpf.Glass.UiEffects.Available,
                "Classic experimental options are missing or have incorrect binding keys.");
            Native.Check(new[] { downloads, backups, general, experiments }.Distinct().Count() == 4,
                "Classic navigation reused one visual element across its settings sections.");
            static bool Shown(FrameworkElement page, string name) =>
                page.FindName(name) is FrameworkElement { Visibility: Visibility.Visible };
            Native.Check(Shown(downloads, "CardDownloadSettings") && Shown(downloads, "CardCommunity") && !Shown(downloads, "CardBackupSettings") &&
                Shown(backups, "CardBackupSettings") && !Shown(backups, "CardDownloadSettings") &&
                Shown(general, "CardAccessibility") && Shown(general, "CardLauncherSettings") && !Shown(general, "CardCommunity"),
                "Classic route selection did not expose only its own settings cards.");
        }
        finally { application.Resources = originalResources; }
    }

    private static void CheckResourceSortMenus(FixtureEnvironment environment)
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var mods = new classic::PCL.PageInstanceMod();
            string folder = Directory.CreateDirectory(Path.Combine(environment.Root, "classic-lock", "mods")).FullName;
            string path = Path.Combine(folder, "example.jar");
            File.WriteAllText(path, "classic update lock fixture");
            var row = new classic::PCL.MyLocalModItem { Entry = new classic::PCL.LocalResourceFile(path) };
            Native.Call(mods.GetType(), "McModContent", mods, row, EventArgs.Empty);
            var lockAction = row.Buttons.Single(button => Equals(button.ToolTip, LauncherText.Get("锁定更新")));
            lockAction.PerformClick();
            Native.Check(row.Entry.UpdateLocked && Equals(lockAction.ToolTip, LauncherText.Get("解除更新锁定")),
                "Classic hover action did not lock the mod.");
            lockAction.PerformClick();
            Native.Check(!row.Entry.UpdateLocked, "Classic hover action did not unlock the mod.");
            var host = Native.Get(Native.Get(mods, "Native")!, "host")!;
            var other = Path.Combine(folder, "other.jar");
            File.WriteAllText(other, "second");
            var entries = new List<classic::PCL.LocalResourceFile> { row.Entry, new(other) };
            Native.Set(host, "Output", (Func<List<classic::PCL.LocalResourceFile>>)(() => entries));
            mods.ModItems[path] = row;
            mods.ModItems[other] = new classic::PCL.MyLocalModItem { Entry = entries[1] };
            mods.SelectedMods.AddRange([path, other]);
            mods.RefreshBars();
            Native.Call(mods.GetType(), "SetSelectedLock", mods, true);
            ((classic::PCL.MyRadioButton)mods.FindName("BtnFilterLocked")).Checked = true;
            Native.Check(entries.All(entry => entry.UpdateLocked) && (int)mods.Filter == 5 &&
                ((Grid)((Image)row.FindName("PathLogo")).Parent).Children.OfType<classicWpf::PCLCS.ResourceLockArtwork>().Single().Visibility == Visibility.Visible,
                "Classic batch lock, artwork or lock filter failed.");
            Native.Call(mods.GetType(), "SetSelectedLock", mods, false);
            Native.Check(entries.All(entry => !entry.UpdateLocked) && mods.SelectedMods.Count == 0,
                "Classic batch unlock left a stale selection.");
            var sidebar = new classic::PCL.PageInstanceLeft();
            var modEntry = (classic::PCL.MyListItem)sidebar.FindName("ItemMod");
            Native.Check(mods.FindName("BtnManageRefresh") is null &&
                modEntry.Buttons.Any(button => Equals(button.Tag, "3") && Equals(button.ToolTip, "刷新")),
                "Classic mod management must keep its sidebar refresh action without the duplicate toolbar button.");
            foreach (var (page, time) in new (FrameworkElement Page, string Time)[] {
                (new classic::PCL.PageInstanceResources(), "最后游玩"),
                (new classic::PCL.PageInstanceResources(classic::PCL.InstanceResourceKind.ResourcePacks), "添加时间"),
                (mods, "添加时间")
            }) {
                var button = (classic::PCL.MyIconTextButton)page.FindName("BtnSort");
                var items = button.ContextMenu?.Items.OfType<MenuItem>().ToArray() ?? [];
                Native.Check(items.Select(item => item.Header).SequenceEqual(new[] {
                    time + " · 最近在前", time + " · 最早在前", "文件名 · A → Z", "文件名 · Z → A"
                }), "The classic sort button must show both date and file-name directions.");
                items[3].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, items[3]));
                Native.Check(button.Text == "文件名 · Z→A", "Classic reverse file-name selection did not reach the page controller.");
                items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, items[1]));
                Native.Check(button.Text == time + " · 正序", "Classic time selection did not restore the page's correct sort.");
            }
        }
        finally { application.Resources = originalResources; }
    }

    private static void CheckFavoritesReentry(FixtureEnvironment environment)
    {
        var store = classic::PCL.ResourceFavorites.Store;
        string fixtureRoot = Native.Full(environment.Root) + Path.DirectorySeparatorChar;
        Native.Check(Native.Full((string)Native.Get(store, "path")!).StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase) &&
            Native.Full(ResourceNoteStore.LauncherWide.FilePath).StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase),
            "Refusing to open the classic favorites page outside the owned profile.");
        string fixtureId = "Classic" + Guid.NewGuid().ToString("N");
        var favorite = ResourceFavorite.FromMetadata(new JObject {
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = fixtureId,
            ["RawName"] = "Classic return fixture", ["LastUpdate"] = DateTime.UnixEpoch, ["DownloadCount"] = 0, ["Tags"] = new JArray()
        }, DateTime.UtcNow);
        Native.Check(store.TryToggle(favorite, out bool added, out _) && added, "Could not seed a favorite in the owned profile.");
        var mapMetadata = favorite.ProjectJson;
        mapMetadata["Types"] = (int)ResourceTypes.Map;
        mapMetadata["Id"] = fixtureId + "Map";
        var map = ResourceFavorite.FromMetadata(mapMetadata, DateTime.UtcNow);
        Native.Check(store.TryToggle(map, out added, out _) && added, "Could not seed a second favorite category in the owned profile.");

        var application = Application.Current;
        var resources = application.Resources;
        var priorProfile = ClassicMotion.Profile;
        bool suppressed = ClassicMotion.Suppressed;
        var groups = ClassicAnimation.AniGroups;
        var lastTick = Native.Field(typeof(ClassicAnimation), "AniLastTick");
        object? previousTick = lastTick.GetValue(null);
        var animationSetting = classic::PCL.Settings.Entries["SystemDebugAnim"].ValueCache;
        bool hadAnimationSetting = animationSetting.TryGetValue("", out object? previousAnimationSetting);
        try {
            Native.Check(!ClassicAnimation.AniRunning, "The classic favorites fixture cannot drive a live animation thread.");
            application.Resources = new classic::PCL.ClassicApplicationResources();
            ClassicAnimation.AniGroups = new();
            bool animate = WindowsAllowsMotion;
            ClassicMotion.SetProfile(animate ? VisualProfile.Quality : VisualProfile.Performance);
            animationSetting[""] = 9;
            var page = new classic::PCL.PageFavorites();
            var list = (classic::PCL.PageResource)page.FindName("Content");
            var panel = (FrameworkElement)page.Child;
            var results = (FrameworkElement)list.FindName("CardProjects");
            var pager = (FrameworkElement)list.FindName("CardPages");
            var favorites = (Panel)list.FindName("PanProjects");
            var bar = list.FavoriteSelectionBar;
            list.ChooseFavoriteCategory(ResourceTypes.Mod);

            void FinishAnimation(string name) {
                for (int frame = 0; frame < 32 && ClassicAnimation.AniIsRun(name); frame++) {
                    lastTick.SetValue(null, classic::PCL.ModBase.GetTimeMs());
                    ClassicAnimation.AniTimer(50);
                }
                Native.Check(!ClassicAnimation.AniIsRun(name), "The classic favorites transition did not finish.");
            }
            void FinishPageAnimation() => FinishAnimation("PageRight PageChange " + page.PageUuid);

            page.PageOnEnter();
            FinishPageAnimation();
            Native.Check(favorites.Children.Count > 0 && bar.Visibility == Visibility.Collapsed,
                "The fixture did not start with a populated favorites page and no selection.");
            var firstRow = favorites.Children[0];
            foreach (bool selected in new[] { true, false }) {
                Native.Call(typeof(classic::PCL.PageResource), "ToggleFavorite", list, favorite.Identity, selected);
                page.PageOnExit();
                FinishPageAnimation();
                if (animate)
                    Native.Check(results.Opacity < .01 && pager.Opacity < .01,
                        "Leaving the classic favorites page did not fade out its results and pager.");
                else
                    Native.Check(panel.Visibility == Visibility.Collapsed && results.Opacity > .99 && pager.Opacity > .99,
                        "Reduced-motion favorites exit did not collapse the page without fading its cards.");

                // The loader completion is posted to the dispatcher. Enter first, while refresh is pending.
                page.Refresh();
                page.PageOnEnter();
                var controls = page.GetAllAnimControls(panel).ToArray();
                Native.Check(controls.Contains(results) && controls.Contains(pager) && !controls.Contains(bar),
                    "The refresh hid classic favorites from the enter animation or included the floating card in it.");
                FinishPageAnimation();
                VisualAssetChecks.Pump(() => !(bool)Native.Get(page, "reading")!, "Classic favorites refresh while detached");
                Native.Check(!(bool)Native.Get(list, "FavoriteLoading")! && results.Opacity > .99 && pager.Opacity > .99 && favorites.Children.Count > 0 &&
                    list.FindName("PanContent") is FrameworkElement { Visibility: Visibility.Visible } &&
                    bar.Visibility == (selected ? Visibility.Visible : Visibility.Collapsed),
                    "Returning to classic favorites left the results hidden or changed the selection.");
                list.FavoritesChanged();
                Native.Check(ReferenceEquals(firstRow, favorites.Children[0]), "Returning to unchanged favorites rebuilt its rows.");
            }
            Console.WriteLine("PASS classic favorites reentry: refresh during real page transitions, with and without a floating selection card.");

            var content = (FrameworkElement)list.FindName("PanContent");
            var loading = (FrameworkElement)list.FindName("PanLoad");
            var loader = (classic::PCL.MyLoading)list.FindName("Load");
            var checks = (System.Collections.IDictionary)Native.Get(list, "favoriteChecks")!;
            string categoryAnimation = (string)Native.Get(list, "favoriteCategoryAnimation")!;
            list.AnimateFavoriteCategory(ResourceTypes.ModPack);
            list.AnimateFavoriteCategory(ResourceTypes.Map);
            Native.Check(!content.IsHitTestVisible && ClassicAnimation.AniIsRun(categoryAnimation),
                "Switching favorite categories did not start the local transition.");
            FinishAnimation(categoryAnimation);
            Native.Check(loading.Visibility == Visibility.Visible && content.Visibility == Visibility.Collapsed &&
                loader.State.LoadingState == classic::PCL.MyLoading.MyLoadingState.Run,
                "The favorite category transition skipped its loading card before replacing rows.");
            VisualAssetChecks.Pump(() => loading.Visibility == Visibility.Collapsed, "Classic favorites category render");
            FinishAnimation(categoryAnimation + " Enter");
            Native.Check(content.Visibility == Visibility.Visible && content.Opacity > .99 && content.IsHitTestVisible &&
                checks.Contains(map.Identity) && !checks.Contains(favorite.Identity),
                "Rapid favorite category switches did not show the final category's rows.");

            list.AnimateFavoriteCategory(ResourceTypes.Mod);
            FinishAnimation(categoryAnimation);
            Native.Check(loading.Visibility == Visibility.Visible, "The pending favorite category did not reach its loading phase.");
            page.PageOnExit();
            Native.Check(loading.Visibility == Visibility.Collapsed && !ClassicAnimation.AniIsRun(categoryAnimation + " Enter"),
                "Leaving favorites did not settle its pending category transition.");
            FinishPageAnimation();
            page.PageOnEnter();
            FinishPageAnimation();
            VisualAssetChecks.Pump(() => checks.Contains(favorite.Identity), "Classic favorites category after reentry");
            Native.Check(content.Visibility == Visibility.Visible && content.Opacity > .99 && content.IsHitTestVisible &&
                results.Opacity > .99 && !checks.Contains(map.Identity),
                "Returning during a favorite category switch left the page hidden or restored stale rows.");
            Console.WriteLine("PASS classic favorites category transition: loading card, rapid switches, and return with a pending render.");
        }
        finally {
            ClassicMotion.SetProfile(priorProfile);
            ClassicMotion.Suppressed = suppressed;
            ClassicAnimation.AniGroups = groups;
            lastTick.SetValue(null, previousTick);
            if (hadAnimationSetting) animationSetting[""] = previousAnimationSetting!; else animationSetting.TryRemove("", out _);
            application.Resources = resources;
            Native.Check(store.TryRemove([favorite.Identity, map.Identity], out int removed, out _) && removed == 2,
                "Removing the classic reentry fixture favorite failed.");
        }
    }

    private static void CheckRetiredHomepagePreset(Assembly classic)
    {
        foreach (var type in new[] { typeof(PCL.LauncherHomepage), classic.GetType("PCL.LauncherHomepage", throwOnError: true)! }) {
            var current = Native.Call(type, "Preset", null, 0);
            Native.Check(Equals(Native.Call(type, "Preset", null, 1), current), "A saved Echo Cave selection must resolve to the default homepage preset.");
            var news = ((string? Content, string? Url))Native.Call(type, "Preset", null, 2)!;
            Native.Check(news.Url == "https://mcnews.meloong.com", "Retiring the Echo Cave must preserve other saved homepage preset IDs.");
        }
    }

    private static void CheckContentShellRouting()
    {
        var resources = new System.Resources.ResourceManager("PCL.Resources", typeof(classic::PCL.MyBitmap).Assembly);
        foreach (string key in new[] { "Custom", "ForgeInstaller", "Help", "libwebp64", "Transformer" }) {
            Native.Check(resources.GetObject(key) is byte[] bytes && bytes.Length > 0 &&
                classic::PCL.My.Resources.Resources.ResourceManager.GetObject(key) is byte[] local && bytes.SequenceEqual(local),
                "A standalone classic frontend lacks its own payload: " + key);
        }
        // Workers can prepare either shell's markup independently. Command owners are fixed when the page
        // is created, even while another window is active. Neither loader may dispatch via the other assembly.
        const string markup = """
            <local:MyIconTextButton Text="News" EventType="打开网页" EventData="https://example.invalid/news" />
            <local:MyTextBox HintText="输入内容" />
            <Image Source="https://example.invalid/picture.webp" />
            """;
        var prepared = Task.Run(() => (
            Modern: PCL.LauncherMarkup.PrepareFragment(markup),
            Classic: classic::PCL.LauncherMarkup.PrepareFragment(markup)))
            .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var modern = (StackPanel)PCL.LauncherMarkup.LoadFragment(prepared.Modern);
        var classicView = (StackPanel)classic::PCL.LauncherMarkup.LoadFragment(prepared.Classic);
        Native.Check(modern.Children[0] is PCL.LauncherMarkupIconTextButton { EventType: PCL.CustomEvent.EventType.打开网页 } &&
            classicView.Children[0] is classic::PCL.LauncherMarkupIconTextButton { EventType: classic::PCL.CustomEvent.EventType.打开网页 } &&
            PCL.CustomEventService.GetEventData(modern.Children[0]) == "https://example.invalid/news" &&
            classic::PCL.CustomEventService.GetEventData(classicView.Children[0]) == "https://example.invalid/news",
            "A page did not use its own assembly's attached commands.");
        Native.Check(classicView.Children[1] is classic::PCL.LauncherMarkupTextBox { HintText: "输入内容" } &&
            classicView.Children[2] is classic::PCL.LauncherMarkupImage { Source: "https://example.invalid/picture.webp" } &&
            ((Image)classicView.Children[2]).Source is null, "Classic used another frontend's controls or loaded a native URI.");
        Native.Check(classic::PCL.LauncherMarkupImage.EmbeddedImageAddress("pack://application:,,,/images/Icons/NoIcon.png") ==
            classic::PCL.ModBase.PathImage + "Icons/NoIcon.png" &&
            classic::PCL.LauncherMarkupImage.EmbeddedImageAddress(classic::PCL.ModBase.PathImage + "%2e%2e/other.png") is null,
            "Classic image resolution escaped the owning resource assembly.");
        Native.Check(classic::PCL.LauncherContentActions.Allows(classic::PCL.CustomEvent.EventType.打开网页, "https://example.invalid/") &&
            !classic::PCL.LauncherContentActions.Allows(classic::PCL.CustomEvent.EventType.打开文件, "notes.txt") &&
            !classic::PCL.LauncherContentActions.Allows(classic::PCL.CustomEvent.EventType.打开帮助, "../topic.json"),
            "Classic commands do not enforce the same content restrictions.");
        foreach (string invalid in new[] {
            "<UserControl />", """<Button Click="Run" />""",
            """<local:MyButton EventData="{Binding Path=Password,ElementName=other}" />""",
            """<Border><Border.Background><ImageBrush ImageSource="local.png" /></Border.Background></Border>"""
        }) {
            try {
                classic::PCL.LauncherMarkup.PrepareFragment(invalid);
                throw new InvalidOperationException("Classic accepted unsupported markup.");
            } catch (InvalidDataException) { }
        }
    }

    private sealed record RecentInstance(string VersionPath, string GameFolder);

    private static void CheckRecentWorldSelection(string root)
    {
        var sharedFolder = Path.Combine(root, "classic-worlds");
        var other = new RecentInstance(Path.Combine(sharedFolder, "versions", "other"), sharedFolder);
        var current = new RecentInstance(Path.Combine(sharedFolder, "versions", "current"), sharedFolder);
        var empty = new RecentInstance(Path.Combine(sharedFolder, "versions", "empty"), sharedFolder);
        RecentInstance? selected = current, launched = null;
        string? launchedWorld = null;
        PCLCS.RecentWorldData World(RecentInstance instance, string name) => new() {
            VersionPath = instance.VersionPath, GameFolder = instance.GameFolder, Identifier = name, Name = name, PlayedUtc = DateTime.UtcNow
        };
        var currentWorld = World(current, "current-world");
        var history = new List<PCLCS.RecentWorldData> {
            World(other, "newest-world"), World(current with { GameFolder = Path.Combine(root, "old-folder") }, "old-folder-world"), currentWorld
        };
        var title = new TextBlock();
        var item = new StackPanel { Children = { title } };
        var card = new Border { Child = item, Visibility = Visibility.Collapsed };
        var window = new Window { Content = card, ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        var reads = new Queue<Action>();
        var view = new classicWpf::PCLCS.RecentWorldPageView {
            Root = window, Card = card, Item = item, Transform = new TranslateTransform(),
            PageId = () => "classic-recent-fixture", SetTitle = name => title.Text = name, SetInfo = _ => { }
        };
        var host = new classicWpf::PCLCS.RecentWorldPageHost<RecentInstance, PCLCS.RecentWorldData> {
            SelectedInstance = () => selected, VersionPath = instance => instance.VersionPath, GameFolder = instance => instance.GameFolder,
            SamePath = MeloongCore.PathUtils.IsSame,
            RecoverExitedSessions = () => { }, DiscoverExistingWorlds = _ => { }, HasRunningSessions = () => false,
            Recent = () => history, WorldPath = (folder, name) => Path.Combine(folder!, "saves", name!), LoadImage = (_, _) => null,
            Background = (read, _) => reads.Enqueue(read), Dispatch = publish => publish(),
            HasRunningGame = () => false, LaunchLoading = () => false, AnimationEnabled = () => false, Enabled = () => true,
            ApplyDependencyOptionsState = (_, _, _) => { }, Warn = (error, message) => throw new InvalidOperationException(message, error),
            StartWorld = (instance, name) => { launched = instance; launchedWorld = name; return false; }
        };
        var controller = new classicWpf::PCLCS.RecentWorldPageController<RecentInstance, PCLCS.RecentWorldData, int>(view, host,
            new() { Stop = _ => { }, IsRunning = _ => false });
        item.MouseLeftButtonUp += controller.RecentWorldClick;
        Action QueueRefresh()
        {
            controller.RefreshRecentWorlds();
            return reads.Dequeue();
        }
        void Click() => item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
            RoutedEvent = UIElement.MouseLeftButtonUpEvent
        });
        try {
            window.Show();
            QueueRefresh().Invoke();
            Native.Check(card.Visibility == Visibility.Visible && ReferenceEquals(item.Tag, currentWorld) && title.Text == currentWorld.Name,
                "Classic Continue Playing selected a newer record from another instance or game folder.");
            Click();
            Native.Check(ReferenceEquals(launched, current) && launchedWorld == currentWorld.Identifier,
                "Classic Continue Playing did not launch the displayed world using the selected instance.");

            launched = null;
            selected = other;
            Click();
            Native.Check(launched is null, "A stale Continue Playing row launched a different instance.");
            Action oldRead = QueueRefresh();
            Native.Check(item.Tag is null && card.Visibility == Visibility.Collapsed,
                "Changing the selected instance left its previous Continue Playing row visible while reading.");
            selected = current;
            QueueRefresh().Invoke();
            oldRead();
            Native.Check(ReferenceEquals(item.Tag, currentWorld), "A late read replaced the selected instance's Continue Playing row.");
            selected = empty;
            QueueRefresh().Invoke();
            Native.Check(item.Tag is null && card.Visibility == Visibility.Collapsed,
                "An instance without history fell back to another instance's world.");
        } finally {
            controller.ReleaseRecentWorlds();
            window.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckHomepageTheme()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        var classicResources = new ResourceDictionary {
            Source = new Uri("/PCLLF.Classic;component/ApplicationResources.xaml", UriKind.Relative)
        };
        application.Resources = classicResources;
        Window? window = null;
        try {
            const string news = """
                <local:MyCard Title="最新预发布版" CanSwap="True" IsSwaped="False">
                    <TextBlock Text="新闻正文" Height="110" Margin="15,40,15,10" Foreground="{StaticResource ColorBrush1}" />
                </local:MyCard>
                """;
            var darkFill = Color.FromRgb(37, 41, 50);
            var darkText = Color.FromRgb(220, 226, 235);
            ApplyPalette(darkFill, darkText);

            var cached = (StackPanel)classic::PCL.LauncherMarkup.ParseFragment(news);
            var downloaded = (StackPanel)classic::PCL.LauncherMarkup.LoadFragment(classic::PCL.LauncherMarkup.PrepareFragment(news));
            window = new Window { Content = new StackPanel { Children = { cached, downloaded } },
                Width = 360, Height = 370, Left = -30000, Top = -30000, WindowStyle = WindowStyle.None,
                ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            CheckCards(darkFill, darkText);

            var lightFill = Colors.White;
            var lightText = Color.FromRgb(52, 61, 74);
            ApplyPalette(lightFill, lightText);
            CheckCards(lightFill, lightText);
            ApplyPalette(darkFill, darkText);
            CheckCards(darkFill, darkText);

            // During a handoff the other window can still own the application palette.
            window.Resources["ColorBrushCard"] = new SolidColorBrush(lightFill);
            window.Resources["ColorBrush1"] = new SolidColorBrush(lightText);
            classic::PCL.ModTheme.NotifyThemeChanged();
            CheckCards(lightFill, lightText);

            void CheckCards(Color fill, Color text)
            {
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                foreach (var view in new[] { cached, downloaded }) {
                    var card = (classic::PCL.LauncherMarkupCard)view.Children[0];
                    var surface = (classicWpf::PCLLF.Wpf.Glass.GlassSurface)card.Content;
                    var bitmap = new RenderTargetBitmap(230, 110, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(surface);
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(220, 85, 1, 1), pixel, 4, 0);
                    var drawnFill = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
                    var expectedFill = SystemParameters.HighContrast ? SystemColors.WindowColor : fill;
                    Native.Check(drawnFill == expectedFill, $"Classic homepage rendered {drawnFill} instead of {expectedFill}.");
                    Native.Check(((TextBlock)card.Children[0]).Foreground is SolidColorBrush body && body.Color == text &&
                        card.TryFindResource("GlassPresentationText") is SolidColorBrush heading && heading.Color == text,
                        "Classic homepage body text and card headings must follow the same palette.");
                }
            }
        }
        finally {
            window?.Close();
            VisualAssetChecks.Drain();
            application.Resources = originalResources;
        }

        void ApplyPalette(Color fill, Color text)
        {
            classicResources["ColorBrushCard"] = new SolidColorBrush(fill);
            classicResources["ColorBrush1"] = new SolidColorBrush(text);
            classic::PCL.ModTheme.NotifyThemeChanged();
        }
    }

    /// <summary>Classic list rows can show an in-memory image (a skin head, a vendor mark) and switch back to a glyph.</summary>
    private static void CheckListLogos()
    {
        // Arrange
        var row = new classic::PCL.MyListItem { Title = "测试行", Height = 42 };
        var head = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);

        // Act
        row.LogoImage = head;
        bool showsImage = row.PathLogo is System.Windows.Controls.Canvas { Background: System.Windows.Media.ImageBrush brush } && ReferenceEquals(brush.ImageSource, head);
        row.Logo = "M0,0 H10 V10 Z";

        // Assert
        Native.Check(showsImage, "An image logo must be drawn in the list row's logo column.");
        Native.Check(row.LogoImage is null && row.PathLogo is System.Windows.Shapes.Path,
            "Setting a glyph logo must replace an image logo.");
    }

    /// <summary>Offline names follow the original rules: empty or over 16 characters is refused, other characters only warn.</summary>
    private static void CheckAccountRules()
    {
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError("  ") is not null, "An empty offline name must be refused.");
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError(new string('a', 17)) is not null, "An offline name over 16 characters must be refused.");
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError("Steve_01") is null &&
            classic::PCL.ClassicAccountOps.OfflineNameWarning("Steve_01") is null, "A plain offline name must be accepted without a warning.");
        Native.Check(classic::PCL.ClassicAccountOps.OfflineNameError("玩家") is null &&
            classic::PCL.ClassicAccountOps.OfflineNameWarning("玩家") is not null, "A non-ASCII offline name must be accepted with the 1.18 warning.");
    }

    private static void CheckExternalLoginDrop()
    {
        const string prefix = "authlib-injector:yggdrasil-server:";
        const string server = "https://classic-skin.invalid/api/yggdrasil";
        const string identify = "classic-drag-test";
        const string saved = """
            [{"Server":"https://classic-skin.invalid/api/yggdrasil/","Name":"Fixture Skin Site","Accounts":[{"Username":"fixture-user","Password":"fixture-password"}]}]
            """;
        var app = Application.Current;
        var resources = app.Resources;
        var backend = Native.Field(typeof(classic::PCL.Settings), "Backend").GetValue(null)!;
        var settingsHost = (PCLCS.LegacySettingsHost<classic::PCL.ModMinecraft.McInstance>)Native.Get(backend, "host")!;
        var oldPorts = (settingsHost.Identify, settingsHost.ReadRegistry, settingsHost.WriteRegistry, settingsHost.OpenRegistry, settingsHost.WriteIni);
        var cache = classic::PCL.Settings.Entries["LfSkinSites"].ValueCache;
        string encrypted = PCLCS.LegacySettingsCrypto.Encrypt(saved, "PCL" + identify);
        int writes = 0, reads = 0;
        var pageType = typeof(classic::PCL.ClassicAccountsPage);
        var formType = pageType.GetNestedType("ExternalView", BindingFlags.NonPublic)!;
        var page = RuntimeHelpers.GetUninitializedObject(pageType);
        object? form = null;
        string? hint = null;
        var target = new Grid();
        var host = new ClassicWindowing.LegacyMainWindowHost<classic::PCL.FormMain.PageStackData, classic::PCL.ModMinecraft.McInstance, classic::PCL.ModAnimation.AniData> {
            Ui = _ => { },
            UsesGlobalAccounts = true,
            OpenExternalLogin = address => form = Activator.CreateInstance(formType, Native.Flags, null, [page, address], null),
            Hint = (text, _) => hint = text,
            WriteInstanceSetting = (_, _, _) => writes++
        };
        var controller = new ClassicWindowing.LegacyMainWindowController<classic::PCL.FormMain.PageStackData, classic::PCL.ModMinecraft.McInstance, classic::PCL.ModAnimation.AniData>(new(), host);
        bool hadCache = cache.TryRemove("", out object? oldCache);
        try {
            app.Resources = new classic::PCL.ClassicApplicationResources();
            settingsHost.Identify = () => identify;
            settingsHost.ReadRegistry = (_, key, fallback) => {
                if (key != "LfSkinSites") return fallback;
                reads++;
                return encrypted;
            };
            settingsHost.WriteRegistry = (_, _, _) => writes++;
            settingsHost.OpenRegistry = (_, _, _) => { writes++; return null; };
            settingsHost.WriteIni = (_, _, _) => writes++;

            var invalid = Drop(prefix + Uri.EscapeDataString("http://classic-skin.invalid/api/yggdrasil"));
            Native.Check(invalid.Handled && form is null && reads == 0 && hint?.Contains("HTTPS", StringComparison.Ordinal) == true,
                "The classic drop accepted an insecure external verification address.");
            var accepted = Drop(prefix + Uri.EscapeDataString(server));
            Native.Check(accepted.Handled && accepted.Effects == DragDropEffects.Copy && form is not null && reads == 1,
                "A browser Unicode Yggdrasil card did not reach the classic external login form.");
            string Field(string name) => ((classic::PCL.MyTextBox)Native.Get(form!, name)!).Text;
            Native.Check(Field("_server") == server && Field("_siteName") == "Fixture Skin Site" && Field("_user") == "" &&
                ((PasswordBox)Native.Get(form!, "_password")!).Password == "" && writes == 0,
                "The classic external login form did not prefill the server safely without reusing credentials or writing settings.");
            Console.WriteLine("PASS classic Yggdrasil card: native drop, existing site name, fresh credentials and no settings writes.");
        }
        finally {
            (settingsHost.Identify, settingsHost.ReadRegistry, settingsHost.WriteRegistry, settingsHost.OpenRegistry, settingsHost.WriteIni) = oldPorts;
            if (hadCache) cache[""] = oldCache!;
            else cache.TryRemove("", out _);
            app.Resources = resources;
        }

        DragEventArgs Drop(string text)
        {
            var data = new DataObject(DataFormats.UnicodeText, text, autoConvert: false);
            var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), Native.Flags, null,
                [data, DragDropKeyStates.None, DragDropEffects.Copy, target, new Point()], null)!;
            args.RoutedEvent = DragDrop.PreviewDropEvent;
            controller.PreviewDrop(target, args);
            return args;
        }
    }

    /// <summary>The classic Java rows reuse the workbench distribution marks and labels.</summary>
    private static void CheckJavaVendors()
    {
        var (name, logo) = classic::PCL.GlassPresentationSession.ClassicJavaVendor("temurin");
        Native.Check(name == "Eclipse Temurin" && logo is not null, "A known distribution must resolve to its name and colour mark.");
        Native.Check(classic::PCL.GlassPresentationSession.ClassicJavaVendor("some-unknown-build").Logo is null,
            "An unknown distribution must fall back to the classic Java glyph (no mark).");
        Native.Check(classic::PCL.GlassPresentationSession.ClassicJavaMajor(new Version(1, 8, 0)) == 8 &&
            classic::PCL.GlassPresentationSession.ClassicJavaMajor(new Version(21, 0, 5)) == 21, "Java majors must read both version schemes.");
    }

    /// <summary>Classic controls are keyboard tab stops with a focus ring and expose UI Automation patterns.</summary>
    private static void CheckControlAccess()
    {
        // Arrange
        var button = new classic::PCL.MyButton { Text = "测试按钮" };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var check = new classic::PCL.MyCheckBox { Text = "测试选项" };
        var radio = new classic::PCL.MyRadioBox { Text = "测试单选" };

        // Act
        AutomationPeer buttonPeer = UIElementAutomationPeer.CreatePeerForElement(button);
        ((IInvokeProvider)buttonPeer.GetPattern(PatternInterface.Invoke)).Invoke();
        var toggle = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(check).GetPattern(PatternInterface.Toggle);
        toggle.Toggle();
        var select = (ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(radio).GetPattern(PatternInterface.SelectionItem);
        select.Select();

        // Assert
        Native.Check(buttonPeer.GetAutomationControlType() == AutomationControlType.Button && buttonPeer.GetName() == "测试按钮",
            "A classic button must expose its text to UI Automation as a button.");
        Native.Check(clicks == 1, "Invoking a classic button through UI Automation must run its click once.");
        Native.Check(check.Checked && toggle.ToggleState == ToggleState.On, "Toggling a classic check box through UI Automation must check it.");
        Native.Check(radio.Checked && select.IsSelected, "Selecting a classic radio box through UI Automation must check it.");
        foreach (FrameworkElement control in new FrameworkElement[] { button, check, radio })
            Native.Check(control.Focusable && KeyboardNavigation.GetIsTabStop(control) && control.FocusVisualStyle is not null,
                $"{control.GetType().Name} must be a keyboard tab stop with a focus ring.");
        Native.Check(button.PanFore.CornerRadius.TopLeft == classicPresentation::PCLLF.Presentation.Controls.ClassicTheme.ControlRadius,
            "The refreshed classic button must use the shared control corner radius.");
    }

    private static void CheckResource(string assembly, string page)
    {
        using var baml = Application.GetResourceStream(new Uri($"/{assembly};component/{page}.xaml", UriKind.Relative))?.Stream;
        Native.Check(baml is { Length: > 0 }, $"Classic WPF component is missing: {assembly}/{page}");
    }
}
