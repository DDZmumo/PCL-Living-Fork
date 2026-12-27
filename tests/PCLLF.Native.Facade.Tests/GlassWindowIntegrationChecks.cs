// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Collections;
using System.ComponentModel;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using VisualProfile = PCLCS.VisualProfile;
using VisualProfiles = PCLCS.VisualProfiles;
using PCLLF.Presentation.Controls;
using PCLLF.Presentation.Windowing;
using PCLLF.Wpf.Glass;
using Application = System.Windows.Application;
using MainHost = PCLLF.Presentation.Windowing.LegacyMainWindowHost<PCL.FormMain.PageStackData, PCL.ModMinecraft.McInstance, PCL.ModAnimation.AniData>;

namespace PCLLF.Native.Facade.Tests;

// Genuine FormMain constructor, BAML and GlassShellIntegration. Only pre-existing platform ports
// and explicit presentation inputs are fixture-owned; original startup/termination never run.
internal static partial class GlassWindowIntegrationChecks {
    internal static void Run(FixtureEnvironment environment, bool logOnly = false, bool onboardingOnly = false, bool sidebarRefreshOnly = false,
        Action<FormMain, GlassLauncherView, string, Action<int>>? instanceCheck = null) {
        VisualAssetChecks.VerifyChild(environment);
        string? modalProbe = Environment.GetEnvironmentVariable("PCLLF_MODAL_PROBE");
        if (modalProbe is "immediate" or "deferred")
            AppContext.SetSwitch("PCLLF.Rendering.ImmediateReport", modalProbe == "immediate");
        using var scope = new VisualAssetChecks.Scope(environment, instanceCheck?.Method.DeclaringType?.Name ?? "glass-window");
        if (instanceCheck == null && Environment.GetEnvironmentVariable("PCLLF_VIDEO_OPENING") is { Length: > 0 } opening) {
            CheckFirstFrameRecovery(opening);
            environment.AssertNoForbiddenIo();
            return;
        }
        var small = ((Size MinSize, double RailAllowance))Native.Static("PCL.GlassShellIntegration", "FitWorkArea",
            new Size(980, 620), new Size(911, 486))!;
        var wide = ((Size MinSize, double RailAllowance))Native.Static("PCL.GlassShellIntegration", "FitWorkArea",
            new Size(980, 620), new Size(1920, 1040))!;
        Native.Check(small.RailAllowance == 0 && small.MinSize.Width <= 911 && small.MinSize.Height <= 486 &&
            wide.RailAllowance > 0 && wide.MinSize.Height == 620 && wide.MinSize.Width == 980 + wide.RailAllowance,
            "Compact monitor bounds cannot contain the window or the normal monitor lost its rail allowance.");
        string? linksPreview = Environment.GetEnvironmentVariable("PCLLF_LINKS_PREVIEW");
        bool captureLinks = !string.IsNullOrWhiteSpace(linksPreview);
        string? morePreview = captureLinks ? linksPreview : Environment.GetEnvironmentVariable("PCLLF_ABOUT_PREVIEW");
        string? neuro = instanceCheck == null ? Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") : null;
        bool scenePreview = neuro is "1" or "2";
        bool captureMore = instanceCheck == null && !scenePreview && !string.IsNullOrWhiteSpace(morePreview);
        bool interactive = neuro == "1" || instanceCheck == null && !scenePreview && !captureMore && Environment.GetEnvironmentVariable("PCLLF_GLASS_INTERACTIVE") == "1";
        object? previousMain = Native.State(typeof(ModMain), "FrmMain").GetValue(null);
        FormMain? window = null;
        MainHost? windowPorts = null;
        WindowResizer? previewResizer = null;
        var resizeWorkers = new List<Thread>();
        var resizeFailures = new List<Exception>();
        int initialBackdropWindows = CountDesktopBackdropWindows();
        var unexpectedPorts = new List<string>();
        Native.Cache("UiGlassWallpaperPath", "");
        string wallpaper = Path.Combine(scope.Root, "preview-wallpaper.png");
        if (scenePreview) {
            Native.Cache("UiBackgroundOpacity", 1000);
            Native.Cache("UiBackgroundBlur", 0);
            Native.Cache("UiPanelOpacity", 750);
            Native.Cache(VisualProfiles.Key, (int)VisualProfile.Balanced);
        } else {
            WriteWallpaper(wallpaper);
        }
        if (!scenePreview && instanceCheck == null) {
            string legacyPictures = Path.Combine(AppContext.BaseDirectory, "PCL", "Pictures");
            Directory.CreateDirectory(legacyPictures);
            File.Copy(wallpaper, Path.Combine(legacyPictures, "legacy-wallpaper.png"));
        }
        int previewPage = 0;
        bool previewDependencies = true, previewAutoFill = true;
        bool previewMotion = interactive || scenePreview;
        bool previewDarkText = true;
        string activeLanguage = PCLCS.LauncherText.Active, selectedLanguage = PCLCS.LauncherText.Selected;
        try {
            if (captureMore)
                PCLCS.LauncherText.Initialize(Environment.GetEnvironmentVariable(captureLinks
                    ? "PCLLF_LINKS_PREVIEW_LANGUAGE" : "PCLLF_ABOUT_PREVIEW_LANGUAGE"));
            Action<MainHost> configure = host => {
                windowPorts = host;
                void Unexpected(string port) { unexpectedPorts.Add(port); throw new InvalidOperationException("Glass fixture attempted a forbidden startup/platform port: " + port); }
                long tick = 0;
                host.Clock = () => Environment.TickCount64;
                host.StartTick = () => tick; host.WriteStartTick = value => tick = value;
                host.ReadInteger = key => key == "SystemLastVersionReg" ? ModBase.VersionCode : Settings.Get<int>(key);
                host.HasSaved = _ => true; host.ThemeRefresh = _ => { };
                host.IsAdmin = () => false; host.IsDebug = () => false;
                host.PackEnabled = () => false; host.ApplyPackVisibility = _ => { };
                host.StartFolderLoader = () => { };
                host.Hint = (_, _) => { }; host.HasBlockingFileOperation = () => true;
                host.ForceExit = () => Unexpected("ForceExit");
                host.WriteSetting = (key, _) => Unexpected("WriteSetting:" + key);
                host.NewThread = (_, name, _) => Unexpected("NewThread:" + name);
                host.StartAnimationLoop = () => Unexpected("StartAnimationLoop");
                host.StartMainTimer = () => Unexpected("StartMainTimer");
                host.JavaInitialize = () => Unexpected("JavaInitialize");
                host.StartClientList = () => Unexpected("StartClientList");
                host.CheckUpdates = _ => Unexpected("CheckUpdates");
                host.ClearTaskTemp = () => Unexpected("ClearTaskTemp");
                host.Ui = work => work(); host.UiWait = work => work(); host.UiPosted = (work, _) => work();
                // Use the production single-SetWindowPos path and its drag lifecycle for
                // the interactive scene; the other fixture exercises the legacy worker too.
                host.CreateResizer = scenePreview ? target => new MyResizer(target) : target => new WindowResizer(target,
                    value => value * ((PresentationSource.FromVisual(target) as HwndSource)?.CompositionTarget?.TransformFromDevice.M11 ?? 1),
                    (work, name) => {
                        int gesture = resizeWorkers.Count + 1;
                        if (interactive) Console.WriteLine("PREVIEW RESIZE worker-start #" + gesture + "; WPF-left=" + Mouse.LeftButton + "; native-left-down=" + ((GetAsyncKeyState(1) & 0x8000) != 0));
                        var thread = new Thread(() => {
                            try { work(); }
                            catch (Exception error) { lock (resizeFailures) resizeFailures.Add(error); }
                            finally { if (interactive) Console.WriteLine("PREVIEW RESIZE worker-end #" + gesture); }
                        }) { IsBackground = true, Name = "Native facade " + name };
                        resizeWorkers.Add(thread); thread.Start();
                    });
                host.LaunchButton = () => { }; host.CancelLaunch = () => { };
                host.IsLaunching = () => false; host.IsInstallSelection = () => false;
                host.CanRefresh = _ => false;
                host.Animations.Code = (work, _, _) => { work(); return default; };
                host.Animations.Start = (_, _, _) => { }; host.Animations.Stop = _ => { };
                host.Animations.Opacity = (_, _, _, _, _, _) => default;
                host.Animations.X = (_, _, _, _, _, _) => default;
                host.Animations.Width = (_, _, _, _, _, _) => default;
                host.Animations.Double = (_, _, _, _, _, _) => default;
            };
            ConstructorInfo constructor = typeof(FormMain).GetConstructor(Native.Flags, null, [typeof(Action<MainHost>)], null)
                ?? throw new MissingMethodException("Actual FormMain guarded constructor is unavailable.");
            window = (FormMain)constructor.Invoke([configure]);
            Native.Check(window.Title == ModBase.LauncherDisplayName, "The product window does not expose its launcher display name.");
            window.Loaded -= (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), window, Native.Method(typeof(FormMain), "FormMain_Loaded"));
            window.Closing -= (CancelEventHandler)Delegate.CreateDelegate(typeof(CancelEventHandler), window, Native.Method(typeof(FormMain), "FormMain_Closing"));
            var state = new Func<GlassLauncherViewState>(() => new GlassLauncherViewState {
                IsHome = previewPage == 0, SelectedNavigationId = previewPage,
                PageTitle = previewPage == 0 ? "" : captureMore ? PCLCS.LauncherText.Get("更多") :
                    Environment.GetEnvironmentVariable("PCLLF_LAUNCHER_IDLE") == "1"
                    ? "实验功能" : "界面预览 · 原生页面容器",
                AccountName = "界面预览", HasInstance = true, InstanceName = "Minecraft 1.21.4",
                InstanceDescription = "预览数据 · 未连接游戏", CanLaunch = false, LaunchText = "预览模式",
                LaunchStatus = "此预览不会启动游戏", DependencyCheckEnabled = previewDependencies, AutoFillEnabled = previewAutoFill,
                RecentWorldAvailable = false, UseDarkText = previewDarkText, ReduceMotion = !previewMotion
            });
            if (scenePreview) state = SceneState(window);
            Native.Property(typeof(FormMain), "GlassPreviewState").SetValue(window, state);
            var integration = Native.Get(window, "glassShell") ?? throw new InvalidOperationException("Actual FormMain did not attach GlassShellIntegration.");
            var view = (GlassLauncherView)Native.Property(typeof(FormMain), "GlassView").GetValue(window)!;
            IsolatePreviewActions(integration, view);
            if (scenePreview) ConfigureScenePreview(window, view, integration);
            else {
                view.NavigationRequested += page => {
                    previewPage = page;
                    if (page == (int)FormMain.PageType.Link) window.PageChange(FormMain.PageType.Link);
                    else window.PageCurrent = (FormMain.PageType)page;
                    Refresh(window);
                };
                view.DependencyCheckChanged += value => { previewDependencies = value; Refresh(window); };
                view.AutoFillChanged += value => { previewAutoFill = value; Refresh(window); };
                view.CloseRequested += (_, _) => window.Close();
                view.SetAccountContent(new TextBlock { Text = "界面预览不会读取或更改登录账号。", Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap });
            }
            window.AllowDrop = false;
            window.Title = scenePreview ? "PCL Living Fork · NeuroTheme 预览" : "PCL-LF 工作台界面预览";
            window.Topmost = false; window.ShowActivated = interactive; window.ShowInTaskbar = interactive;
            window.Width = scenePreview ? 1152 + NeuroSceneOptions.ExtraWidth : 1110;
            window.Height = scenePreview ? 720 + NeuroSceneOptions.ExtraHeight : 740;
            if (scenePreview) {
                var work = SystemParameters.WorkArea;
                var margin = NeuroSceneOptions.WorkbenchInset;
                window.Left = interactive ? work.Left + Math.Max(0, (work.Width - 1152) / 2) - margin.Left : -8000;
                window.Top = interactive ? work.Top + Math.Max(0, (work.Height - 720) / 2) - margin.Top : -8000;
            } else {
                window.Left = interactive ? Math.Max(20, (SystemParameters.WorkArea.Width - window.Width) / 2) : -30000;
                window.Top = interactive ? Math.Max(20, (SystemParameters.WorkArea.Height - window.Height) / 2) : -30000;
            }
            Native.Check(window.GetType().Assembly == Native.Main && Native.Get(window, "Controller") is not null,
                "Glass integration fixture replaced the genuine FormMain or its original controller.");
            window.Show();
            // Original Loaded is intentionally detached. Invoke only its real resizer factory
            // and registration APIs at the same post-HWND point, without startup services.
            previewResizer = windowPorts!.CreateResizer(window);
            RegisterResizeGrips(window, previewResizer);
            if (scenePreview) {
                RunScenePreview(window, view, interactive, previewResizer);
                Native.Check(unexpectedPorts.Count == 0, "Unexpected startup or termination port during preview: " + string.Join(", ", unexpectedPorts));
                environment.AssertNoForbiddenIo();
                return;
            }
            window.UpdateLayout(); VisualAssetChecks.Observe(550); Refresh(window); VisualAssetChecks.Drain();
            if (instanceCheck != null) {
                previewMotion = true;
                instanceCheck(window, view, scope.Root, value => previewPage = value);
                environment.AssertNoForbiddenIo();
                return;
            }
            if (captureMore) {
                previewPage = (int)FormMain.PageType.Other;
                CaptureMore(window, view, morePreview!, light => previewDarkText = light, captureLinks);
                Native.Check(unexpectedPorts.Count == 0, "More preview touched a guarded launcher service.");
                environment.AssertNoForbiddenIo();
                return;
            }
            if (Environment.GetEnvironmentVariable("PCLLF_LAUNCHER_IDLE") == "1") {
                previewMotion = true;
                previewPage = (int)FormMain.PageType.Setup;
                WindowIdleChecks.Run(window, view, integration, wallpaper, light => { previewDarkText = light; Refresh(window); });
                environment.AssertNoForbiddenIo();
                return;
            }
            if (Environment.GetEnvironmentVariable("PCLLF_GAME_MEMORY_REPLAY") is { Length: > 0 } scenario) {
                previewMotion = true;
                Refresh(window);
                LauncherBackgroundChecks.RunMemory(window, view, wallpaper, scenario);
                environment.AssertNoForbiddenIo();
                return;
            }
            if (Environment.GetEnvironmentVariable("PCLLF_BACKGROUND_REPLAY") is { Length: > 0 } movie) {
                previewMotion = true;
                Refresh(window);
                LauncherBackgroundChecks.Run(window, view, movie);
                environment.AssertNoForbiddenIo();
                return;
            }
            if (DisplayHandoffChecks.Enabled) {
                DisplayHandoffChecks.Run(window);
                environment.AssertNoForbiddenIo();
                return;
            }
            environment.AssertNoForbiddenIo();
            Native.Check(window.IsLoaded && window.AllowsTransparency && window.Opacity == 1,
                "Actual glass FormMain lost its alpha-enabled HWND or opaque foreground content.");
            var home = (ContentControl)view.PageContentHost.Content;
            view.SetPackMode(true);
            var letters = Part<StackPanel>(view, "RailPackLetters").Children.Cast<UIElement>().ToArray();
            double[] SampleLetters(double progress) {
                Native.Call(typeof(GlassLauncherView), "ApplyPackLetters", view, progress);
                return letters.Select(item => item.Opacity).ToArray();
            }
            var letterFrame = SampleLetters(.75);
            Native.Check(letterFrame.Length > 1 && letterFrame.First() > .99 && letterFrame.Last() < .01 &&
                SampleLetters(.5).All(x => x == 0) && SampleLetters(.25).SequenceEqual(letterFrame) &&
                SampleLetters(1).All(x => x > .99) && SampleLetters(0).All(x => x > .99),
                "Pack mode lettering lost its reversible per-character reveal.");
            view.SetPackMode(false);
            CheckThreadPoster(window, view, page => previewPage = (int)page);
            Native.Cache("UiSkipWindowAnimations", true);
            try {
                var windowView = (PCLLF.Presentation.Windowing.LegacyMainWindowView)Native.Call(typeof(FormMain), "CreateWindowView", window)!;
                Native.Check(!windowView.PlayClose!(() => throw new InvalidOperationException("Unexpected asynchronous close.")) && !view.IsClosing,
                    "Modern skip-close started a farewell instead of returning to the immediate exit path.");
            } finally { Native.Cache("UiSkipWindowAnimations", false); }
            Native.Check(home.GetType().Name == "GlassHomePage" && ReferenceEquals(home, window.PageRight),
                "The actual window should host the new homepage.");
            if (Environment.GetEnvironmentVariable("PCLLF_SHELL_PROBE") == "1") {
                previewMotion = true;
                Native.Cache("UiGlassWallpaperPath", wallpaper);
                Refresh(window);
                VisualAssetChecks.Pump(() => Part<Image>(view, "WallpaperImage").Source is not null, "probe wallpaper");
                MeasureWorkspace(window, view, page => previewPage = (int)page);
                environment.AssertNoForbiddenIo();
                return;
            }
            if (modalProbe is "1" or "immediate" or "deferred" or "edges") {
                previewMotion = true;
                previewPage = (int)FormMain.PageType.Other;
                Native.Cache("UiGlassWallpaperPath", wallpaper);
                window.PageChange(FormMain.PageType.Other, FormMain.PageSubType.OtherTest);
                Refresh(window);
                VisualAssetChecks.Pump(() => Part<Image>(view, "WallpaperImage").Source is not null, "probe wallpaper");
                VisualAssetChecks.Observe(700);
                if (modalProbe == "edges") CheckModalEdges(window, view, integration);
                else if (modalProbe == "1") MeasureDialogs(window, integration);
                else MeasureModalResponse(integration);
                environment.AssertNoForbiddenIo();
                return;
            }
            if (sidebarRefreshOnly) {
                CheckStaticSidebarRefresh(window, view, integration);
                environment.AssertNoForbiddenIo();
                return;
            }
            if (onboardingOnly) {
                CheckOnboardingTour(window, view, integration);
                Native.Check(unexpectedPorts.Count == 0, "The onboarding tour entered guarded startup services.");
                return;
            }
            if (!interactive) {
                previewDarkText = false;
                CheckStartupWithRestoredInstance(window, view, animate => { previewMotion = animate; Refresh(window); });
                previewDarkText = true;
                Refresh(window);
                CheckDirectTransitions(window, view, home);
            }
            if (!interactive) {
                var launchPage = view.PageContentHost.Content;
                Part<Button>(view, "NavLink").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Pump(() => !ReferenceEquals(view.PageContentHost.Content, launchPage), "the Terracotta lobby is mounted");
                var lobby = (FrameworkElement)view.PageContentHost.Content;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(window.PageCurrent == FormMain.PageType.Link &&
                    AutomationProperties.GetName(Part<Button>(view, "NavLink")) == "联机", "The 联机 rail entry did not select the lobby.");
                Native.Check(Descendants<TextBlock>(lobby).Any(label => label.Text.Contains("© Burning_TNT", StringComparison.Ordinal)),
                    "The projected lobby lost the upstream attribution.");
                Native.Check(Descendants<GlassSurface>(lobby).Any(card => card.BlurRadius > 0), "The lobby did not use themed glass cards.");
                CheckTerracottaStages(window, view, lobby,
                    animate => { previewMotion = animate; Refresh(window); },
                    darkText => { previewDarkText = darkText; Refresh(window); });
                previewPage = 0;
                window.PageChange(FormMain.PageType.Launch);
                Refresh(window);
                VisualAssetChecks.Pump(() => ReferenceEquals(view.PageContentHost.Content, home), "the lobby returns to the same native Home");
                CheckDirectSettings(window, view, page => { previewPage = page; Refresh(window); });
                CheckDirectResources(window, view, page => { previewPage = page; Refresh(window); });
                CheckDirectInstallation(window, view, scope.Root, page => { previewPage = page; Refresh(window); });
                CheckDirectInstanceSelection(window, view, scope.Root, page => { previewPage = page; Refresh(window); });
                CheckMoreAndJava(window, view, page => { previewPage = page; Refresh(window); });
            }
            var root = (Grid)window.Content;
            Native.Check(new[] { "PanHint", "PanMsg", "PanMainLeft", "PanMainRight" }.All(name => window.FindName(name) is null),
                "The actual window still creates retired shell controls.");
            Native.Check(Descendants<Button>(root).Any(button => button.Name == "TasksButton"),
                "The visible task action is absent from the workbench.");
            CheckSurfaces(view);
            double allowance = view.LeftExpansionAllowance;
            view.SetLeftExpansionAllowance(GlassLauncherView.RailExpandDelta + GlassLauncherView.RailOvershootHeadroom);
            window.UpdateLayout(); VisualAssetChecks.Drain(); Refresh(window);
            Native.Check(view.GetSurfaceRegions()[0].Bounds.Left > 100, "The collapsed rail fixture did not reserve space for expansion.");
            CheckSurfaces(view);
            view.SetLeftExpansionAllowance(allowance);
            window.UpdateLayout(); VisualAssetChecks.Drain(); Refresh(window);
            CheckResizeGrips(window, view);
            if (!interactive) CheckNativeCornerGrowth(window, previewResizer);
            Native.Check(window.MinHeight == 620, "Modern launcher minimum height was lost.");
            window.Width = 980; window.Height = window.MinHeight;
            window.UpdateLayout(); VisualAssetChecks.Drain(); Refresh(window);
            CheckSurfaces(view); CheckResizeGrips(window, view);
            window.Width = 1110; window.Height = 740;
            window.UpdateLayout(); VisualAssetChecks.Drain(); Refresh(window);
            CheckSurfaces(view);
            previewPage = 1; window.PageChange(FormMain.PageType.Download);
            Refresh(window); window.UpdateLayout(); VisualAssetChecks.Observe(300);
            CheckSurfaces(view);
            Native.Check(Part<StackPanel>(view, "SidebarPanel").Children.Count > 0 && view.FindName("NavigationPopover") is null &&
                window.FindName("PanMainLeft") is null,
                "Context navigation must use new sidebar elements with the original state source hidden.");
            previewPage = 0; window.PageChange(FormMain.PageType.Launch);
            Refresh(window); window.UpdateLayout(); VisualAssetChecks.Observe(300);
            Native.Check(CountDesktopBackdropWindows() == initialBackdropWindows,
                "The workspace created a native desktop-blur companion without a wallpaper.");
            Console.WriteLine("Actual workspace FormMain: launcher-owned background; no native desktop backdrop.");
            if (!interactive) CheckOnboardingTour(window, view, integration);
            Native.Cache("UiGlassWallpaperPath", wallpaper); Refresh(window);
            VisualAssetChecks.Pump(() => Part<Image>(view, "WallpaperImage").Source is not null,
                "the static wallpaper decoded on the background thread");
            ImageSource source = GlassMaterial.GetWallpaperSource(view) ?? GlassMaterial.GetWallpaperSource(view.FindName("ShellRoot") as DependencyObject ?? view)
                ?? throw new InvalidOperationException("Actual FormMain wallpaper was not inherited by the glass surfaces.");
            Native.Check(ReferenceEquals(Part<Image>(view, "WallpaperImage").Source, source) &&
                Part<Image>(view, "WallpaperImage").Visibility == Visibility.Visible,
                "The workspace did not display its configured launcher wallpaper.");
            Native.Check(CountDesktopBackdropWindows() == initialBackdropWindows,
                "Wallpaper mode created a native desktop-blur companion.");
            if (!interactive) {
                LaunchLogChecks.CheckLaunchLogWindow(window);
                if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 }) {
                    bool originalInk = previewDarkText;
                    try {
                        previewDarkText = !originalInk;
                        Refresh(window);
                        VisualAssetChecks.Observe(450);
                        LaunchLogChecks.CheckLaunchLogWindow(window);
                    } finally { previewDarkText = originalInk; Refresh(window); }
                }
            }
            if (logOnly) { environment.AssertNoForbiddenIo(); return; }
            if (!interactive) source = CheckWallpaperFileRecovery(window, view, wallpaper);
            bool tooltipInk = previewDarkText;
            try { CheckWallpaperToolTip(window, view, source, darkText => previewDarkText = darkText); }
            finally { previewDarkText = tooltipInk; Refresh(window); }
            if (!interactive) {
                bool originalInk = previewDarkText;
                try {
                    CheckSidebarPaletteSettings(window, view, value => previewPage = value,
                        darkInk => { previewDarkText = darkInk; Refresh(window); });
                } finally { previewDarkText = originalInk; Refresh(window); }
                // Toggling performance mode switches the decode bounds. Compare refresh
                // identity only after the original resolution has been restored.
                var restored = Part<Image>(view, "WallpaperImage");
                VisualAssetChecks.Pump(() => Native.Get(integration, "_wallpaperImage") is ITuple cache &&
                    Equals(cache[0], wallpaper) && cache[1] is Task<BitmapSource> { IsCompletedSuccessfully: true } decode &&
                    ReferenceEquals(decode.Result, restored.Source), "restore selected image after performance mode");
                source = restored.Source;
            }
            if (!interactive && Environment.GetEnvironmentVariable("PCLLF_VIDEO_WALLPAPER_SAMPLE") is { Length: > 0 } video)
            {
                CheckSelectedVideoWallpaper(window, view, video);
                var image = Part<Image>(view, "WallpaperImage");
                VisualAssetChecks.Pump(() => image.Source is BitmapSource && !ReferenceEquals(image.Source, source),
                    "restore the selected picture after releasing its cache during video playback");
                source = image.Source;
            }
            if (!interactive) CheckCrashDialog(window, integration);
            var boundedBrush = (ImageBrush)Native.Call(Native.Type("PCL.SetupPageRuntime"), "LoadBoundedBackgroundBrush", null, wallpaper)!;
            Native.Check(!boundedBrush.IsFrozen && boundedBrush.ImageSource is { IsFrozen: true },
                "Pictures background brush must remain mutable for suit/alignment updates while keeping a frozen BitmapSource.");
            LauncherAppearanceSettings.BackgroundRefresh(false, true);
            Native.Check(ReferenceEquals(Part<Image>(view, "WallpaperImage").Source, source),
                "Refreshing the configured wallpaper replaced it with the image in the legacy Pictures folder.");
            var wallpaperImage = Part<Image>(view, "WallpaperImage");
            Native.Cache("UiBackgroundBlur", 18);
            window.UpdateBackgroundAndTitleBar();
            VisualAssetChecks.Pump(() => VisualTreeHelper.GetDrawing(wallpaperImage) is { Children.Count: > 0 },
                "the wallpaper contributes a real WPF drawing before clearing");
            Native.Check(wallpaperImage.Effect is BlurEffect && wallpaperImage.CacheMode is BitmapCache,
                "The selected wallpaper did not apply the configured blur.");
            Native.Cache("UiGlassWallpaperPath", "");
            window.UpdateBackgroundAndTitleBar();
            Native.Check(wallpaperImage.Source is null,
                "Clearing the selection exposed the wallpaper from the legacy folder.");
            Native.Check(wallpaperImage.Effect is null && wallpaperImage.CacheMode is null,
                "Clearing the wallpaper kept its blur effect or bitmap cache alive.");
            VisualAssetChecks.Pump(() => VisualTreeHelper.GetDrawing(wallpaperImage) is not { Children.Count: > 0 },
                "clearing releases the wallpaper from the Image's retained WPF drawing");
            Refresh(window); VisualAssetChecks.Drain();
            var refreshTimer = (System.Windows.Threading.DispatcherTimer)Native.Get(Native.Get(window, "glassShell")!, "_refreshTimer")!;
            window.WindowState = WindowState.Minimized; VisualAssetChecks.Observe(100);
            Native.Check(CountDesktopBackdropWindows() == initialBackdropWindows, "Minimize created a desktop backdrop.");
            nint mainHandle = new WindowInteropHelper(window).Handle;
            // Foreground taskbar animation can defer the actual minimize past the DP change.
            // Restoring before it commits can be ignored, then the delayed minimize wins.
            VisualAssetChecks.Pump(() => IsIconic(mainHandle) && window.WindowState == WindowState.Minimized,
                "actual FormMain native minimize completion", 5000);
            Native.Check(!refreshTimer.IsEnabled, "The minimized workspace kept polling its UI state.");
            bool wasRunning = ModWatcher.HasRunningMinecraft;
            Native.Check(window.IsBackgroundSleeping && PCLCS.LauncherActivity.For(window).Sleeping,
                "A minimized launcher without a game kept its foreground activity.");
            try {
                ModWatcher.HasRunningMinecraft = true;
                Native.Call(typeof(FormMain), "UpdateGameSleep", window);
                Native.Check(window.IsBackgroundSleeping && !refreshTimer.IsEnabled, "Minimized game sleep was interrupted.");
                ModWatcher.HasRunningMinecraft = false;
                Native.Call(typeof(FormMain), "UpdateGameSleep", window);
                Native.Check(window.IsBackgroundSleeping && !refreshTimer.IsEnabled, "Game exit woke a minimized window.");
            } finally {
                ModWatcher.HasRunningMinecraft = wasRunning;
                Native.Call(typeof(FormMain), "UpdateGameSleep", window);
            }
            window.WindowState = WindowState.Normal; window.UpdateLayout();
            long? restoredSince = null;
            try {
                VisualAssetChecks.Pump(() => {
                    if (window.WindowState != WindowState.Normal || IsIconic(mainHandle) || !IsWindowVisible(mainHandle) || !IsWindowEnabled(mainHandle)) {
                        restoredSince = null;
                        return false;
                    }
                    restoredSince ??= Environment.TickCount64;
                    return Environment.TickCount64 - restoredSince.Value >= 150;
                }, "stable actual FormMain native restore completion", 5000);
            } catch (InvalidOperationException error) {
                throw new InvalidOperationException($"Restore ended with WPF state={window.WindowState}, iconic={IsIconic(mainHandle)}, " +
                    $"visible={IsWindowVisible(mainHandle)}, enabled={IsWindowEnabled(mainHandle)}, timer={refreshTimer.IsEnabled}.", error);
            }
            Native.Check(!window.IsBackgroundSleeping && refreshTimer.IsEnabled,
                "The restored workspace did not resume refreshing its UI state.");
            Native.Check(CountDesktopBackdropWindows() == initialBackdropWindows, "Restore created a desktop backdrop.");
            CheckSurfaces(view);
            if (!interactive) CheckNativeContentDialog(window, integration);
            if (interactive) {
                bool closed = false; window.Closed += (_, _) => closed = true;
                window.SizeChanged += (_, args) => Console.WriteLine(FormattableString.Invariant(
                    $"PREVIEW SIZE actual-dip={args.NewSize.Width:0.###}x{args.NewSize.Height:0.###}; requested-dip={window.Width:0.###}x{window.Height:0.###}"));
                window.PreviewKeyDown += (_, args) => {
                    if (args.Key != Key.F6 || args.IsRepeat) return;
                    bool minimum = Math.Abs(window.Width - 980) < 0.5 && Math.Abs(window.Height - window.MinHeight) < 0.5;
                    window.Width = minimum ? 1110 : 980;
                    window.Height = minimum ? 740 : window.MinHeight;
                    window.UpdateLayout();
                    Console.WriteLine(FormattableString.Invariant($"PREVIEW F6 requested-dip={window.Width:0}x{window.Height:0}"));
                    args.Handled = true;
                };
                nint previewHandle = new WindowInteropHelper(window).Handle;
                Native.Check(IsWindowVisible(previewHandle) && !IsIconic(previewHandle) && IsWindowEnabled(previewHandle),
                    "Interactive actual FormMain is logically loaded but its native HWND is hidden, minimized or disabled.");
                window.Activate();
                Console.WriteLine("INTERACTIVE workspace FormMain preview ready; fixture-owned data; launcher wallpaper only; F6 toggles 810x470 / 1110x740; close the window to finish (10-minute limit).");
                VisualAssetChecks.Pump(() => closed, "interactive actual FormMain preview", 600000);
            }
            Native.Check(unexpectedPorts.Count == 0, "Actual FormMain entered guarded original startup/termination: " + string.Join(",", unexpectedPorts));
            environment.AssertNoForbiddenIo();
        } finally {
            if (captureMore) {
                PCLCS.LauncherText.Initialize(activeLanguage);
                PCLCS.LauncherText.Select(selectedLanguage);
            }
            if (previewResizer is not null) {
                foreach (string flag in new[] { "resizeRight", "resizeLeft", "resizeUp", "resizeDown" })
                    Native.Field(typeof(WindowResizer), flag).SetValue(previewResizer, false);
                VisualAssetChecks.Pump(() => resizeWorkers.All(worker => !worker.IsAlive), "owned native resize workers", 3000);
                lock (resizeFailures) Native.Check(resizeFailures.Count == 0, "Owned native resize worker failed: " + string.Join("; ", resizeFailures));
            }
            if (window is not null && Application.Current.Windows.Cast<Window>().Contains(window)) window.Close();
            VisualAssetChecks.Drain();
            Native.Check(CountDesktopBackdropWindows() == initialBackdropWindows, "Workspace lifecycle leaked a desktop backdrop.");
            Native.State(typeof(ModMain), "FrmMain").SetValue(null, previousMain);
            environment.AssertNoForbiddenIo();
        }
        Console.WriteLine("PASS workspace FormMain: single native workspace; original commands and resize handlers, launcher wallpaper/opaque background, zero desktop composition windows, minimize/restore and cleanup; startup/account/game/profile access guarded.");
    }

    // Local visual review only: capture actual More routes in the guarded, offscreen shell.
    private static void CaptureMore(FormMain window, GlassLauncherView view, string directory, Action<bool> setLight, bool links)
    {
        Directory.CreateDirectory(directory);
        int oldMode = Settings.Get<int>("UiLauncherColorMode");
        window.MinWidth = 810;
        view.SetLeftExpansionAllowance(0);
        string key = links ? "links" : "about";
        window.PageChange(FormMain.PageType.Other, links ? FormMain.PageSubType.OtherLinks : FormMain.PageSubType.OtherAbout);
        Refresh(window);
        VisualAssetChecks.Pump(() => !view.IsTransitioning && (links
            ? view.PageContentHost.Content is GlassLinksPage { IsLoaded: true }
            : view.PageContentHost.Content is GlassAboutPage { IsLoaded: true }), $"{key} page mounted in the native workspace");
        if (links) Native.Check(Descendants<Button>(Part<StackPanel>(view, "SidebarPanel")).Any(b =>
            AutomationProperties.GetName(b) == PCLCS.LauncherText.Get("友情链接")), "Missing dedicated Links navigation item.");
        try {
            foreach (bool light in new[] { false, true }) {
                setLight(light);
                Native.Cache("UiLauncherColorMode", light ? 0 : 1);
                Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
                VisualAssetChecks.Pump(() => PCLLF.Presentation.Foundation.LegacyThemePalette.IsDarkTheme == !light,
                    $"{key} preview palette");
                foreach (var (width, height) in new[] { (810, 620), (1000, 620), (1360, 840) }) {
                    window.Width = width;
                    window.Height = height;
                    Refresh(window);
                    window.UpdateLayout();
                    VisualAssetChecks.Observe(560);
                    VisualAssetChecks.Drain();
                    var page = (FrameworkElement)view.PageContentHost.Content;
                    var scroll = page is GlassLinksPage linksPage ? linksPage.Scroll : ((GlassAboutPage)page).Scroll;
                    var image = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight),
                        96, 96, PixelFormats.Pbgra32);
                    image.Render(view);
                    string name = $"{key}-{PCLCS.LauncherText.Active}-{(light ? "light" : "dark")}-{width}.png";
                    VisualAssetChecks.Save(image, Path.Combine(directory, name));
                    Console.WriteLine($"{name} {image.PixelWidth}x{image.PixelHeight}, page={page.RenderSize}, scroll={scroll.ScrollableHeight:F1}");
                    if (links) LinksPageChecks.CheckCards(page);
                }
            }
            if (links) {
                LinksPageChecks.CheckClicks();
                return;
            }
            var about = (GlassAboutPage)view.PageContentHost.Content;
            var rows = CheckAboutSections(about);
            foreach (var row in rows)
            {
                row.IsExpanded = true;
                VisualAssetChecks.Pump(() => row.Content is FrameworkElement { IsLoaded: true }, "load About detail");
                VisualAssetChecks.Drain();
                if (AutomationProperties.GetName(row) == PCLCS.LauncherText.Get("许可与版权声明"))
                {
                    Native.Check(Descendants<Button>(row).Any(b => Equals(b.Content, PCLCS.LauncherText.Get("保存对应源码"))),
                        "The source export action was not localized.");
                    var offline = Descendants<Expander>(row).Single(e =>
                        AutomationProperties.GetName(e) == PCLCS.LauncherText.Get("离线许可与来源"));
                    offline.IsExpanded = true;
                    VisualAssetChecks.Pump(() => Descendants<TextBox>(offline).Any(text => text.IsReadOnly && text.Text.Contains("MPL")),
                        "read the bundled third-party notices");
                }
                row.IsExpanded = false;
            }
            Console.WriteLine("PASS About disclosures, source export entry and offline notices.");
        } finally {
            Native.Cache("UiLauncherColorMode", oldMode);
            Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
        }
    }

    private static Expander[] CheckAboutSections(FrameworkElement about)
    {
        // Theme credits are eagerly visible. The original four disclosures stay
        // lazy, including the potentially large bundled licenses.
        static bool ThemeCredits(Expander row) => row.Content is StackPanel panel &&
            AutomationProperties.GetAutomationId(panel) == "Neuro.Credits";
        if (NeuroSceneOptions.Enabled)
            VisualAssetChecks.Pump(() => Descendants<Expander>(about).Any(ThemeCredits), "theme credits rendered in About");
        var rows = Descendants<Expander>(about).ToArray();
        var credits = rows.Where(ThemeCredits).ToArray();
        Native.Check(credits.Length == (NeuroSceneOptions.Enabled ? 1 : 0) && credits.All(row => row.IsExpanded),
            "About has missing, duplicated or collapsed theme credits.");
        var details = rows.Where(row => !ThemeCredits(row)).ToArray();
        var titles = new[] { "原项目鸣谢", "项目说明", "隐私与法律", "许可与版权声明" }.Select(PCLCS.LauncherText.Get);
        Native.Check(details.Select(AutomationProperties.GetName).SequenceEqual(titles) &&
            details.All(row => !row.IsExpanded && row.Content is null), "The four About details must load only on request.");
        return details;
    }

    private static void CheckTerracottaStages(FormMain window, GlassLauncherView view, FrameworkElement lobby,
        Action<bool> setMotion, Action<bool> setDarkText)
    {
        var sidebar = Part<StackPanel>(view, "SidebarPanel");
        Button SidebarAction(string text) => Descendants<Button>(sidebar).Single(button => AutomationProperties.GetName(button) == text);
        bool ShowsAction(string text) => Descendants<Button>(lobby).Any(button => button.IsVisible &&
            (Equals(button.Content, text) || Descendants<TextBlock>(button).Any(label => label.Text == text)));
        bool ShowsCodeInput() => Descendants<TextBox>(lobby).Any(box => box.IsVisible && box.IsEnabled);

        Native.Check(ShowsAction("下载并启用") || ShowsAction("启用陶瓦联机"),
            "The lobby did not offer an explicit optional component action.");
        Native.Check(ShowsAction("开始检测"), "Network diagnostics must be available before installing Terracotta.");
        Native.Check(!SidebarAction("创建房间").IsEnabled && !SidebarAction("加入房间").IsEnabled && !ShowsCodeInput(),
            "The component stage exposed a lobby flow before Terracotta was enabled.");
        foreach (string action in new[] { "创建房间", "加入房间" })
            Native.Check(Descendants<System.Windows.Shapes.Path>(SidebarAction(action))
                .Any(icon => icon.Data is not null && icon.Width == 16), "A 联机 sidebar action lost its icon.");

        var source = Native.Property(lobby.GetType(), "Controller").GetValue(lobby)!;
        Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content), "Opening multiplayer created a transitional page source.");
        ((System.Windows.Threading.DispatcherTimer)Native.Get(source, "_poll")!).Stop();
        using var http = new HttpClient();
        using var connection = (IDisposable)Native.Type("PCL.TerracottaConnection")
            .GetConstructor(Native.Flags, null, [typeof(HttpClient)], null)!.Invoke([http]);
        var state = Native.Type("PCL.TerracottaRoom").GetConstructors(Native.Flags)
            .Single(ctor => ctor.GetParameters().Length == 6);
        void SetState(string name, long index, string? code = null, string? address = null)
        {
            Native.Call(source.GetType(), "SetRoom", source, state.Invoke([name, index, code, address, null, null]));
            Refresh(window);
            window.UpdateLayout();
            VisualAssetChecks.Drain();
        }
        Native.Set(source, "_connection", connection);
        try
        {
            SetState("waiting", 1);
            if (Environment.GetEnvironmentVariable("PCLLF_DIAGNOSTIC_PREVIEW") is { Length: > 0 }) VisualAssetChecks.Observe(700);
            var network = TerracottaDiagnostics.Evaluate(true, true, true, TerracottaDiagnostics.Mapping.Stable,
                [true, true, true], TerracottaDiagnostics.Filtering.PortLikely);
            Native.Set(source, "<Diagnosis>k__BackingField", network);
            var split = Descendants<TerracottaLobbyLayout>(lobby).Single();
            var results = Descendants<TerracottaDiagnosticPanel>(split).Single();
            results.Refresh((TerracottaLobbyController)source);
            window.UpdateLayout();
            var rows = (StackPanel)Native.Get(results, "_rows")!;
            var first = rows.Children[0];
            var last = rows.Children[rows.Children.Count - 1];
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation)
            {
                Native.Check(first.Opacity == 0 && last.Opacity == 0, "Network results appeared without a transition.");
                VisualAssetChecks.Pump(() => first.Opacity is > 0 and < 1 && first.Opacity > last.Opacity, "network checks stagger in");
                VisualAssetChecks.Pump(() => last.Opacity == 1, "network results settle");
            }
            results.Refresh((TerracottaLobbyController)source);
            Native.Check(first == rows.Children[0] && first.Opacity == 1, "An unchanged diagnosis replayed its transition.");
            TerracottaLobbyChecks.CheckLayout(split, results, "modern");
            Native.Check(SidebarAction("创建房间").IsEnabled && SidebarAction("加入房间").IsEnabled &&
                ShowsAction("创建房间") && !ShowsCodeInput(), "The ready lobby did not show only the create flow.");
            if (!SystemParameters.HighContrast)
            {
                static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
                foreach (bool darkText in new[] { false, true })
                {
                    setDarkText(darkText);
                    window.UpdateLayout();
                    VisualAssetChecks.Drain();
                    var create = Descendants<Button>(lobby).Single(button => button.IsVisible && Equals(button.Content, "创建房间"));
                    var createSurface = (Border)create.Template.FindName("Surface", create);
                    VisualAssetChecks.Pump(() => createSurface.Background is SolidColorBrush brush &&
                        brush.Color == ((SolidColorBrush)view.FindResource("GlassAccentBrush")).Color && (brush.Color.R < 128) == darkText,
                        "the create-room button uses the new theme's accent color");
                    var caption = Descendants<TextBlock>(create).Single(label => label.IsVisible && label.Text == "创建房间");
                    Color fill = ((SolidColorBrush)createSurface.Background).Color;
                    Color ink = ((SolidColorBrush)caption.Foreground).Color;
                    double faceLuminance = Luminance(fill), textLuminance = Luminance(ink);
                    double contrast = (Math.Max(faceLuminance, textLuminance) + .05) / (Math.Min(faceLuminance, textLuminance) + .05);
                    Native.Check(create.IsEnabled && ink == ((SolidColorBrush)create.Foreground).Color && contrast >= 4.5,
                        $"Create room caption ({ink}) has {contrast:F2}:1 contrast against {fill}; the button specifies {create.Foreground}.");
                }
            }
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation)
            {
                setMotion(true);
                var stack = Descendants<ScrollViewer>(lobby).Select(scroll => scroll.Content).OfType<StackPanel>()
                    .First(content => content.RenderTransform is TransformGroup);
                SidebarAction("加入房间").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Pump(() => stack.Opacity is > .1 and < .9 && !ShowsCodeInput(), "the create page fades out");
                SidebarAction("创建房间").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Native.Check(stack.Opacity is > 0 and < .999, "Returning to the visible flow snapped its animation.");
                VisualAssetChecks.Pump(() => stack.Opacity > .999 && ShowsAction("创建房间"), "the interrupted flow returns");
                bool sawEntry = false;
                void ObserveJoin(object? _, EventArgs args) =>
                    sawEntry |= stack.Opacity is > .05 and < .99 && ShowsCodeInput();
                CompositionTarget.Rendering += ObserveJoin;
                try {
                    SidebarAction("加入房间").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    VisualAssetChecks.Pump(() => sawEntry, "the join page animates in");
                } finally { CompositionTarget.Rendering -= ObserveJoin; }
                VisualAssetChecks.Pump(() => stack.Opacity > .999, "the join page settles");
                setMotion(false);
            }
            SidebarAction("加入房间").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(ShowsCodeInput() && ShowsAction("粘贴") && !ShowsAction("创建房间"),
                "The join flow did not replace the create flow.");
            var join = Descendants<Button>(lobby).Single(button => button.IsVisible && Equals(button.Content, "加入房间"));
            join.ApplyTemplate();
            var surface = (Border)join.Template.FindName("Surface", join);
            var label = Descendants<TextBlock>(join).Single(caption => caption.IsVisible && caption.Text == "加入房间");
            Native.Check(!join.IsEnabled && join.Opacity > .999 &&
                ReferenceEquals(surface.Background, join.FindResource("GlassPresentationField")) &&
                ReferenceEquals(label.Foreground, join.FindResource("GlassPresentationSecondary")),
                "The empty join form dimmed its disabled caption or lost the neutral disabled palette.");

            const string code = "U/YNZE-U61D-2206-HXRG";
            SetState("host-ok", 2, code);
            Native.Check(!ShowsCodeInput() && ShowsAction("退出房间") && ShowsAction("复制") &&
                Descendants<TextBlock>(lobby).Any(label => label.IsVisible && label.Text == code),
                "Created rooms did not use the shared lobby with an adjacent copy action.");
            SetState("guest-connecting", 3, code);
            Native.Check(ShowsAction("取消连接") && Descendants<TextBlock>(lobby).Any(label =>
                label.Text.Contains("正在联系房主")), "Guest negotiation phase was not shown.");
            Native.Call(source.GetType(), "SetRoom", source, new TerracottaRoom("guest-starting", 4, code, null, null, null) { Difficulty = "TOUGH" });
            Refresh(window);
            window.UpdateLayout();
            Native.Check(((TerracottaLobbyController)source).StatusText.Contains("较困难"), "Controller lost the difficulty.");
            VisualAssetChecks.Pump(() => Descendants<TextBlock>(lobby).Any(label => label.IsVisible && label.Text.Contains("较困难")),
                "the deferred lobby refresh shows the reported guest difficulty");
            SetState("guest-ok", 5, address: "127.0.0.1:25565");
            Native.Check(ShowsAction("退出房间") && ShowsAction("检测游戏端口") && Descendants<TextBlock>(lobby).Any(label =>
                label.IsVisible && label.Text == "127.0.0.1:25565"), "Joined rooms did not reuse the shared lobby for the direct address.");
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var controller = (TerracottaLobbyController)source;
            SetState("guest-ok", 6, address: listener.LocalEndpoint.ToString());
            var probe = controller.DiagnoseAsync();
            VisualAssetChecks.Pump(() => listener.Pending() && ShowsAction("取消检测"), "independent cancelable lobby probe");
            using var peer = listener.AcceptTcpClient();
            Native.Check(ShowsAction("退出房间") && controller.IsIdle, "Diagnostics blocked room actions.");
            controller.DiagnoseAsync().GetAwaiter().GetResult();
            VisualAssetChecks.Pump(() => probe.IsCompleted && ShowsAction("检测游戏端口"), "cancel game probe");
            Native.Check(controller.Diagnosis is null && controller.ShareValue == listener.LocalEndpoint.ToString(),
                "Canceling a check changed the active room or published stale data.");
            var oldProbe = controller.DiagnoseAsync();
            SetState("waiting", 7);
            VisualAssetChecks.Pump(() => oldProbe.IsCompleted && ShowsAction("开始检测"), "discard result after leaving a room");
            Native.Check(controller.Diagnosis is null, "Old room probe leaked into lobby.");
        }
        finally { Native.Set(source, "_connection", null); }
    }

    private static void CheckStartupWithRestoredInstance(FormMain window, GlassLauncherView view, Action<bool> animate)
    {
        if (!PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation) return;
        var selectionComplete = Native.Property(typeof(FormMain), "GlassInitialSelectionComplete");
        object? previousSelection = selectionComplete.GetValue(window);
        var list = ModMinecraft.McInstanceListLoader;
        var previousListState = list.State;
        Type preload = Native.Type("PCL.GlassStartupPreload");
        var clock = (System.Diagnostics.Stopwatch)Native.Field(preload, "Clock").GetValue(null)!;
        var releaseSlot = Native.Field(preload, "_release");
        object? previousRelease = releaseSlot.GetValue(null);
        try {
            selectionComplete.SetValue(window, false);
            list.State = ModBase.LoadState.Waiting;
            animate(true);
            view.BeginSplash();
            Refresh(window);
            Native.Check(view.IsSplashing && view.SplashProgress < 1, "The splash finished before the initial selection was ready.");

            var downloading = new ModLoader.LoaderTask<string, int>("下载游戏资源", _ => { });
            var installer = new ModLoader.LoaderCombo<string>("整合包安装", [
                new ModLoader.LoaderTask<string, int>("读取整合包配置", _ => { }) { State = ModBase.LoadState.Finished },
                downloading,
                new ModLoader.LoaderTask<string, int>("应用整合包设置", _ => { }),
                new ModLoader.LoaderTask<string, int>("整理实例文件", _ => { })
            ]);
            installer.State = ModBase.LoadState.Loading;
            downloading.State = ModBase.LoadState.Loading;
            downloading.Progress = .6;
            window.StartupPack = new LauncherStartupSelection.Preparation { Installer = installer };
            Refresh(window);
            VisualAssetChecks.Pump(() => view.IsSplashLoading, "show the startup installer");
            VisualAssetChecks.Observe(650);
            var tasks = Part<ContentControl>(view, "SplashPackTasks");
            var cancel = Descendants<Button>(tasks).Single(button => Equals(button.Content, "取消"));
            Native.Check(ReferenceEquals(cancel.Foreground, view.FindResource("GlassTextBrush")) &&
                ReferenceEquals(cancel.Background, view.FindResource("GlassControlBrush")), "Cancel button lost the splash palette.");
            var logo = Part<Image>(view, "SplashLogo");
            Native.Call(typeof(GlassLauncherView), "EnsureSplashCompletes", view);
            Native.Check(view.IsSplashing && tasks.Content is StartupPackTimeline &&
                view.SplashStageText == "正在准备整合包" && logo.TranslatePoint(new Point(logo.ActualWidth,0), view).X <
                tasks.TranslatePoint(default, view).X && Descendants<TextBlock>(tasks).Any(label => label.Text == downloading.Name),
                "Startup did not keep the installer beside the splash logo.");
            if (Environment.GetEnvironmentVariable("PCLLF_TASK_PREVIEW") is { Length: > 0 } dir) {
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                VisualAssetChecks.Save(image, Path.Combine(dir, "pack-preparation.png"));
            }
            window.StartupPack = null;
            Refresh(window);
            Native.Check(tasks.Content == null && !tasks.IsVisible, "Startup installer survived the preparation phase.");

            clock.Restart(); // Optional preloads have only just begun.
            var fetched = new TaskCompletionSource<Newtonsoft.Json.Linq.JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            releaseSlot.SetValue(null, fetched.Task);
            selectionComplete.SetValue(window, true);
            Refresh(window);
            Native.Check(view.SplashProgress == 1 && list.State == ModBase.LoadState.Waiting,
                "A restored instance still held the splash for an unused list scan or other preloads.");
            Native.Check(view.SplashStageText == "正在检查启动器更新", "The splash did not reflect the pending startup update check.");
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            VisualAssetChecks.Pump(() => !view.IsSplashing, "show the workspace without waiting for the splash timeout", 9000);
            Console.WriteLine($"Restored-instance splash completed in {elapsed.Elapsed.TotalSeconds:0.00}s in the WPF fixture.");
        }
        finally {
            window.StartupPack = null;
            clock.Reset();
            releaseSlot.SetValue(null, previousRelease);
            if (view.IsSplashing) Native.Call(typeof(GlassLauncherView), "FinishSplash", view);
            selectionComplete.SetValue(window, previousSelection);
            list.State = previousListState;
            animate(false);
        }
    }

    private static void CheckThreadPoster(FormMain window, GlassLauncherView view, Action<FormMain.PageType> preview)
    {
        var counter = Part<Grid>(view, "DownloadThreads");
        var backdrop = Part<Grid>(view, "BodyBackdropLayer");
        var poster = Part<Viewbox>(view, "ThreadPoster");
        var digits = Part<System.Windows.Shapes.Path>(view, "ThreadFigure");
        var task = new ModLoader.LoaderCombo<string>("下载游戏资源", [
            new ModLoader.LoaderTask<string, int>("下载文件", _ => { })
        ]);
        int previous = ModNet.NetTaskThreadCount;
        try {
            ModLoader.LoaderTaskbar.Add(task);
            ModNet.NetTaskThreadCount = 12;
            Refresh(window);
            Native.Check(!counter.IsVisible && digits.Data == null, "A background download leaked into the home page.");
            preview(FormMain.PageType.TaskManager);
            window.PageChange(FormMain.PageType.TaskManager);
            Refresh(window); window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(view.PageContentHost.Content is GlassTaskManagerPage && counter.IsVisible &&
                AutomationProperties.GetName(counter) == $"下载线程 12 / {ModNet.NetTaskThreadLimit}" &&
                counter.Parent == backdrop && !counter.IsHitTestVisible && digits.Data != null,
                "The live thread counter did not move to the task manager backdrop.");
            var bounds = poster.TransformToAncestor(backdrop).TransformBounds(new Rect(poster.RenderSize));
            var mark = Part<StackPanel>(view, "DevelopmentMark");
            Native.Check(bounds.Width > bounds.Height && bounds.Width <= 213 && bounds.Height <= 101 &&
                bounds.Left > backdrop.ActualWidth / 2 &&
                bounds.Top > backdrop.ActualHeight / 2 && bounds.Right <= backdrop.ActualWidth &&
                bounds.Bottom <= backdrop.ActualHeight && (!mark.IsVisible || bounds.Bottom <= mark.TranslatePoint(default, backdrop).Y),
                $"Thread poster misplaced or overlapping the development mark: {bounds}.");
            if (Environment.GetEnvironmentVariable("PCLLF_TASK_PREVIEW") is { Length: > 0 } dir) {
                Directory.CreateDirectory(dir);
                var image = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                VisualAssetChecks.Save(image, Path.Combine(dir, "task-threads.png"));
            }
            ModNet.NetTaskThreadCount = 0;
            Refresh(window);
            Native.Check(!counter.IsVisible && digits.Data == null, "An idle task manager retained the thread figure.");
            ModNet.NetTaskThreadCount = 1;
            Refresh(window);
            Native.Check(counter.IsVisible, "A new download did not reactivate the thread count.");
            preview(FormMain.PageType.Launch);
            window.PageBack();
            Refresh(window); window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(!counter.IsVisible && digits.Data == null && view.PageContentHost.Content is GlassHomePage,
                "Leaving the task manager retained a live thread count.");
        } finally {
            ModNet.NetTaskThreadCount = previous;
            ModLoader.LoaderTaskbar.Remove(task);
        }
    }

    private static void CheckDirectTransitions(FormMain window, GlassLauncherView view, ContentControl home)
    {
        window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI);
        VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassPersonalizationPage",
            "mount the personalization workspace");
        var personalization = view.PageContentHost.Content;
        window.PageChange(FormMain.PageType.Launch);
        VisualAssetChecks.Pump(() => ReferenceEquals(view.PageContentHost.Content, home), "return to the same home");
        window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI);
        VisualAssetChecks.Pump(() => ReferenceEquals(view.PageContentHost.Content, personalization), "reopen the same personalization workspace");
        window.PageChange(FormMain.PageType.Launch);
        VisualAssetChecks.Pump(() => ReferenceEquals(view.PageContentHost.Content, home), "restore the home workspace");
    }

    private static void MeasureWorkspace(FormMain window, GlassLauncherView view, Action<FormMain.PageType> preview) {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        void Measure(string stage, Action action) {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            action();
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            process.Refresh();
            Console.WriteLine($"{stage} {watch.ElapsedMilliseconds} ms UI={bytes} CPU={(process.TotalProcessorTime-cpu).TotalMilliseconds:F0} ms " +
                $"WS={process.WorkingSet64/1048576d:F1} private={process.PrivateMemorySize64/1048576d:F1} heap={GC.GetTotalMemory(false)/1048576d:F1} MiB");
        }
        void Visit(FormMain.PageType page, FormMain.PageSubType sub = default) {
            preview(page);
            window.PageChange(page, sub);
            Refresh(window);
            VisualAssetChecks.Observe(580);
        }
        void WaitIdle() {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            var frame = new System.Windows.Threading.DispatcherFrame();
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        void Round() {
            Visit(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI);
            var scroll = Descendants<ScrollViewer>(view.PageContentHost).First(x => x.IsVisible && x.ScrollableHeight > 0);
            for (int i = 0; i < 36; i++) {
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * Math.Min(i, 35 - i) / 17);
                VisualAssetChecks.Observe(18);
            }
            Visit(FormMain.PageType.Other, FormMain.PageSubType.OtherTest);
            Visit(FormMain.PageType.Launch);
        }
        WaitIdle();
        Measure("Home", WaitIdle);
        for (int i=0; i<4; i++) Measure("Round " + i, Round);
        Measure("Post", WaitIdle);
        Measure("Rest", WaitIdle);
    }

    // The clock starts at a routed Click and ends at the first WPF render callback
    // with visible content. This does not measure DWM, display scanout or OS input latency.
    // Freeze the spring at known points so the last filtered frame and the first
    // unfiltered frame can be compared on the original page, independently of refresh rate.
    private static void CheckModalEdges(FormMain window, GlassLauncherView view, object integration) {
        var effects = (GlassModalEffects)Native.Get(integration, "_modalEffects")!;
        var scrim = (Border)Native.Get(effects, "_scrim")!;
        var body = (FrameworkElement)Native.Get(effects, "_blurTarget")!;
        var input = (FrameworkElement)Native.Get(effects, "_background")!;
        var rail = (FrameworkElement)view.FindName("NavigationSurface");
        var motion = (PCLLF.Wpf.Motion.SpringMotion)Native.Get(effects, "_motion")!;
        var initialEffect = body.Effect;
        var initialCache = body.CacheMode;
        var dpi = VisualTreeHelper.GetDpi(body);
        static byte[] Pixels(FrameworkElement control, DpiScale dpi) {
            int w = (int)Math.Ceiling(control.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Ceiling(control.ActualHeight * dpi.DpiScaleY);
            var target = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            target.Render(control);
            byte[] pixels = new byte[4*w*h];
            target.CopyPixels(pixels, w*4, 0);
            target.Clear();
            return pixels;
        }
        static double Difference(byte[] a, byte[] b) {
            Native.Check(a.Length == b.Length && a.Length != 0, "Modal changed the underlying frame size.");
            long total = 0;
            for (int i = 0; i < a.Length; i++) total += Math.Abs(a[i] - b[i]);
            return (double)total / a.Length;
        }
        VisualAssetChecks.Observe(800);
        int captured = 0;
        effects.MeasureStage = (stage, _) => { if (stage == "capture") ++captured; };
        try {
            foreach (var (backend, rounds) in new[] { (0, 30), (2, 3), (1, 3) }) {
                UiEffects.SetBackend(window, backend);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                var baseline = Pixels(body, dpi);
                var reference = Pixels(rail, dpi);
                // Modal ownership disables the background controls. Compare against the
                // same disabled visual state, including its normal dimmed navigation icons.
                input.SetCurrentValue(UIElement.IsEnabledProperty, false);
                window.UpdateLayout();
                var disabled = Pixels(rail, dpi);
                input.SetCurrentValue(UIElement.IsEnabledProperty, true);
                window.UpdateLayout();
                Native.Check(baseline.Any(x => x != 0) && reference.Any(x => x != 0), "Missing reference pixels.");
                double peak = 0, restored = 0, railDiff = 0;
                for (int pass = 0; pass < rounds; pass++) {
                    foreach (var warning in new[] { false, true }) {
                        ModMain.WaitingMyMsgBox.Enqueue(new ModMain.MyMsgBoxConverter {
                            Title = warning ? "清理游戏垃圾" : "今日人品", Text = "仅检查外观", IsWarn = warning,
                            Button1 = "确定", Button2 = "取消"
                        });
                        ModMain.MyMsgBoxTick();
                        motion.Snap(1);
                        window.UpdateLayout();
                        var ink = ((SolidColorBrush)scrim.Background).Color;
                        Native.Check(effects.HasActiveMessage && !input.IsEnabled && scrim.IsHitTestVisible &&
                            ink == (warning ? Color.FromRgb(120, 8, 10) : Colors.Black) &&
                            Math.Abs(scrim.Opacity - (warning ? .30 : .18)) < .0001,
                            $"Wrong tint or input owner warning={warning} ink={ink}.");
                        railDiff = Math.Max(railDiff, Difference(disabled, Pixels(rail, dpi)));
                        Native.Call(integration.GetType(), "HandleDirectMessageKey", integration, Key.Escape);
                        VisualAssetChecks.Pump(() => !effects.HasActiveMessage && input.IsEnabled && !scrim.IsHitTestVisible, "restore page input");
                        Native.Check(body.CacheMode == initialCache, "Closing retained the reduced resolution body cache.");
                        motion.Snap(.003);
                        var last = Pixels(body, dpi);
                        motion.Snap(0);
                        var after = Pixels(body, dpi);
                        peak = Math.Max(peak, Difference(last, after));
                        restored = Math.Max(restored, Difference(baseline, after));
                        railDiff = Math.Max(railDiff, Difference(reference, Pixels(rail, dpi)));
                        Native.Check(body.Effect == initialEffect && body.CacheMode == initialCache &&
                            scrim.Visibility == Visibility.Collapsed && !effects.HasActiveMessage && input.IsHitTestVisible,
                            "Modal exit left a backdrop or blocked the page.");
                    }
                }
                Console.WriteLine(FormattableString.Invariant($"EDGE backend={backend} cycles={rounds*2} tail={peak:F4} restored={restored:F4} rail={railDiff:F4} dim={Difference(reference, disabled):F4} captures={captured}"));
                Native.Check(peak < 1 && restored < .1 && railDiff < .1 && captured == 0, "Visible jump on dialog release.");
            }
        } finally {
            effects.MeasureStage = null;
            UiEffects.SetBackend(window, 0);
        }
    }

    private static void MeasureModalResponse(object integration) {
        var effects = (GlassModalEffects)Native.Get(integration, "_modalEffects")!;
        var dialog = (FrameworkElement)Native.Get(integration, "_modalView")!;
        var scrim = (Border)Native.Get(effects, "_scrim")!;
        var body = (FrameworkElement)Native.Get(effects, "_background")!;
        int captures = 0;
        effects.MeasureStage = (stage, _) => { if (stage == "capture") captures++; };
        try {
            foreach (string title in new[] { "今日人品", "清理游戏垃圾", "Minecraft 出现错误" }) {
                bool report = title == "Minecraft 出现错误";
                var trigger = new Button();
                var clock = new System.Diagnostics.Stopwatch();
                trigger.Click += (_, _) => {
                    clock.Restart();
                    ModMain.WaitingMyMsgBox.Enqueue(new ModMain.MyMsgBoxConverter {
                        Title = title, Button1 = "确定", Button2 = "取消", IsWarn = title == "清理游戏垃圾",
                        Text = report ? string.Join("\n", Enumerable.Range(1, 48).Select(i => $"测试报告 第 {i} 行")) : "本地离屏交互测试"
                    });
                    ModMain.MyMsgBoxTick();
                };
                for (int round = 0; round <= 30; ++round) {
                    double visible = -1;
                    int initial = captures;
                    void Frame(object? s, EventArgs e) {
                        if (visible < 0 && dialog.IsVisible && dialog.Opacity > .001 && scrim.Opacity > 0)
                            visible = clock.Elapsed.TotalMilliseconds;
                    }
                    CompositionTarget.Rendering += Frame;
                    try {
                        trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        double dispatch = clock.Elapsed.TotalMilliseconds;
                        Native.Check(effects.HasActiveMessage && !body.IsHitTestVisible && dialog.IsHitTestVisible && scrim.IsHitTestVisible,
                            $"Modal {round} input active={effects.HasActiveMessage} body={body.IsHitTestVisible} dialog={dialog.IsHitTestVisible} mask={scrim.IsHitTestVisible}.");
                        VisualAssetChecks.Pump(() => visible >= 0 && (!report || captures > initial), "first modal render");
                        // Reverse in flight on alternating iterations.
                        if (round % 2 == 0) VisualAssetChecks.Pump(() => effects.Progress > .999, "settled dialog");
                        Native.Check(captures - initial == (report ? 1 : 0), "Unexpected capture count.");
                        string kind = report ? "report" : title == "今日人品" ? "luck" : "clean";
                        Console.WriteLine(FormattableString.Invariant($"MODAL,{kind},{round},{dispatch:F3},{visible:F3},{captures-initial}"));
                    } finally {
                        CompositionTarget.Rendering -= Frame;
                        Native.Call(integration.GetType(), "HandleDirectMessageKey", integration, Key.Escape);
                    }
                    VisualAssetChecks.Pump(() => Native.Get(integration, "_directMessage") is null &&
                        !effects.HasActiveMessage && body.IsHitTestVisible && !scrim.IsHitTestVisible, "restore modal input");
                    if (round % 2 == 0 || round == 30)
                        VisualAssetChecks.Pump(() => scrim.Visibility == Visibility.Collapsed && Native.Get(effects, "_ownedSnapshot") == null,
                            "release private modal backdrop");
                }
            }
            Native.Check(captures == 31, "Static crash snapshots were not exclusive to reports.");
        } finally { effects.MeasureStage = null; }
    }

    private static void MeasureDialogs(FormMain window, object integration) {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Idle() {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            long start = GC.GetAllocatedBytesForCurrentThread();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            var frame = new System.Windows.Threading.DispatcherFrame();
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            process.Refresh();
            Console.WriteLine($"IDLE 4s UI bytes={bytes} CPU ms={(process.TotalProcessorTime - cpu).TotalMilliseconds:F1} private MiB={process.PrivateMemorySize64/1048576d:F1}");
        }
        Idle();
        for (int i = 0; i < 7; i++) {
            var message = new ModMain.MyMsgBoxConverter { Title = "清理游戏垃圾", Button1 = "清理", Button2 = "取消",
                IsWarn = true, Text = "清理已添加游戏目录中的日志、崩溃报告和可重建临时文件。存档、模组、配置、截图及自定义缓存目录将保留。" };
            double start = clock.Elapsed.TotalMilliseconds, previous = start, worst = 0, first = 0;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            var cpu = process.TotalProcessorTime;
            void Frame(object? sender, EventArgs args) {
                double now = clock.Elapsed.TotalMilliseconds;
                if (first == 0) first = now - start;
                worst = Math.Max(worst, now - previous);
                previous = now;
            }
            CompositionTarget.Rendering += Frame;
            try {
                ModMain.WaitingMyMsgBox.Enqueue(message);
                ModMain.MyMsgBoxTick();
                double present = clock.Elapsed.TotalMilliseconds - start;
                Native.Check(Native.Get(integration, "_directMessage") is not null, "No modal appeared.");
                VisualAssetChecks.Observe(520);
                Console.WriteLine($"OPEN {i} present={present:F2} first={first:F2} worst={worst:F2} UI bytes={GC.GetAllocatedBytesForCurrentThread()-bytes} CPU ms={(process.TotalProcessorTime-cpu).TotalMilliseconds:F1}");
                var effects = Native.Get(integration, "_modalEffects")!;
                Native.Check(Native.Get(effects, "_ownedSnapshot") is null, "Ordinary message captured the entire workspace.");
            } finally {
                CompositionTarget.Rendering -= Frame;
                Native.Call(integration.GetType(), "HandleDirectMessageKey", integration, Key.Escape);
            }
            VisualAssetChecks.Pump(() => Native.Get(integration, "_directMessage") is null, "probe close");
            VisualAssetChecks.Observe(260);
        }
        Idle();
    }

    private static void CheckNativeContentDialog(FormMain window, object integration) {
        var body = (FrameworkElement)Activator.CreateInstance(Native.Type("PCL.ReleaseNotesPromptView"), Native.Flags, null,
            ["# 测试说明", false, (Func<bool, bool>)(_ => true), (Action<string>)(_ => { })], null)!;
        int created = 0;
        var message = new ModMain.MyMsgBoxConverter {
            Title = "fixture native dialog", Button1 = "确定", Button2 = "取消", UseNativeContent = true,
            ContentFactory = () => { created++; return body; }
        };
        ModMain.WaitingMyMsgBox.Enqueue(message);
        ModMain.MyMsgBoxTick();
        try {
            object dialog = Native.Get(integration, "_directMessage")!;
            Native.Check(dialog is FrameworkElement && created == 1 &&
                ReferenceEquals(((ContentControl)Native.Get(dialog, "_nativeContentHost")!).Content, body),
                "The message queue did not mount the actual native content once.");
            Native.Check(window.FindName("PanMsg") is null,
                "A native custom dialog initialized the old overlay.");
            if (!SystemParameters.HighContrast) {
                window.UpdateLayout();
                var check = (CheckBox)Native.Get(body, "Suppress")!;
                var well = (Border)check.Template.FindName("CheckWell", check);
                var secondary = ((Button[])Native.Get(dialog, "_buttons")!)[1];
                Native.Check(well.Background is SolidColorBrush { Color.A: > 0 and < 255 } &&
                    secondary.Background is SolidColorBrush { Color.A: > 0 and < 255 },
                    "Release notice controls obscured the shared frosted dialog surface.");
            }
            Native.Call(integration.GetType(), "HandleDirectMessageKey", integration, Key.Escape);
            VisualAssetChecks.Pump(() => Native.Get(integration, "_directMessage") is null, "native content dialog closes");
            Native.Check(message.IsExited && message.Result is null && !message.WaitFrame.Continue && body.Parent is null,
                "Closing the native dialog did not release its request and content.");
        } finally {
            if (Native.Get(integration, "_directMessage") is { } direct)
                Native.Call(integration.GetType(), "RemoveDirectMessage", integration, direct);
        }
    }

    private static void CheckCrashDialog(FormMain window, object integration) {
        var projection = (FrameworkElement)Native.Get(integration, "_modalView")!;
        var effects = Native.Get(integration, "_modalEffects")!;
        PropertyInfo progress = Native.Property(effects.GetType(), "Progress");
        double Progress() => (double)progress.GetValue(effects)!;
        FieldInfo videoPaused = Native.Field(Native.Type("PCL.GlassVideoWallpaper"), "_paused");
        var message = new ModMain.MyMsgBoxConverter {
            Title = "Minecraft 出现错误",
            Text = string.Join("\n", Enumerable.Range(1, 48).Select(i => $"- 配置 / 环境资源 · 修改 · config/fixture-{i}.json")),
            Button1 = "确定", Button2 = "最近变更", Button3 = "导出错误报告"
        };
        double previousHeight = window.Height;
        int marginChanges = 0;
        var margin = DependencyPropertyDescriptor.FromProperty(FrameworkElement.MarginProperty, typeof(FrameworkElement));
        EventHandler observeMargin = (_, _) => {
            if (++marginChanges > 16) throw new InvalidOperationException("Crash report layout keeps changing the dialog inset.");
        };
        try {
            window.Height = 680;
            window.UpdateLayout();
            margin.AddValueChanged(projection, observeMargin);
            ModMain.WaitingMyMsgBox.Enqueue(message);
            ModMain.MyMsgBoxTick();
            Native.Check(Native.Get(integration, "_directMessage") is not null, "The message queue did not open the crash report in the glass shell.");
            Native.Check(window.FindName("PanMsg") is null, "Opening a crash report created a retired message container.");
            Refresh(window);
            VisualAssetChecks.Pump(() => Native.Get(integration, "_crashBanner") is not null && Progress() > .999, "long crash report opens");
            int settledInsets = marginChanges;
            for (int pass = 0; pass < 7; pass++) {
                Native.Call(integration.GetType(), "AlignModalToBody", integration);
                window.UpdateLayout();
            }
            Native.Check(marginChanges == settledInsets, "Rearranging a long crash report restarted measurement of its banner inset.");
            Console.WriteLine($"Crash report layout settled after {marginChanges} inset changes.");
            Native.Check(!(bool)videoPaused.GetValue(null)!, "The crash dialog paused wallpaper playback.");
            object banner = Native.Get(integration, "_crashBanner")!;
            VisualAssetChecks.Pump(() => !(bool)Native.Get(banner, "_running")!, "crash banner stops rendering after entrance");
            message.IsExited = true;
            Refresh(window);
            if (Progress() > .001) {
                Native.Check(!(bool)videoPaused.GetValue(null)!, "The modal blur exit paused wallpaper playback.");
                message.IsExited = false;
                Refresh(window);
                Native.Check(!(bool)videoPaused.GetValue(null)!, "Reopening a crash report paused wallpaper playback.");
                message.IsExited = true;
                Refresh(window);
            }
            VisualAssetChecks.Pump(() => !(bool)videoPaused.GetValue(null)! && Progress() <= .001,
                "crash backdrop closes during wallpaper playback");
        } finally {
            margin.RemoveValueChanged(projection, observeMargin);
            if (Native.Get(integration, "_directMessage") is { } direct)
                Native.Call(integration.GetType(), "RemoveDirectMessage", integration, direct);
            window.Height = previousHeight;
            Refresh(window);
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckDirectSettings(FormMain window, GlassLauncherView view, Action<int> setPreviewPage) {
        bool automatic = Settings.Get<bool>("ToolLauncherUpdateAutoCheck");
        Native.Cache("ToolLauncherUpdateAutoCheck", false);
        try {
            setPreviewPage((int)FormMain.PageType.Setup);
            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassLauncherUpdatePage",
                "the native update page opens");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content), "Opening updates created a hidden page or sidebar.");

            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassPersonalizationPage",
                "the native personalization page opens");
            var page = (FrameworkElement)view.PageContentHost.Content;
            window.UpdateLayout();
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) && Descendants<TrackDragSlider>(page).Any(),
                "Personalization did not use native glass editors.");

            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupLaunch);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassLaunchOptionsPage",
                "the native launch options open");
            window.UpdateLayout();
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) && Descendants<TrackDragSlider>((FrameworkElement)view.PageContentHost.Content).Any(),
                "Launch options constructed an old page or lost its memory editor.");
            Native.Check(Descendants<CheckBox>((FrameworkElement)view.PageContentHost.Content)
                .Count(control => SettingService.GetKey(control) == "LaunchShowLog") == 1,
                "The global launch settings need one shared game log switch.");

            var sidebar = GlassSettingsSidebar.Build(window);
            Native.Check(sidebar.Where(item => item.IsHeader).Select(item => item.Label).SequenceEqual(["游戏", "资源与存档", "启动器"]),
                "The settings sidebar lost its category headings.");
            PageSetupSystem OpenSection(string label, FormMain.PageSubType route, string group)
            {
                sidebar.Single(item => item.Label == label).Invoked();
                Refresh(window);
                VisualAssetChecks.Pump(() => window.PageCurrentSub == route &&
                    view.PageContentHost.Content is PageSetupSystem settings &&
                    settings.FindName(group) is FrameworkElement { IsVisible: true }, $"open the settings category {label}");
                var page = (PageSetupSystem)view.PageContentHost.Content;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(ReferenceEquals(window.PageRight, page) &&
                    GlassSettingsSidebar.Build(window).Single(item => item.Label == label).IsSelected,
                    $"The settings category {label} is not selected or mounted in the active workspace.");
                return page;
            }

            Native.Check(!Descendants<CheckBox>((FrameworkElement)view.PageContentHost.Content).Any(control =>
                SettingService.GetKey(control) is "LaunchTiming" or "LaunchFastPrepare" or "LaunchGameSleep"),
                "The launch page still embeds experimental controls or the retired sleep preference.");
            sidebar.Single(item => item.Label == "语言").Invoked();
            Refresh(window);
            VisualAssetChecks.Pump(() => window.PageCurrentSub == FormMain.PageSubType.SetupLanguage &&
                view.PageContentHost.Content is GlassLanguagePage { IsLoaded: true }, "dedicated language page");
            var languagePage = (GlassLanguagePage)view.PageContentHost.Content;
            var preview = Descendants<GlassHeroCard>(languagePage).Single();
            Native.Check(Descendants<ComboBox>(languagePage).Single().Items.Count == 2 &&
                preview.TitleContent?.Text == LauncherLanguage.Welcome &&
                preview.Status is TextBlock { Text: LauncherLanguage.Instruction } &&
                Descendants<TextBlock>(preview).Any(t => t.Text == PCLCS.LauncherText.Chinese),
                "The language page must show the selected language, title and sample in a preview card.");
            sidebar.Single(item => item.Label == "实验功能").Invoked();
            Refresh(window);
            VisualAssetChecks.Pump(() => window.PageCurrentSub == FormMain.PageSubType.SetupExperiments &&
                view.PageContentHost.Content is GlassExperimentsPage { IsLoaded: true }, "dedicated experiments page");
            window.UpdateLayout();
            var experiments = (GlassExperimentsPage)view.PageContentHost.Content;
            Native.Check(Descendants<CheckBox>(experiments).Count(control =>
                SettingService.GetKey(control) is "LaunchTiming" or "LaunchFastPrepare") == 2 &&
                Descendants<ComboBox>(experiments).Count(control => SettingService.GetKey(control) == "UiEffectsBackend") ==
                    (UiEffects.Available ? 1 : 0) && GlassSettingsSidebar.Build(window).Single(x => x.Label == "实验功能").IsSelected,
                "The modern experiment page lost a switch, the renderer selector or sidebar selection.");
            CheckExperimentForeground(experiments);
            Console.WriteLine("PASS dedicated modern experiments page and setting bindings.");
            var downloads = OpenSection("下载与资源", FormMain.PageSubType.SetupDownload, "GroupDownload");
            Native.Check(downloads.FindName("TextBackupStoragePath") is TextBox { Text.Length: 0 },
                "Opening download preferences unnecessarily inspected backup storage.");
            Native.Check(downloads.FindName("GroupCommunity") is FrameworkElement { IsVisible: true } &&
                downloads.FindName("CardBackupSettings") is FrameworkElement { Visibility: Visibility.Collapsed },
                "Download settings displayed groups from another category.");

            var backup = OpenSection("备份与还原", FormMain.PageSubType.SetupBackup, "CardBackupSettings");
            Native.Check(!ReferenceEquals(downloads, backup) &&
                backup.FindName("TextBackupStoragePath") is TextBox { IsVisible: true } &&
                backup.FindName("GroupDownload") is FrameworkElement { Visibility: Visibility.Collapsed },
                "Backup settings lost the directory editor or displayed the download category.");

            var system = OpenSection("通用", FormMain.PageSubType.SetupSystem, "GroupAccessibility");
            Native.Check(!ReferenceEquals(downloads, system) && !ReferenceEquals(backup, system) &&
                system.FindName("CardBackupSettings") is FrameworkElement { Visibility: Visibility.Collapsed },
                "General settings shared a transition page with another settings category.");
            var assistance = Descendants<GlassSettingGroup>(system).Single(group => group.Title == "辅助功能");
            var reminder = Descendants<CheckBox>(assistance).Single(control => SettingService.GetKey(control) == "UiShowModUpdateBanner");
            bool showReminder = Settings.Get<bool>("UiShowModUpdateBanner");
            try {
                Native.Check(reminder.IsChecked == showReminder, "The reminder switch did not load its persisted value.");
                reminder.IsChecked = !showReminder;
                Native.Check(Settings.Get<bool>("UiShowModUpdateBanner") == !showReminder,
                    "The reminder switch in accessibility settings did not persist the change.");
            } finally {
                Settings.Set("UiShowModUpdateBanner", showReminder);
            }

            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupPersonal);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is PageSetupPersonal, "the native synchronization settings open");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) && ((FrameworkElement)view.PageContentHost.Content).FindName("TextSearch") is TextBox,
                "Synchronization settings constructed an old page or lost its native search field.");

            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassLauncherUpdatePage",
                "returning from personalization opens the native update page");
        } finally {
            Native.Cache("ToolLauncherUpdateAutoCheck", automatic);
            window.PageChange(FormMain.PageType.Launch);
            setPreviewPage((int)FormMain.PageType.Launch);
        }
    }

    private static void CheckDirectResources(FormMain window, GlassLauncherView view, Action<int> preview)
    {
        try
        {
            window.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadMod);
            preview((int)FormMain.PageType.Download);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassResourceBrowserPage",
                "the resource center mounts its glass search page");
            var results = view.PageContentHost.Content;
            CheckResourcePagerClearance(window, (GlassResourceBrowserPage)results!);
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) &&
                window.PageCurrentSub == FormMain.PageSubType.DownloadMod,
                "Opening the glass search page created an original download page or selected the wrong category.");

            var project = new ResourceProject(new Newtonsoft.Json.Linq.JObject {
                ["Platform"] = (int)PCLCS.ResourcePlatforms.Modrinth, ["Types"] = (int)PCLCS.ResourceTypes.Mod,
                ["Id"] = "FixtureProject", ["RawName"] = "测试资源", ["Description"] = "简介样本", ["DownloadCount"] = 3,
                ["LastUpdate"] = new DateTime(2025, 2, 3), ["Drops"] = new Newtonsoft.Json.Linq.JArray(210),
                ["Tags"] = new Newtonsoft.Json.Linq.JArray()
            });
            window.PageChange(new FormMain.PageStackData { Page = FormMain.PageType.ResourceDetail,
                Additional = new object[] { project, new List<string>(), "", PCLCS.ModLoaders.None, PCLCS.ResourceTypes.Mod, null! } });
            preview((int)FormMain.PageType.ResourceDetail);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassResourceDetailPage",
                "resource details are built in the glass page");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content),
                "Opening direct resource details constructed the old detail page.");
            window.PageBack();
            preview((int)FormMain.PageType.Download);
            VisualAssetChecks.Pump(() => ReferenceEquals(results, view.PageContentHost.Content),
                "back from resource details returns to the same search page");
            Native.Check(window.PageCurrentSub == FormMain.PageSubType.DownloadMod, "Back lost the active download category.");

            window.PageChange(FormMain.PageType.Favorites, FormMain.PageSubType.DownloadDataPack);
            preview((int)FormMain.PageType.Favorites);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassResourceBrowserPage" &&
                !ReferenceEquals(results, view.PageContentHost.Content), "favorites open a native local-search page");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) &&
                window.PageCurrentSub == FormMain.PageSubType.DownloadDataPack, "Favorites reused the legacy page or lost the selected category.");

            // Preview detaches the production navigation handler. Exercise it directly here.
            var runtime = Native.Get(Native.Get(window, "glassShell")!, "_runtime")!;
            var navigate = Native.Method(runtime.GetType(), "OnNavigationRequested").CreateDelegate<Action<int>>(runtime);
            navigate((int)FormMain.PageType.Download);
            preview((int)FormMain.PageType.Download);
            VisualAssetChecks.Pump(() => ReferenceEquals(results, view.PageContentHost.Content),
                "returning from favorites restores the resource center's own search page");
            Native.Check(window.PageCurrentSub == FormMain.PageSubType.DownloadMod, "Main navigation lost the active Mod tab.");

            window.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadPack);
            navigate((int)FormMain.PageType.Launch);
            Native.Check(window.PageCurrent.Page == FormMain.PageType.Launch, "Main navigation did not leave the resource center.");
            navigate((int)FormMain.PageType.Download);
            Native.Check(window.PageCurrent.Page == FormMain.PageType.Download &&
                window.PageCurrentSub == FormMain.PageSubType.DownloadPack, "Returning from launch lost the modpack tab.");
            window.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadInstall);
            Native.Check(window.PageCurrentSub == FormMain.PageSubType.DownloadInstall, "Explicit game install was redirected to search.");
        }
        finally
        {
            window.PageChange(FormMain.PageType.Launch);
            preview((int)FormMain.PageType.Launch);
        }
    }

    private static void CheckResourcePagerClearance(FormMain window, GlassResourceBrowserPage browser)
    {
        var rows = (StackPanel)Native.Get(browser, "_rows")!;
        var next = ((GlassPagination)Native.Get(browser, "_pager")!).NextButton;
        var back = Descendants<Button>(window).Single(button => button.Name == "BackToTop");
        var music = (GlassMusicPlayer)Native.Get(Native.Get(window, "glassShell")!, "_music")!;
        var tracks = ModMusic.MusicAllList;
        bool minimised = music.IsMinimised;
        double width = window.Width;
        double minimumWidth = window.MinWidth;
        try {
            window.MinWidth = Math.Min(810, minimumWidth);
            ModMusic.MusicAllList = ["pager-fixture.ogg"];
            music.SetMinimised(true);
            for (int index = 0; index < 15; index++) rows.Children.Add(new Border { Height = 62 });
            foreach (double testWidth in new[] { 810d, 980d, 1110d, 1450d }) {
                window.Width = testWidth;
                window.UpdateLayout();
                browser.Scroll.ScrollToTop();
                VisualAssetChecks.Pump(() => browser.Scroll.VerticalOffset == 0 && !back.IsHitTestVisible,
                    "resource pagination with the floating button inactive");
                double viewportWidth = browser.Scroll.ActualWidth;
                browser.Scroll.ScrollToBottom();
                VisualAssetChecks.Pump(() => browser.Scroll.VerticalOffset > 0 &&
                    Math.Abs(browser.Scroll.ScrollableHeight - browser.Scroll.VerticalOffset) < .1 && back.IsVisible,
                    "resource pagination at the bottom of a scrolled list with the back-to-top button visible");
                // The fixture has no network results, so publish the complete-page pager state after loading/scrolling settles.
                Native.Call(browser.GetType(), "UpdatePager", browser, 0, false, true, true);
                window.UpdateLayout();
                browser.Scroll.ScrollToBottom();
                VisualAssetChecks.Pump(() => Math.Abs(browser.Scroll.ScrollableHeight - browser.Scroll.VerticalOffset) < .1,
                    "the complete pager is in the scrolled viewport");
                VerifyPager(Rect.Empty, "round actions");
                music.SetMinimised(false);
                VisualAssetChecks.Pump(() => {
                    var view = window.GlassView;
                    Rect dock = view.MusicOverlayBounds(window);
                    double right = view.TranslatePoint(new Point(view.ActualWidth, 0), window).X;
                    return !dock.IsEmpty && dock.Width > 245 && Math.Abs(dock.Right - right) < 2;
                }, "the expanded music dock is arranged at the current window width");
                VerifyPager(window.GlassView.MusicOverlayBounds(window), "expanded music dock");
                music.SetMinimised(true);
                VisualAssetChecks.Pump(() => window.GlassView.MusicOverlayBounds(window).IsEmpty, "the music dock collapses before the next resize");

                void VerifyPager(Rect dock, string state) {
                    // A periodic refresh may restore the empty fixture snapshot while the dock is animating.
                    Native.Call(browser.GetType(), "UpdatePager", browser, 0, false, true, true);
                    window.UpdateLayout();
                    Rect nextBounds = next.TransformToVisual(window).TransformBounds(new Rect(next.RenderSize));
                    Rect backBounds = back.TransformToVisual(window).TransformBounds(new Rect(back.RenderSize));
                    Native.Check(nextBounds.Width > 0 && !nextBounds.IntersectsWith(backBounds) && !nextBounds.IntersectsWith(dock),
                        $"An overlay covers the next-page button at {testWidth} DIPs ({state}): pager={nextBounds}, back={backBounds}, dock={dock}.");
                    Point center = new(nextBounds.Left + nextBounds.Width / 2, nextBounds.Top + nextBounds.Height / 2);
                    var hit = window.InputHitTest(center) as DependencyObject;
                    Native.Check(hit is not null && IsDescendant(hit, next) && Math.Abs(browser.Scroll.ActualWidth - viewportWidth) < .1,
                        $"The next page cannot be reached or the viewport reflowed at {testWidth} DIPs ({state}). Hit={hit?.GetType().Name}, enabled={next.IsEnabled}.");
                }
            }
        } finally {
            ModMusic.MusicAllList = tracks;
            music.SetMinimised(minimised);
            music.Refresh();
            rows.Children.Clear();
            browser.Scroll.ScrollToTop();
            window.MinWidth = minimumWidth;
            window.Width = width;
            window.UpdateLayout();
        }
    }

    private static void CheckDirectInstallation(FormMain window, GlassLauncherView view, string root, Action<int> preview)
    {
        var priorClient = ModDownload.DlClientListLoader;
        var priorInstall = ModMain.FrmDownloadInstall;
        var priorModify = ModMain.FrmDownloadModify;
        var priorOwner = LauncherInstanceContext.Instance;
        string? pending = PageDownloadInstall.VersionWaitingSelect;
        int starts = 0;
        var catalog = new ModLoader.LoaderTask<string, ModDownload.DlClientListResult>("Install navigation fixture", _ => {
            starts++;
            throw new InvalidOperationException("A direct route started a network request.");
        });
        catalog.Output = new ModDownload.DlClientListResult { Value = new JObject {
            ["versions"] = new JArray(new JObject {
                ["id"] = "1.21.1", ["type"] = "release", ["releaseTime"] = DateTime.UtcNow,
                ["url"] = "https://example.invalid/test.json"
            })
        } };
        catalog.State = ModBase.LoadState.Finished;
        try {
            ModDownload.DlClientListLoader = catalog;
            PageDownloadInstall.VersionWaitingSelect = null;
            var install = ModMain.FrmDownloadInstall = new PageDownloadInstall();
            GlassPresentationChecks.FreezeInstallFeeds(GlassPresentationChecks.InstallHost(install));
            window.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadInstall);
            preview((int)FormMain.PageType.Download);
            VisualAssetChecks.Pump(() => ReferenceEquals(install, view.PageContentHost.Content), "the installer mounts as its own WPF page");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) && window.FindName("PanMainRight") is null && starts == 0,
                "Opening the installer populated a hidden source host.");

            var versionFolder = Path.Combine(root, "install-navigation", "versions", "Example");
            Directory.CreateDirectory(versionFolder);
            LauncherInstanceContext.Instance = new ModMinecraft.McInstance(versionFolder);
            object navigation = Native.Property(typeof(FormMain), "GlassInstanceNavigation").GetValue(window)!;
            var modify = (PageDownloadModify)Native.Call(navigation.GetType(), "GetPage", navigation, FormMain.PageSubType.InstanceModify)!;
            GlassPresentationChecks.FreezeInstallFeeds(GlassPresentationChecks.InstallHost(modify));
            object service = Native.Property(typeof(PageDownloadModify), "ModifyService").GetValue(modify)!;
            Native.Set(Native.Get(service, "host")!, "InitializeLoader", (Action)(() => { }));
            window.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceModify);
            preview((int)FormMain.PageType.InstanceSetup);
            VisualAssetChecks.Pump(() => ReferenceEquals(modify, view.PageContentHost.Content), "ordinary modification mounts its own WPF page");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content) && window.FindName("PanMainRight") is null && starts == 0,
                "Opening ordinary modification populated a hidden source host.");
        }
        finally {
            window.PageChange(FormMain.PageType.Launch);
            preview((int)FormMain.PageType.Launch);
            LauncherInstanceContext.Instance = priorOwner;
            ModDownload.DlClientListLoader = priorClient;
            ModMain.FrmDownloadInstall = priorInstall;
            ModMain.FrmDownloadModify = priorModify;
            PageDownloadInstall.VersionWaitingSelect = pending;
        }
    }

    private static void CheckDirectInstanceSelection(FormMain window, GlassLauncherView view, string root, Action<int> preview)
    {
        var priorOwner = LauncherInstanceContext.Instance;
        try
        {
            window.PageChange(FormMain.PageType.InstanceSelect);
            preview((int)FormMain.PageType.InstanceSelect);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassInstanceSelectionPage",
                "selecting a game instance mounts the direct page");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content),
                "The glass instance chooser created the legacy folder sidebar or right page.");
            Native.Check(Descendants<TextBlock>(Part<StackPanel>(view, "SidebarPanel")).Any(text => text.Text == "文件夹列表"),
                "The native instance chooser lost the file-folder sidebar.");
            GlassFeedbackChecks.ActionGlyphs((GlassInstanceSelectionPage)view.PageContentHost.Content);

            var game = Path.Combine(root, "glass-managed-resources");
            Directory.CreateDirectory(game);
            LauncherInstanceContext.Instance = new ModMinecraft.McInstance(game);
            window.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceResourcePacks);
            preview((int)FormMain.PageType.InstanceSetup);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassLocalResourcesPage",
                "a local resource tab opens directly from instance management");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content),
                "The instance resource tab created a hidden legacy sidebar or list.");
            var local = (FrameworkElement)view.PageContentHost.Content;
            var resourceType = Native.Type("PCL.InstanceResourceEntry");
            var entry = Activator.CreateInstance(resourceType, nonPublic: true)!;
            Native.Set(entry, "Name", "本地资源样本");
            Native.Set(entry, "Description", "直接页面行");
            string folder = Path.Combine(game, "resourcepacks");
            Native.Set(entry, "FullPath", Path.Combine(folder, "sample.zip"));
            var items = Array.CreateInstance(resourceType, 1);
            items.SetValue(entry, 0);
            object body = Native.Get(local, "_controller")!;
            Native.Call(body.GetType(), "ShowResources", body, folder, folder, items);
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(Descendants<TextBlock>(local).Any(label => label.Text == "本地资源样本"),
                "The native local-resource controller failed to render an item.");
            window.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceJava);
            preview((int)FormMain.PageType.InstanceSetup);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassInstanceJavaPage",
                "the instance Java options mount directly");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content),
                "Instance Java created the legacy settings page.");
        }
        finally
        {
            window.PageChange(FormMain.PageType.Launch);
            LauncherInstanceContext.Instance = priorOwner;
            preview((int)FormMain.PageType.Launch);
        }
    }

    private static void CheckMoreAndJava(FormMain window, GlassLauncherView view, Action<int> preview)
    {
        try
        {
            Show(FormMain.PageType.Other, FormMain.PageSubType.OtherLinks, "GlassLinksPage");
            LinksPageChecks.CheckCards((GlassLinksPage)view.PageContentHost.Content);
            Show(FormMain.PageType.Other, FormMain.PageSubType.OtherAbout, "GlassAboutPage");
            var about = (FrameworkElement)view.PageContentHost.Content;
            Native.Check(Descendants<TextBlock>(about).Any(text => text.Text == "龙腾猫跃"),
                "The native About page lost the original credits.");
            var names = Descendants<TextBlock>(about).Select(text => text.Text).ToList();
            Native.Check(names.IndexOf("龙腾猫跃") < names.IndexOf("PCL Living Fork") &&
                names.Contains("HerobrineXia") && names.Contains("DDZmumo") && !names.Contains("dev_edition"),
                "About identity, original author ordering or developer credits changed.");
            var links = Descendants<Button>(about).Select(AutomationProperties.GetName).ToList();
            Native.Check(new[] { "支持原作者", "检查更新", "项目仓库", "GitHub 主页" }.All(links.Contains),
                "About action labels are missing.");
            var sections = CheckAboutSections(about);
            var credits = sections.Single(section => section.Header is TextBlock { Text: "原项目鸣谢" });
            credits.IsExpanded = true;
            VisualAssetChecks.Pump(() => Descendants<TextBlock>(about).Any(block => block.Text == "bangbang93"),
                "About credits must appear on expansion");
            credits.IsExpanded = false;
            var licenses = Descendants<Expander>(about).Single(expander => expander.Header is TextBlock { Text: "许可与版权声明" });
            licenses.IsExpanded = true;
            VisualAssetChecks.Pump(() => Descendants<Button>(about).Any(button => Equals(button.Content, "保存对应源码")),
                "the native About page retains the bundled software source action");
            Show(FormMain.PageType.Other, FormMain.PageSubType.OtherHelp, "GlassHelpPage");

            Show(FormMain.PageType.Setup, FormMain.PageSubType.SetupJava, "GlassJavaManagementPage");
            var installed = (FrameworkElement)view.PageContentHost.Content;
            Descendants<Button>(installed).Single(button => Equals(button.Content, "下载 Java"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            preview((int)FormMain.PageType.HelpDetail);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassJavaDownloadPage",
                "download opens the independent Java catalogue");
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content),
                "Java settings mounted the original launch settings page.");
            window.PageBack();
            preview((int)FormMain.PageType.Setup);
            VisualAssetChecks.Pump(() => ReferenceEquals(installed, view.PageContentHost.Content), "return from the catalogue to the same Java management view");
        }
        finally
        {
            window.PageChange(FormMain.PageType.Launch);
            preview((int)FormMain.PageType.Launch);
        }

        void Show(FormMain.PageType page, FormMain.PageSubType sub, string expected)
        {
            window.PageChange(page, sub);
            preview((int)page);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == expected, $"the product window opens {expected}");
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(ReferenceEquals(window.PageRight, view.PageContentHost.Content), $"{expected} mounted a legacy wrapper.");
        }
    }

    private static void CheckWallpaperToolTip(FormMain window, GlassLauncherView view, ImageSource wallpaper, Action<bool> setDarkText) {
        var owner = Part<Button>(view, "NavDownload");
        bool legacyTooltipActive = (bool)Native.Field(typeof(MeloongCore.Wpf.ModernTooltipService), "initialized").GetValue(null)!;
        Native.Check(!legacyTooltipActive || !MeloongCore.Wpf.ModernTooltipService.GetUseModernTooltip(owner),
            "The legacy hover renderer still overrides workbench tooltips.");
        int previousMode = Settings.Get<int>("UiLauncherColorMode");
        try {
            foreach (int mode in new[] { 0, 1 }) {
                // The popup follows the placement target. Update its preview palette too.
                setDarkText(mode == 0);
                Native.Cache("UiLauncherColorMode", mode);
                Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
                VisualAssetChecks.Pump(() => PCLLF.Presentation.Foundation.LegacyThemePalette.IsDarkTheme == (mode == 1),
                    "Visible WPF palette did not reach the requested theme.");
                Refresh(window);
                const string description = "注意：Mojang 于 Minecraft 26.1 移除了该设置，因此该设置在新版本中无效。\n\n" +
                    "该信息会显示在游戏主界面的左下角，与 F3 调试页面的左上角。\n若留空，则跟随全局设置的值。";
                var tooltip = new ToolTip { Content = description, PlacementTarget = owner };
                if (mode == 0) tooltip.MaxWidth = 230;
                try {
                    tooltip.IsOpen = true;
                    VisualAssetChecks.Pump(() => tooltip.IsLoaded && VisualTreeHelper.GetChildrenCount(tooltip) > 0,
                        "The workbench tooltip did not show its native popup.");
                    VisualAssetChecks.Drain();
                    var pane = (Panel)VisualTreeHelper.GetChild(tooltip, 0);
                    var frost = pane.Children.OfType<GlassSurface>().Single();
                    var text = (TextBlock)VisualTreeHelper.GetChild(frost.Child, 0);
                    var unwrapped = new TextBlock { Text = description, Style = null, FontFamily = text.FontFamily, FontSize = text.FontSize };
                    unwrapped.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Native.Check(text.Text == description && text.TextWrapping == TextWrapping.Wrap &&
                        text.TextTrimming == TextTrimming.None && ReferenceEquals(text.Foreground, tooltip.Foreground),
                        "The workbench tooltip truncated its plain text or lost the tooltip foreground.");
                    Native.Check(text.ActualHeight > unwrapped.DesiredSize.Height && tooltip.ActualWidth <= tooltip.MaxWidth,
                        "The workbench tooltip did not grow vertically to fit long paragraphs within its width.");
                    FrameworkElement? host = GlassMaterial.GetWallpaperHost(frost);
                    Native.Check(frost.BlurRadius == 24 && frost.ExtendWallpaper && GlassPopupBackdrop.GetEnable(pane),
                        "The tooltip did not use the popup's window-aware frost.");
                    Native.Check(ReferenceEquals(frost.WallpaperSource, wallpaper) && host is not null &&
                        ReferenceEquals(PresentationSource.FromVisual(host), PresentationSource.FromVisual(tooltip)),
                        "The tooltip lost its wallpaper sample at the launcher edge.");
                    if (!SystemParameters.HighContrast) {
                        var foreground = ((SolidColorBrush)tooltip.Foreground).Color;
                        Native.Check((owner.TryFindResource(GlassTheme.ResourceKey) as GlassTheme)?.IsDark == (mode == 1) &&
                            (foreground.R + foreground.G + foreground.B > 450) == (mode == 1),
                            $"Tooltip mode={mode} foreground={foreground} ownerDark={(owner.TryFindResource(GlassTheme.ResourceKey) as GlassTheme)?.IsDark}, appDark={ModTheme.IsDarkTheme}.");
                    }
                }
                finally { tooltip.IsOpen = false; VisualAssetChecks.Drain(); }
            }
        }
        finally {
            Native.Cache("UiLauncherColorMode", previousMode);
            Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
            Refresh(window);
        }
    }

    internal static void CheckScrollingToolTip() {
        // Drive WPF's hover service directly so the fixture does not move the user's cursor.
        object popupService = Native.Property(typeof(FrameworkElement), "PopupControlService").GetValue(null)!;
        Type popupServiceType = popupService.GetType();
        object mouse = Enum.Parse(typeof(ToolTipService).GetNestedType("TriggerAction", BindingFlags.NonPublic)!, "Mouse");
        var owner = new Button { Content = "跟随全局设置", VerticalAlignment = VerticalAlignment.Top, Height = 32 };
        var nextOwner = new Button { Content = "尽量使用官方源", Height = 32 };
        var rows = new StackPanel();
        rows.Children.Add(owner);
        rows.Children.Add(nextOwner);
        var scrollContent = new Border { Width = 600, Height = 600, Child = rows };
        var scroll = new ScrollViewer { Content = scrollContent, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var window = new Window {
            Content = scroll, Width = 320, Height = 200, Left = -30000, Top = -30000,
            ShowActivated = false, ShowInTaskbar = false
        };
        var tooltip = new ToolTip { Content = "跟随全局设置", Style = (Style)Native.Static("PCL.GlassCommandChrome", "ToolTipStyle", false)! };
        owner.ToolTip = tooltip;
        var nextTooltip = new ToolTip { Content = "尽量使用官方源", Style = tooltip.Style };
        nextOwner.ToolTip = nextTooltip;
        ToolTipService.SetInitialShowDelay(owner, 0);
        ToolTipService.SetInitialShowDelay(nextOwner, 0);
        Native.Static("PCL.GlassCommandChrome", "SetToolTipScrollTracking", scroll, true);
        void Hover(Button target) => Native.Call(popupServiceType, "BeginShowToolTip", popupService, target, mouse);
        object PointerTracker(ToolTip tip) {
            var tracking = (DependencyProperty)Native.Field(Native.Type("PCL.GlassCommandChrome"), "ToolTipPointerProperty").GetValue(null)!;
            return tip.GetValue(tracking) ?? throw new InvalidOperationException("The Tooltip did not start pointer tracking.");
        }
        static void MovePointer(object tracker, Point pointer, bool overOwner) =>
            Native.Call(tracker.GetType(), "Move", tracker, pointer, overOwner);
        int opened = 0;
        tooltip.Opened += (_, _) => opened++;
        int nextOpened = 0;
        nextTooltip.Opened += (_, _) => nextOpened++;
        try {
            window.Show();
            VisualAssetChecks.Pump(() => scroll.ScrollableHeight > 8 && scroll.ScrollableWidth > 8,
                "The tooltip test did not have a scrollable viewport.");
            scroll.ScrollToVerticalOffset(4);
            VisualAssetChecks.Pump(() => scroll.VerticalOffset >= 4, "The tooltip test did not start scrolling.");
            Hover(owner);
            VisualAssetChecks.Observe(45);
            Native.Check(!tooltip.IsOpen && opened == 0, "WPF created a tooltip during scrolling with no previous popup.");

            VisualAssetChecks.Observe(180);
            Hover(owner);
            VisualAssetChecks.Pump(() => opened == 1, "The tooltip did not open over scrollable content.");
            Native.Static("PCL.GlassCommandChrome", "PositionToolTipAtPointer", tooltip, new Point(24, 16));
            Rect firstAnchor = tooltip.PlacementRectangle;
            Native.Static("PCL.GlassCommandChrome", "PositionToolTipAtPointer", tooltip, new Point(240, 16));
            Native.Check(tooltip.IsOpen && tooltip.PlacementRectangle.X - firstAnchor.X == 216 && tooltip.PlacementRectangle.Y == firstAnchor.Y,
                "Moving across the same tooltip owner kept the original pointer anchor.");
            object tracker = PointerTracker(tooltip);
            Rect priorAnchor = tooltip.PlacementRectangle;
            for (int position = 32; position <= 63; position++) MovePointer(tracker, new Point(position, 17), overOwner: true);
            Native.Check(tooltip.PlacementRectangle == priorAnchor, "The tooltip repositioned during each mouse input event.");
            VisualAssetChecks.Pump(() => tooltip.PlacementRectangle == new Rect(75, 35, 0, 0),
                "The queued tooltip move did not use the latest mouse position.");
            scrollContent.Height += 100;
            VisualAssetChecks.Drain();
            Native.Check(tooltip.IsOpen, "An extent change closed a tooltip without scrolling.");
            scroll.ScrollToVerticalOffset(8);
            VisualAssetChecks.Pump(() => scroll.VerticalOffset >= 8, "The tooltip test did not scroll vertically.");
            VisualAssetChecks.Pump(() => !tooltip.IsOpen && tooltip.PlacementRectangle.IsEmpty,
                "Scrolling did not close the pointer tooltip and release its mouse anchor.");

            for (int offset = 16; offset <= 40; offset += 8) {
                scroll.ScrollToVerticalOffset(offset);
                VisualAssetChecks.Pump(() => scroll.VerticalOffset >= offset, "The tooltip test did not continue scrolling.");
                Hover(nextOwner);
                VisualAssetChecks.Observe(45);
                Native.Check(!nextTooltip.IsOpen && nextOpened == 0, "WPF created a new tooltip while the viewport was still scrolling.");
            }
            VisualAssetChecks.Observe(180);
            Hover(nextOwner);
            VisualAssetChecks.Pump(() => nextOpened == 1, "WPF did not reopen the suppressed tooltip after scrolling.", timeout: 1000);
            scroll.ScrollToHorizontalOffset(8);
            VisualAssetChecks.Pump(() => scroll.HorizontalOffset >= 8, "The tooltip test did not scroll horizontally.");
            Native.Check(!nextTooltip.IsOpen, "The workbench tooltip stayed open as the page scrolled horizontally.");
            VisualAssetChecks.Observe(180);
            Hover(owner);
            VisualAssetChecks.Pump(() => tooltip.IsOpen, "The tooltip did not reopen after scrolling.");
            tracker = PointerTracker(tooltip);
            MovePointer(tracker, new Point(40, 15), overOwner: true);
            MovePointer(tracker, new Point(40, 15), overOwner: false);
            VisualAssetChecks.Pump(() => !tooltip.IsOpen && tooltip.PlacementRectangle.IsEmpty,
                "A tooltip stayed open after the pointer moved onto empty space inside the old popup area.");
        }
        finally {
            Native.Static("PCL.GlassCommandChrome", "SetToolTipScrollTracking", scroll, false);
            Native.Call(popupServiceType, "DismissToolTips", popupService);
            window.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static ImageSource CheckWallpaperFileRecovery(FormMain window, GlassLauncherView view, string path)
    {
        var image = Part<Image>(view, "WallpaperImage");
        ImageSource original = image.Source;
        string moved = path + ".away";
        int opacity = Settings.Get<int>("UiBackgroundOpacity");
        File.Move(path, moved);
        try
        {
            Native.Cache("UiBackgroundOpacity", 530);
            window.UpdateBackgroundAndTitleBar();
            Native.Check(ReferenceEquals(image.Source, original) && Settings.Get<string>("UiGlassWallpaperPath") == path &&
                         Math.Abs(image.Opacity - .53) < .001,
                "A temporarily unavailable wallpaper lost the picture, selection or opacity control.");
        }
        finally
        {
            Native.Cache("UiBackgroundOpacity", opacity);
            File.Move(moved, path);
        }

        window.UpdateBackgroundAndTitleBar();
        VisualAssetChecks.Pump(() => image.Source is BitmapSource && !ReferenceEquals(image.Source, original),
            "reload the wallpaper after its file returns");
        ImageSource restored = image.Source;

        string retry = Path.Combine(Path.GetDirectoryName(path)!, "wallpaper-retry.png");
        File.WriteAllText(retry, "invalid image data");
        try
        {
            Native.Cache("UiGlassWallpaperPath", retry);
            window.UpdateBackgroundAndTitleBar();
            object integration = Native.Get(window, "glassShell")!;
            VisualAssetChecks.Pump(() => Native.Get(integration, "_wallpaperImage") is ITuple cache &&
                cache[1] is Task { IsFaulted: true }, "the selected wallpaper fails its first decode");
            window.UpdateBackgroundAndTitleBar();
            Native.Check(ReferenceEquals(image.Source, restored),
                "A failed wallpaper decode removed the last displayed picture.");

            File.Copy(path, retry, overwrite: true);
            VisualAssetChecks.Pump(() => image.Source is BitmapSource && !ReferenceEquals(image.Source, restored),
                "retry and display the repaired file at the same selected path");
        }
        finally
        {
            Native.Cache("UiGlassWallpaperPath", path);
            window.UpdateBackgroundAndTitleBar();
        }

        ImageSource previous = image.Source;
        VisualAssetChecks.Pump(() => image.Source is BitmapSource && !ReferenceEquals(image.Source, previous),
            "restore the original wallpaper selection after testing retries");
        Console.WriteLine("PASS wallpaper recovery: preserve the last picture while the file is unavailable and retry a failed decode.");
        return image.Source;
    }

    private static void CheckVisualProfiles(FormMain window, GlassLauncherView view, GlassPersonalizationPage page)
    {
        var picker = Descendants<VisualProfilePicker>(page).Single();
        VisualAssetChecks.Pump(() => picker.IsLoaded && picker.ActualWidth > 0, "visual profile selector layout");
        var buttons = Descendants<RadioButton>(picker).ToArray();
        Native.Check(buttons.Length == 3, $"Expected 3 visual profile options, found {buttons.Length}.");
        int original = Settings.Get<int>(VisualProfiles.Key);
        bool wanted = Settings.Get<bool>("UiMusicVisualizerEnabled");
        int blur = Settings.Get<int>("UiBackgroundBlur");
        bool dedicated = Native.Main.GetType("PCL.NeuroMusicPage") != null;
        using var music = dedicated ? GlassPersonalizationPage.CreateMusicSettings(() => view.WallpaperColors) : null;
        Window? host = null;
        try {
            Native.Cache("UiMusicVisualizerEnabled", true);
            Native.Cache("UiBackgroundBlur", 12);
            if (music != null) {
                Native.Check(!Descendants<CheckBox>(page).Any(box => AutomationProperties.GetAutomationId(box) == "UiMusicVisualizerEnabled") &&
                    !Descendants<StackPanel>(page).Any(panel => AutomationProperties.GetName(panel) == PCLCS.LauncherText.Get("音频可视化配色")),
                    "The theme still exposes music settings on the personalization page.");
                var background = Descendants<StackPanel>(page).Single(panel => AutomationProperties.GetName(panel) == PCLCS.LauncherText.Get("背景"));
                Native.Check(Descendants<GlassWallpaperSettingRow>(background).Count() == 1 &&
                    Descendants<Button>(background).Count(b => AutomationProperties.GetAutomationId(b) is
                        "Neuro.Preset.Composition" or "Neuro.Preset.MachineLove") == 2,
                    "The two presets and the local wallpaper picker must share one background card.");
                host = new Window { Content = music, Width = 820, Height = 720, ShowActivated = false,
                    ShowInTaskbar = false, Left = -30000, Top = -30000, WindowStyle = WindowStyle.None };
                host.Show();
                music.Open();
                host.UpdateLayout();
                var labels = Descendants<GlassSettingRow>(music).Where(row => row.IsVisible).Select(row => row.Title.Text).ToArray();
                var playback = Descendants<ComboBox>(music).Single(box => AutomationProperties.GetAutomationId(box) == "Neuro.Music.PlaybackMode");
                Native.Check(new[] { "音量", "随启动器自动播放", "游戏启动与退出", "播放模式" }.Select(PCLCS.LauncherText.Get).All(labels.Contains) &&
                    playback.Items.Count == 3 && playback.SelectedIndex == (Settings.Get<bool>("UiMusicRandom") ? 1 : Settings.Get<bool>("UiMusicRepeatOne") ? 2 : 0) &&
                    !Descendants<VisualProfilePicker>(music).Any(), "The standalone music settings are incomplete.");
            }
            var spectrum = Descendants<CheckBox>(music ?? page).Single(box =>
                AutomationProperties.GetAutomationId(box) == "UiMusicVisualizerEnabled");
            foreach (var mode in new[] { VisualProfile.Quality, VisualProfile.Performance, VisualProfile.Balanced }) {
                var button = buttons.Single(b => AutomationProperties.GetAutomationId(b) == VisualProfiles.Key + "." + mode);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.UpdateLayout();
                music?.Refresh();
                host?.UpdateLayout();
                bool light = mode == VisualProfile.Performance;
                Native.Check(button.IsChecked == true && buttons.Count(b => b.IsChecked == true) == 1 &&
                    Settings.Get<int>(VisualProfiles.Key) == (int)mode && PCLLF.Wpf.Motion.MotionPreferences.Profile == mode &&
                    view.PerformanceMode == light && GlassPerformance.Enabled == light, "The profile was not applied live: " + mode);
                Native.Check(Settings.Get<bool>("UiMusicVisualizerEnabled") && spectrum.IsChecked == !light &&
                    spectrum.IsEnabled == !light && Settings.Get<int>("UiBackgroundBlur") == 12,
                    "Profile switching changed a saved preference or left a stale switch: " + mode);
                if (music != null)
                    Native.Check(Descendants<GlassSidebarColorEditor>(music).Any(editor => editor.IsVisible) == !light,
                        "Standalone spectrum palette did not follow the visual profile: " + mode);
                Native.Check(button.ActualWidth > 85 && Descendants<TextBlock>(button).Any(t => t.ActualWidth > 0),
                    "Missing profile option label.");
                if (mode == VisualProfile.Balanced)
                    PreviewVisibility(picker, "profiles-modern");
            }
            Settings.Entries[VisualProfiles.Key].ValueCache.Clear();
            Native.Check(Settings.Get<int>(VisualProfiles.Key) == (int)VisualProfile.Balanced &&
                !PCLCS.ShellScopedSettings.IsScoped(VisualProfiles.Key), "Profile did not persist as a shared setting.");
        } finally {
            music?.Leave();
            host?.Close();
            Native.Cache("UiMusicVisualizerEnabled", wanted);
            Native.Cache("UiBackgroundBlur", blur);
            Settings.Set(VisualProfiles.Key, original);
            Refresh(window);
            page.Refresh();
        }
        Console.WriteLine("PASS visual profiles: live three-way picker, saved choice, spectrum and blur preferences.");
    }

    private static void CheckSidebarPaletteSettings(FormMain window, GlassLauncherView view, Action<int> previewPage, Action<bool> setDarkInk)
    {
        Native.Check(view.WallpaperColors.Count > 0, "The launcher did not extract a palette from the selected image.");
        var originalPage = window.PageCurrent;
        var originalSubpage = window.PageCurrentSub;
        string previousColor = Settings.Get<string>(GlassSidebarPalette.SettingKey);
        int previousStrength = Settings.Get<int>(GlassSidebarPalette.StrengthKey);
        string previousCustomColors = Settings.Get<string>(GlassSidebarColorEditor.SavedColorsSetting);
        object settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        object settingsHost = Native.Get(settings, "host")!;
        var writeRegistry = (Action<string, string, string?>)Native.Get(settingsHost, "WriteRegistry")!;
        bool failSavedColors = false;
        Color Rail() => ((SolidColorBrush)view.FindResource("GlassChromeBrush")).Color;
        try
        {
            Native.Set(settingsHost, "WriteRegistry", new Action<string, string, string?>((path, key, value) =>
            {
                if (key != GlassSidebarColorEditor.SavedColorsSetting) writeRegistry(path, key, value);
                else if (failSavedColors) throw new IOException("Simulated unavailable colour store");
            }));
            previewPage((int)FormMain.PageType.Setup);
            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassPersonalizationPage, "open wallpaper personalization");
            var page = (GlassPersonalizationPage)view.PageContentHost.Content;
            window.UpdateLayout();
            CheckVisualProfiles(window, view, page);
            var visibility = Descendants<StackPanel>(page).Single(panel => AutomationProperties.GetName(panel) == "功能隐藏");
            var checks = Descendants<CheckBox>(visibility).ToDictionary(box => (string)box.Tag);
            Native.Check(checks.Count == 28 && checks["UiHiddenOtherLinks"].IsEnabled &&
                Equals(checks["UiHiddenOtherLinks"].Content, "友情链接") && checks["UiHiddenPageLink"].IsEnabled &&
                Equals(checks["UiHiddenPageLink"].Content, "联机"), "Modern visibility preferences missing or unavailable.");
            var link = checks["UiHiddenPageLink"];
            var previousLink = Settings.Get<bool>("UiHiddenPageLink");
            try {
                Native.Cache("UiHiddenPageLink", true);
                page.Refresh();
                window.UpdateLayout();
                var active = (FrameworkElement)link.Template.FindName("TrackActive", link);
                VisualAssetChecks.Pump(() => active.Opacity > .99, "hidden multiplayer button reveals its active state");
                PreviewVisibility(visibility, "modern");
            } finally {
                Native.Cache("UiHiddenPageLink", previousLink);
                page.Refresh();
            }
            var hiddenCard = Settings.Get<bool>("UiHiddenFunctionHidden");
            var force = LauncherAppearanceSettings.HiddenForceShow;
            try {
                Native.Cache("UiHiddenFunctionHidden", true);
                LauncherAppearanceSettings.HiddenForceShow = false;
                page.Refresh();
                Native.Check(!visibility.IsVisible, "Hidden features did not hide itself.");
                LauncherAppearanceSettings.HiddenForceShow = true;
                page.Refresh();
                Native.Check(visibility.IsVisible && checks["UiHiddenFunctionHidden"].IsChecked == true,
                    "Temporary reveal did not restore hidden feature settings.");
            } finally {
                Native.Cache("UiHiddenFunctionHidden", hiddenCard);
                LauncherAppearanceSettings.HiddenForceShow = force;
                page.Refresh();
                window.UpdateLayout();
            }
            var editor = Descendants<GlassSidebarColorEditor>(page)
                .Single(candidate => AutomationProperties.GetName(candidate) == "导航栏配色");
            var picker = Descendants<GlassVisualColorPicker>(editor).Single();
            RadioButton Mode(string name) => Descendants<RadioButton>(editor).Single(button => AutomationProperties.GetName(button) == name);
            void OpenPicker()
            {
                if (picker.IsVisible) return;
                var create = Descendants<Button>(editor).Single(button => AutomationProperties.GetName(button) == "新建颜色");
                create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                VisualAssetChecks.Pump(() => picker.IsVisible, "open the custom color picker");
            }
            Mode("跟随壁纸").IsChecked = true;
            window.UpdateLayout();
            Native.Check(editor.IsVisible && !picker.IsVisible && Settings.Get<string>(GlassSidebarPalette.SettingKey) == GlassSidebarPalette.FollowWallpaper,
                "The automatic tile must follow the wallpaper without opening the custom picker.");
            var swatch = Descendants<RadioButton>(editor).First(button => Equals(button.Tag, GlassSidebarPalette.Hex(view.WallpaperColors[0])));
            swatch.IsChecked = true;
            window.UpdateLayout();
            Native.Check(swatch.IsChecked == true && Settings.Get<string>(GlassSidebarPalette.SettingKey) == (string)swatch.Tag,
                "Selecting a wallpaper swatch did not save its color.");
            OpenPicker();
            Native.Check(picker.IsVisible && Settings.Get<string>(GlassSidebarPalette.SettingKey) == (string)swatch.Tag,
                "Opening a new color did not preserve the color in use.");

            var hex = Descendants<TextBox>(editor).Single();
            var undo = Descendants<Button>(editor).Single(button => AutomationProperties.GetName(button) == "撤销更改");
            var apply = Descendants<Button>(editor).Single(button => AutomationProperties.GetName(button) == "保存并应用");
            Native.Check(apply.IsVisible && apply.ActualWidth > 0 &&
                Descendants<TextBlock>(apply).Any(label => label.IsVisible && label.Text == "保存并应用"),
                "The new color picker did not render the save and apply caption.");
            void Apply() => apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var hue = Descendants<TrackDragSlider>(picker).Single();
            var plane = Descendants<Grid>(picker).Single(grid => AutomationProperties.GetName(grid) == "饱和度和明度");
            string savedColor = Settings.Get<string>(GlassSidebarPalette.SettingKey);
            Color previousTint = Rail();
            hex.Text = "invalid";
            VisualAssetChecks.Drain();
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == savedColor, "The palette accepts invalid custom color text.");
            hue.Value = 120;
            Native.Call(typeof(GlassVisualColorPicker), "SelectPoint", picker, new Point(plane.ActualWidth, plane.ActualHeight / 4));
            // A pick is a draft: nothing is saved or applied until "保存并应用".
            VisualAssetChecks.Drain();
            Native.Check(picker.SelectedColor == Color.FromRgb(0, 191, 0) && hex.Text == "#00BF00" && apply.IsEnabled &&
                Settings.Get<string>(GlassSidebarPalette.SettingKey) == savedColor && Rail() == previousTint,
                "Picking a color saved or applied it before \"保存并应用\".");
            var panelBorder = (Border)Native.Get(editor, "_panel")!;
            VisualAssetChecks.Pump(() => plane.IsVisible && panelBorder.Opacity >= .999,
                "wait for the palette to finish unfolding");
            var gradient = new RenderTargetBitmap((int)Math.Ceiling(plane.ActualWidth), (int)Math.Ceiling(plane.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            gradient.Render(plane);
            byte[] Pixel(int x, int y)
            {
                var pixel = new byte[4];
                gradient.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                return pixel;
            }
            int left = gradient.PixelWidth / 8, right = gradient.PixelWidth * 7 / 8;
            int upper = gradient.PixelHeight / 6, lower = gradient.PixelHeight * 7 / 8;
            byte[] pale = Pixel(left, upper), saturated = Pixel(right, upper), dim = Pixel(right, lower);
            Native.Check(pale[3] == 255 && saturated[3] == 255 && dim[3] == 255 &&
                pale[2] > 170 && saturated[1] > saturated[2] + 120 && dim[1] < 50,
                $"The palette gradient pixels differ: pale {Convert.ToHexString(pale)}, hue {Convert.ToHexString(saturated)}, dark {Convert.ToHexString(dim)}.");
            Apply();
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == "#00BF00" && !apply.IsEnabled, "\"保存并应用\" did not save the picked color.");

            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(plane)!, Environment.TickCount, Key.Down) {
                RoutedEvent = Keyboard.KeyDownEvent
            };
            plane.RaiseEvent(key);
            Native.Check(key.Handled && picker.SelectedColor.G < 191 && hex.Text == GlassSidebarPalette.Hex(picker.SelectedColor),
                "The visible palette did not support keyboard brightness controls.");
            string visualColor = hex.Text;
            if (!SystemParameters.HighContrast)
            {
                var caption = Descendants<TextBlock>(editor).Single(block => block.Text == "预设");
                foreach (bool darkInk in new[] { false, true })
                {
                    setDarkInk(darkInk);
                    page.RefreshPalette();
                    VisualAssetChecks.Pump(() => caption.Foreground is SolidColorBrush brush &&
                        (darkInk ? brush.Color.R < 80 : brush.Color.R > 185), "apply the current theme to the palette");
                    var modeLabel = Descendants<TextBlock>(Mode("指定颜色")).Single(block => block.Text == "指定颜色");
                    VisualAssetChecks.Pump(() => modeLabel.Foreground is SolidColorBrush ink &&
                        (darkInk ? ink.Color.R < 80 : ink.Color.R > 185), "apply the theme to the selected mode caption");
                    Native.Check(hex.Text == visualColor, "Switching themes discarded the palette draft.");
                }
            }
            foreach (double width in new[] { 560d, 320d })
            {
                editor.Width = width;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Point controls = hex.TranslatePoint(new Point(), editor);
                Point panel = picker.TranslatePoint(new Point(), editor);
                Native.Check(width > 480 ? controls.X >= panel.X + picker.ActualWidth : controls.Y >= panel.Y + picker.ActualHeight,
                    $"Palette tools overlapped the picker at {width} DIP.");
                Native.Check(hex.Text == visualColor, "Resizing the palette lost the draft color.");
            }
            editor.ClearValue(FrameworkElement.WidthProperty);
            window.UpdateLayout();
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == "#00BF00", "A keyboard-adjusted draft was saved without \"保存并应用\".");
            Apply();
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == visualColor, "\"保存并应用\" did not save the keyboard-adjusted draft.");

            hex.Text = "#19D750";
            Native.Check(picker.SelectedColor == Color.FromRgb(25, 215, 80), "The exact color value did not move the visual picker.");
            Apply();
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == "#19D750" &&
                Settings.Get<string>(GlassSidebarColorEditor.SavedColorsSetting).Split(',').Contains("#19D750"),
                "The typed color did not save to the custom colors in its isolated setting.");
            window.UpdateLayout();
            var savedSwatch = Descendants<RadioButton>(editor).Single(item => Equals(item.Tag, "#19D750"));
            var staleEditor = new GlassSidebarColorEditor(new GlassPageResources(page), _ => { },
                use: GlassSidebarColorEditor.Use.Visualizer);
            var beforeFailure = Settings.Get<string>(GlassSidebarColorEditor.SavedColorsSetting);
            failSavedColors = true;
            try {
                Native.Check(!(bool)Native.Call(typeof(GlassSidebarColorEditor), "ChangeSaved", editor,
                    Color.FromRgb(25, 215, 80), true)! &&
                    Settings.Get<string>(GlassSidebarColorEditor.SavedColorsSetting) == beforeFailure &&
                    Descendants<RadioButton>(editor).Contains(savedSwatch), "Failed colour deletion changed the shared cache or visible row.");
            } finally { failSavedColors = false; }
            var delete = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(savedSwatch)!, Environment.TickCount, Key.Delete) {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            savedSwatch.RaiseEvent(delete);
            Native.Check(AutomationProperties.GetAcceleratorKey(savedSwatch) == "Delete" && delete.Handled &&
                Settings.Get<string>(GlassSidebarPalette.SettingKey) == "#19D750" &&
                !Settings.Get<string>(GlassSidebarColorEditor.SavedColorsSetting).Split(',').Contains("#19D750"),
                "Delete should remove only the saved swatch and keep the active tint.");
            Native.Call(typeof(GlassSidebarColorEditor), "Remember", staleEditor, Color.FromRgb(22, 57, 121));
            var afterConcurrentEdit = Settings.Get<string>(GlassSidebarColorEditor.SavedColorsSetting).Split(',');
            Native.Check(afterConcurrentEdit[0] == "#163979" && !afterConcurrentEdit.Contains("#19D750"),
                "Saving in another colour editor restored a removed swatch.");
            Native.Check(undo.IsVisible, "Changing the color did not offer to undo it.");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == previousColor && !undo.IsVisible,
                "Undo did not restore the colour from before this round of changes.");
            OpenPicker();
            hex.Text = "#19D750";
            Apply();
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == "#19D750", "The typed color did not save again.");

            var cpuRow = Descendants<GlassSettingRow>(page).Single(candidate => candidate.Title.Text == "投影与地图预览强制使用 CPU");
            var cpuToggle = Descendants<CheckBox>(cpuRow).Single();
            bool priorCpu = Settings.Get<bool>("UiPreviewForceCpu");
            try {
                foreach (bool forced in new[] { true, false }) {
                    Native.Cache("UiPreviewForceCpu", forced);
                    page.Refresh();
                    Native.Check(cpuToggle.IsChecked == forced && LauncherEntryPoint.ForceCpuPreview == forced,
                        "Workbench CPU preview setting disagrees with the renderer.");
                }
            } finally { Native.Cache("UiPreviewForceCpu", priorCpu); page.Refresh(); }

            var row = Descendants<GlassSettingRow>(page).Single(candidate => candidate.Title.Text == "染色强度");
            var slider = Descendants<Slider>(row).Single();
            var secondary = Part<GlassSurface>(view, "SecondarySurface");
            var contentCard = Descendants<GlassSurface>(page).First(surface => surface.IsAncestorOf(row));
            static Color Fill(GlassSurface surface) => ((SolidColorBrush)surface.Background).Color;
            if (!SystemParameters.HighContrast) {
                int oldOpacity = Settings.Get<int>("UiPanelOpacity");
                int oldMode = Settings.Get<int>(VisualProfiles.Key);
                try {
                    setDarkInk(true);
                    Native.Cache("UiPanelOpacity", 405);
                    Native.Cache(VisualProfiles.Key, (int)VisualProfile.Performance);
                    Refresh(window);
                    double opacity = Fill(contentCard).A / 255d * contentCard.TintOpacity * GlassMaterial.GetOpacityMultiplier(contentCard);
                    Native.Check(view.PerformanceMode && opacity is > .50 and < 1,
                        $"The existing light settings panel did not gain contrast in performance mode ({opacity:P1}).");
                    Console.WriteLine($"PASS live light performance-mode settings card opacity {opacity:P1} at 40.5%.");
                    setDarkInk(false);
                    Refresh(window);
                    VisualAssetChecks.Observe(350);
                    var darkFill = Fill(contentCard);
                    double darkOpacity = darkFill.A / 255d * contentCard.TintOpacity * GlassMaterial.GetOpacityMultiplier(contentCard);
                    Native.Check(darkFill.R < 80 && darkOpacity is > .7 and < 1 && Part<Border>(view, "PerformanceTitleBacking").IsVisible,
                        $"Performance-mode dark panel opacity {darkOpacity:P1} or unprotected title.");
                    Console.WriteLine($"PASS live dark performance-mode settings card opacity {darkOpacity:P1} at 40.5%.");
                    setDarkInk(true);
                } finally {
                    Native.Cache("UiPanelOpacity", oldOpacity);
                    Native.Cache(VisualProfiles.Key, oldMode);
                    Refresh(window);
                }
            }
            slider.Value = 0;
            Refresh(window);
            Color neutral = Rail();
            Color neutralSecondary = Fill(secondary), neutralContent = Fill(contentCard);
            slider.Value = 100;
            Refresh(window);
            Color strong = Rail();
            Color tintedSecondary = Fill(secondary), tintedContent = Fill(contentCard);
            Native.Check(Settings.Get<int>(GlassSidebarPalette.StrengthKey) == 100 &&
                strong.A == neutral.A && tintedSecondary.A == neutralSecondary.A && tintedContent.A == neutralContent.A,
                "Changing tint strength did not persist at constant rail and panel alpha.");
            if (!SystemParameters.HighContrast)
            {
                var (tone, share) = view.PanelTint;
                byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * share);
                Color Tinted(Color panel) => Color.FromArgb(panel.A, Mix(panel.R, tone.R), Mix(panel.G, tone.G), Mix(panel.B, tone.B));
                Native.Check(strong.G > strong.R + 12 && strong.G > strong.B + 12 &&
                    tone.G > tone.R && tone.G > tone.B && share is > .25 and < .5 &&
                    tintedSecondary != neutralSecondary && tintedContent != neutralContent &&
                    tintedSecondary == Tinted(neutralSecondary) && tintedContent == Tinted(neutralContent),
                    "The secondary sidebar and content cards did not follow the rail's hue with a restrained panel tint.");
            }
            else
            {
                Native.Check(strong == neutral && tintedSecondary == neutralSecondary && tintedContent == neutralContent,
                    "Tint strength changed the high-contrast palette.");
            }

            Mode("主题原色").IsChecked = true;
            Refresh(window);
            Native.Check(Rail() == neutral && Fill(secondary) == neutralSecondary && Fill(contentCard) == neutralContent &&
                !picker.IsVisible && !row.IsVisible, "Theme mode must restore the neutral rail and panels and hide tint controls.");
            Mode("跟随壁纸").IsChecked = true;
            Refresh(window);
            Native.Check(Settings.Get<string>(GlassSidebarPalette.SettingKey) == GlassSidebarPalette.FollowWallpaper &&
                (SystemParameters.HighContrast || Rail() != neutral && Fill(secondary) != neutralSecondary && Fill(contentCard) != neutralContent),
                "The rail and panels did not return to the wallpaper palette.");
        }
        finally
        {
            Settings.Set(GlassSidebarPalette.SettingKey, previousColor);
            Settings.Set(GlassSidebarPalette.StrengthKey, previousStrength);
            Native.Cache(GlassSidebarColorEditor.SavedColorsSetting, previousCustomColors);
            Native.Set(settingsHost, "WriteRegistry", writeRegistry);
            previewPage((int)originalPage.Page);
            window.PageChange(originalPage, originalSubpage);
            Refresh(window);
            VisualAssetChecks.Drain();
        }
        Console.WriteLine("PASS sidebar palette: image swatches, visual and exact color inputs, draft preview, persisted strength, automatic mode, and restrained panel tint.");
    }

    // Keep the slow-fallback fixture separate. Use one decoder across at least one
    // loop of the short test clip and report lifetime peaks separately from playback.
    private static void CheckFirstFrameRecovery(string path)
    {
        AppContext.SetSwitch("PCLLF.Rendering.MeasureVideo", true);
        using var release = new ManualResetEventSlim();
        int attempts = 0, frames = 0, failures = 0;
        VideoWallpaperPlayback Start(Action<bool> beforeRead) {
            Action<VideoWallpaperPlayback, Exception> fail = (_, error) => {
                failures++;
                Console.WriteLine($"OPEN failure {error.GetType().Name}");
            };
            var video = (VideoWallpaperPlayback)Activator.CreateInstance(typeof(VideoWallpaperPlayback), Native.Flags, null,
                [path, System.Windows.Threading.Dispatcher.CurrentDispatcher, false, fail, new Size(1728, 1024), beforeRead], null)!;
            video.FirstFramePresented += (_, _) => frames++;
            return video;
        }
        string Report(VideoWallpaperPlayback video) => (string)Native.Property(typeof(VideoWallpaperPlayback), "TimingReport").GetValue(video)!;
        for (int i = 0; i < 3; ++i) {
            frames = 0;
            using var normal = Start(_ => {});
            VisualAssetChecks.Pump(() => frames > 0 || failures > 0, "paired first frame", 7000);
            Native.Check(frames == 1 && failures == 0 && normal.Source.Width > 0 && normal.FrostedSource.Width > 0,
                "Normal first-frame startup failed.");
            Console.WriteLine($"OPEN normal {i} {Report(normal)}");
            normal.Dispose();
            VisualAssetChecks.Observe(180);
        }
        frames = 0;
        using (var slow = Start(software => {
            Interlocked.Increment(ref attempts);
            if (!software) release.Wait(10000);
        })) {
            try {
                VisualAssetChecks.Pump(() => frames != 0 || failures != 0, "automatic first read recovery", 7000);
                Native.Check(frames == 1 && attempts == 2 && failures == 0 && Report(slow).Contains("software=True") &&
                    slow.FrostedSource.Width > 0, "A stalled preferred reader did not recover as a single paired player.");
            } finally { release.Set(); }
            VisualAssetChecks.Observe(600);
            Native.Check(frames == 1 && failures == 0, "A late preferred reader replaced the winning frame.");
            VideoSoakChecks.CheckRecoveryWorker(slow);
            Console.WriteLine($"OPEN recovered {Report(slow)}");
        }
        frames = attempts = 0;
        release.Reset();
        using (var canceled = Start(_ => { Interlocked.Increment(ref attempts); release.Wait(6000); })) {
            try {
                VisualAssetChecks.Pump(() => Volatile.Read(ref attempts) > 0, "first read in flight", 3000);
                canceled.Dispose();
                VisualAssetChecks.Observe(1700);
            } finally { release.Set(); }
            VisualAssetChecks.Observe(150);
            Native.Check(attempts == 1 && frames == 0 && failures == 0, "Stopping during startup retried or published a stale frame.");
        }
        attempts = 0;
        release.Reset();
        using var stalled = Start(_ => { Interlocked.Increment(ref attempts); release.Wait(9000); });
        try {
            VisualAssetChecks.Pump(() => failures != 0, "both first read attempts failed", 7000);
            Native.Check(failures == 1 && attempts == 2 && frames == 0, "Expected one fallback after two bounded attempts.");
        } finally { release.Set(); }
        VisualAssetChecks.Observe(200);
        Native.Check(failures == 1 && frames == 0, "A late read published after terminal failure.");
        Console.WriteLine("PASS first frame, software recovery, cancellation and terminal timeout.");
    }

    private static void MeasureVideo(FormMain window, Image image, VideoWallpaperPlayback decoder)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        int frames = 0, blurred = 0;
        EventHandler picture = (_, _) => frames++;
        EventHandler frost = (_, _) => blurred++;
        void Sample(string stage)
        {
            process.Refresh();
            Console.WriteLine($"PLAY {stage} WS={process.WorkingSet64/1048576d:F1} private={process.PrivateMemorySize64/1048576d:F1} " +
                $"heap={GC.GetTotalMemory(false)/1048576d:F1} peak={process.PeakWorkingSet64/1048576d:F1} CPU={process.TotalProcessorTime.TotalSeconds:F2} frames={frames}/{blurred}");
        }
        Sample("enter");
        try {
            VisualAssetChecks.Pump(() => ReferenceEquals(image.Source, decoder.Source) && image.Source.Width > 0,
                "ordinary video startup", 10000);
        } catch {
            Console.WriteLine($"Video startup state: disposed={Native.Get(decoder, "_disposed")} paused={Native.Get(decoder, "_paused")} " +
                $"source={image.Source?.GetType().Name} size={decoder.Source.Width} " +
                Native.Property(typeof(VideoWallpaperPlayback), "TimingReport").GetValue(decoder));
            throw;
        }
        var frame = (BitmapSource)((ImageDrawing)((DrawingImage)decoder.Source).Drawing).ImageSource;
        Console.WriteLine($"Output {frame.PixelWidth}x{frame.PixelHeight}");
        decoder.Source.Changed += picture;
        decoder.FrostedSource.Changed += frost;
        try {
            for (int i = 1; i <= 5; i++) {
                VisualAssetChecks.Observe(2000);
                Sample($"{2*i}s");
            }
            Native.Check(frames > 30 && frames == blurred && ReferenceEquals(image.Source, decoder.Source),
                "The selected video did not keep both textures playing together.");
            decoder.SetPaused(true);
            Console.WriteLine($"VIDEO stages {Native.Property(typeof(VideoWallpaperPlayback), "TimingReport").GetValue(decoder)}");
            int held = frames;
            VisualAssetChecks.Observe(6200);
            Sample("hidden");
            Native.Check(frames == held && decoder.Source.Width > 0, "Hidden wallpaper advanced or went blank.");
            decoder.SetPaused(false);
            VisualAssetChecks.Pump(() => frames >= held + 10, "resume a retired wallpaper decoder", 6500);
            Native.Check(frames == blurred && ReferenceEquals(image.Source, decoder.Source), "Restored video lost its frost layer.");
            Sample("restored");
        } finally {
            decoder.Source.Changed -= picture;
            decoder.FrostedSource.Changed -= frost;
        }
        Native.Cache("UiGlassWallpaperPath", "");
        Refresh(window);
        VisualAssetChecks.Observe(1200);
        Sample("stop");
    }

    private static void CheckSelectedVideoWallpaper(FormMain window, GlassLauncherView view, string path)
    {
        string previous = Settings.Get<string>("UiGlassWallpaperPath");
        int previousProfile = Settings.Get<int>(VisualProfiles.Key);
        var image = Part<Image>(view, "WallpaperImage");
        bool HasColoredPalette() => view.WallpaperColors.Any(color =>
            Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) >= 14);
        try
        {
            string? soak = Environment.GetEnvironmentVariable("PCLLF_VIDEO_SOAK");
            AppContext.SetSwitch("PCLLF.Rendering.MeasureVideo", soak is "idle" or "loop" or "quick" or "matrix" ||
                Environment.GetEnvironmentVariable("PCLLF_VIDEO_STEADY") == "1");
            bool foreground = Enum.TryParse<VisualProfile>(Environment.GetEnvironmentVariable("PCLLF_VIDEO_PROFILE"), out var profile)
                && profile is VisualProfile.Quality or VisualProfile.Balanced;
            if (foreground) Native.Cache(VisualProfiles.Key, (int)profile);
            Native.Cache("UiGlassWallpaperPath", path);
            Refresh(window);
            var service = Native.Type("PCL.GlassVideoWallpaper");
            var decoder = (VideoWallpaperPlayback)Native.Field(service, "_synchronized").GetValue(null)!;
            if (foreground) {
                // Offscreen test window. Exercise the real profile as though the launcher held focus.
                GlassVideoWallpaper.SetWindowActivity(true, false);
                var rate = (int)Native.Get(decoder, "_windowRate")!;
                Native.Check(rate == VisualProfiles.VideoRate(profile, true, false, RenderCapability.Tier == 0 ||
                    RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly || UiEffects.IsCpu(window)), "Wrong foreground wallpaper rate.");
                Console.WriteLine($"PROFILE video {profile} {rate} fps");
            }
            if (soak is "idle" or "loop" or "quick") {
                VideoSoakChecks.Run(soak, decoder, image, () => {
                    Native.Cache("UiGlassWallpaperPath", previous);
                    Refresh(window);
                });
                return;
            }
            if (Environment.GetEnvironmentVariable("PCLLF_VIDEO_SWITCH") == "1") {
                for (int cycle = 1; cycle <= 3; cycle++) {
                    Native.Cache("UiGlassWallpaperPath", path);
                    Refresh(window);
                    VisualAssetChecks.Pump(() => image.Source is DrawingImage { Drawing: ImageDrawing { ImageSource: BitmapSource } },
                        "switch to playing video", 7000);
                    VisualAssetChecks.Observe(800);
                    SampleMode($"active-{cycle}");
                    Native.Cache("UiGlassWallpaperPath", previous);
                    Refresh(window);
                    VisualAssetChecks.Pump(() => image.Source is BitmapSource && Native.Field(service, "_synchronized").GetValue(null) == null &&
                        Native.Field(service, "_player").GetValue(null) == null, "stop both players on static replacement");
                    VisualAssetChecks.Observe(4500);
                    SampleMode($"static-{cycle}");
                }
                return;
            }
            if (Environment.GetEnvironmentVariable("PCLLF_VIDEO_STEADY") == "1") {
                MeasureVideo(window, image, decoder);
                return;
            }
            var compatibilityClock = System.Diagnostics.Stopwatch.StartNew();
            // Delay only the first paired frame; the shell remains visible and its startup timeout still runs.
            decoder.SetPaused(true);
            VisualAssetChecks.Pump(() => image.Source is DrawingImage { Drawing: VideoDrawing { Player.HasVideo: true } },
                "show the temporary wallpaper while the paired decoder is delayed", 10000);
            double opened = compatibilityClock.Elapsed.TotalMilliseconds;
            var native = (VideoDrawing)((DrawingImage)image.Source).Drawing;
            VisualAssetChecks.Pump(() => native.Player.Position > TimeSpan.FromMilliseconds(80), "temporary video advances");
            VisualAssetChecks.Pump(HasColoredPalette, "extract a colored palette using the compatible video player");
            if (soak == "matrix") VideoSoakChecks.MeasureCompatible(native.Player, compatibilityClock, opened);
            var compatiblePalette = view.WallpaperColors;
            var material = (DrawingImage)GlassMaterial.GetWallpaperSource(view)!;
            var brush = (VisualBrush)((GeometryDrawing)material.Drawing).Brush;
            var plane = (DrawingVisual)VisualTreeHelper.GetChild(brush.Visual, 0);
            var tiles = (ImageBrush)((GeometryDrawing)plane.Drawing.Children[0]).Brush;
            Native.Check(ReferenceEquals(tiles.ImageSource, image.Source) && plane.Effect is System.Windows.Media.Effects.BlurEffect,
                "Temporary glass and wallpaper did not share the live video drawing.");
            if (UiEffects.Available) {
                int previousBackend = UiEffects.GetBackend(window);
                try {
                    var live = (LiveVideoFrost)Native.Field(service, "_mediaFrost").GetValue(null)!;
                    foreach (int backend in new[] { 1, 2, 1 }) {
                        UiEffects.SetBackend(window, backend);
                        live.SetViewport(1280, 720, false, 0, window);
                        if (backend == 2) {
                            VisualAssetChecks.Pump(() => ((GeometryDrawing)material.Drawing).Brush is ImageBrush { ImageSource: WriteableBitmap },
                                "CPU fallback samples only the compatible player's small texture", 3500);
                            var cpu = (WriteableBitmap)((ImageBrush)((GeometryDrawing)material.Drawing).Brush).ImageSource;
                            Native.Check(cpu.PixelWidth <= 320 && cpu.PixelHeight <= 240 && plane.Effect == null,
                                "The compatible CPU material kept a GPU blur or a full-size surface.");
                            var sampler = Native.Get(live, "_cpu");
                            live.SetViewport(1112, 682, false, 4, window);
                            Native.Check(ReferenceEquals(Native.Get(live, "_cpu"), sampler) &&
                                ((ImageBrush)((GeometryDrawing)material.Drawing).Brush).ImageSource == cpu,
                                "Resizing the compatible viewport discarded a valid CPU frame.");
                            Console.WriteLine($"PASS compatible CPU material {cpu.PixelWidth}x{cpu.PixelHeight}, no custom or WPF blur.");
                        }
                        Native.Check((plane.Effect?.GetType().Name == "SceneBlurEffect") == UiEffects.CanUseShader(window) &&
                            ReferenceEquals(tiles.ImageSource, image.Source), "Live video lost its player while changing the frost backend.");
                    }
                    Console.WriteLine("PASS live video HLSL/CPU handoff uses one unchanged video drawing.");
                } finally { UiEffects.SetBackend(window, previousBackend); }
            }
            decoder.SetPaused(false);
            VisualAssetChecks.Pump(() => ReferenceEquals(image.Source, decoder.Source) &&
                ReferenceEquals(GlassMaterial.GetWallpaperSource(view), decoder.FrostedSource) &&
                Native.Field(service, "_player").GetValue(null) is null,
                "the paired decoder did not reclaim both layers after a slow start", 10000);
            VisualAssetChecks.Pump(() => HasColoredPalette() && !ReferenceEquals(view.WallpaperColors, compatiblePalette),
                "extract a first-frame palette from paired video playback");
            var output = (BitmapSource)((ImageDrawing)((DrawingImage)decoder.Source).Drawing).ImageSource;
            Native.Check(Math.Max(output.PixelWidth, output.PixelHeight) <= 1920 &&
                Math.Min(output.PixelWidth, output.PixelHeight) <= 1080, "Video exceeded the Full HD wallpaper limit.");
            Console.WriteLine($"WALLPAPER actual synchronized output {output.PixelWidth}x{output.PixelHeight}");
            var videoPalette = view.WallpaperColors;
            bool sharp = false, frost = false;
            int paired = 0, mismatched = 0;
            EventHandler onSharp = (_, _) => sharp = true;
            EventHandler onFrost = (_, _) => frost = true;
            EventHandler rendering = (_, _) => {
                if (sharp && frost) paired++;
                if (sharp != frost) mismatched++;
                sharp = frost = false;
            };
            decoder.Source.Changed += onSharp;
            decoder.FrostedSource.Changed += onFrost;
            CompositionTarget.Rendering += rendering;
            try { VisualAssetChecks.Observe(2000); }
            finally {
                CompositionTarget.Rendering -= rendering;
                decoder.Source.Changed -= onSharp;
                decoder.FrostedSource.Changed -= onFrost;
            }
            Native.Check(paired >= 5 && mismatched == 0, $"Wallpaper and glass updated out of step: {paired} paired, {mismatched} unmatched.");
            Native.Check(ReferenceEquals(view.WallpaperColors, videoPalette), "Playing video continually rebuilt the sidebar palette.");
            Console.WriteLine($"PASS slow video startup handed back to paired playback: {paired} paired render ticks in 2s, {mismatched} unmatched.");
            void SampleMode(string label) {
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                Console.WriteLine($"VIDEO {label} WS={proc.WorkingSet64/1048576d:F1} private={proc.PrivateMemorySize64/1048576d:F1} heap={GC.GetTotalMemory(false)/1048576d:F1} MiB");
            }
            if (soak == "matrix") VideoSoakChecks.Matrix(window, view, image, decoder);
            SampleMode("playing");
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation && Environment.GetEnvironmentVariable("PCLLF_CLOSE_REPLAY") == "1") {
                int closed = 0, changes = 0;
                var marker = new SolidColorBrush(Color.FromArgb(130, 211, 90, 13));
                marker.Freeze();
                var extra = new Border { OpacityMask = marker, IsHitTestVisible = false };
                var shell = Native.Get(window, "glassShell")!;
                var root = (Grid)Native.Get(shell, "_root")!;
                root.Children.Add(extra);
                decoder.Source.Changed += Changed;
                void Changed(object? s, EventArgs args) => ++changes;
                try {
                    Native.Check(view.BeginFarewell(() => closed++), "Could not start a cancellable video close.");
                    Native.Check((bool)Native.Get(decoder, "_paused")!, "Video continued producing during farewell.");
                    VisualAssetChecks.Observe(120);
                    Native.Check(changes == 0 && !ReferenceEquals(extra.OpacityMask, marker), "Close failed to hold the frame/mask.");
                    view.CancelFarewell();
                    VisualAssetChecks.Pump(() => changes > 0, "video after cancelled farewell");
                    Native.Check(!view.IsClosing && view.IsHitTestVisible && closed == 0 && ReferenceEquals(extra.OpacityMask, marker),
                        "Cancelled farewell lost a layer or invoked the completion.");
                    Console.WriteLine("PASS close retained the video and restored the original mask and playback on cancellation.");
                } finally {
                    decoder.Source.Changed -= Changed;
                    root.Children.Remove(extra);
                }
            }
            int priorMode = Settings.Get<int>(VisualProfiles.Key);
            try {
                Native.Cache(VisualProfiles.Key, (int)VisualProfile.Performance);
                Refresh(window);
                VisualAssetChecks.Pump(() => image.Source is BitmapSource { PixelWidth: > 0 } &&
                    Native.Field(service, "_synchronized").GetValue(null) == null, "still video frame and no decoder");
                VisualAssetChecks.Observe(3800);
                SampleMode("performance");
                Native.Check(decoder.Source.Width == 0 || decoder.Source is DrawingImage { Drawing: ImageDrawing { ImageSource: null } },
                    "The outgoing video decoder held its image.");
            } finally {
                Native.Cache(VisualProfiles.Key, priorMode);
                Refresh(window);
            }
            VisualAssetChecks.Pump(() => Native.Field(service, "_synchronized").GetValue(null) is VideoWallpaperPlayback resumed &&
                ReferenceEquals(image.Source, resumed.Source) && image.Source.Width > 0, "resume video after performance mode", 10000);
            decoder = (VideoWallpaperPlayback)Native.Field(service, "_synchronized").GetValue(null)!;
            SampleMode("resumed");
            Native.Cache("UiGlassWallpaperPath", Path.Combine(ModBase.PathTemp, "unavailable-wallpaper-fixture.png"));
            Refresh(window);
            Native.Check(ReferenceEquals(image.Source, decoder.Source) &&
                         ReferenceEquals(Native.Field(service, "_synchronized").GetValue(null), decoder),
                "A missing selection stopped the visible video wallpaper before a replacement was available.");
            Native.Cache("UiGlassWallpaperPath", "");
            Refresh(window);
            Native.Check(decoder.Source is DrawingImage { Drawing: ImageDrawing { ImageSource: null } } &&
                         decoder.FrostedSource is DrawingImage { Drawing: ImageDrawing { ImageSource: null } },
                "The stopped player kept a decoded texture attached to a drawing.");
        }
        finally
        {
            Native.Cache("UiGlassWallpaperPath", previous);
            Native.Cache(VisualProfiles.Key, previousProfile);
            Refresh(window);
        }
    }

    private static void CheckStaticSidebarRefresh(FormMain window, GlassLauncherView view, object integration)
    {
        var refresh = Native.Method(integration.GetType(), "RefreshNavigation").CreateDelegate<Action>(integration);
        var sidebar = Part<StackPanel>(view, "SidebarPanel");
        bool HasRow(string label) => Descendants<Button>(sidebar).Any(button => AutomationProperties.GetName(button) == label);
        var selection = Native.Property(typeof(FormMain), "GlassSettingsSubPage");
        bool previousPack = Settings.Get<bool>(ModModpackMode.SettingKey);
        bool previousExport = Settings.Get<bool>(ModModpackMode.ExportMarkerKey);
        try {
            Native.Cache(ModModpackMode.ExportMarkerKey, true);
            Native.Cache(ModModpackMode.SettingKey, false);
            window.PageCurrent = FormMain.PageType.Setup;
            selection.SetValue(window, FormMain.PageSubType.SetupLaunch);
            refresh();
            Native.Check(HasRow("个性化"), "The regular settings sidebar did not mount.");
            var header = Native.Method(integration.GetType(), "RefreshHeaderVisibility").CreateDelegate<Action>(integration);
            var link = Part<Button>(view, "NavLink");
            var favorites = Part<Button>(view, "NavFavorites");
            var keys = new[] { "UiHiddenPageLink", "UiHiddenSetupJava", "UiHiddenOtherAgent", "UiHiddenFunctionSelect" };
            bool previousForce = LauncherAppearanceSettings.HiddenForceShow;
            var saved = keys.ToDictionary(key => key, key => Settings.Get<bool>(key));
            void F12() {
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.F12) {
                    RoutedEvent = Keyboard.KeyDownEvent
                };
                window.RaiseEvent(key);
                Native.Check(key.Handled, "The modern shell did not handle F12.");
                refresh(); header();
            }
            try {
                foreach (var key in keys) Native.Cache(key, true);
                LauncherAppearanceSettings.HiddenForceShow = false;
                LauncherAppearanceSettings.HiddenRefresh();
                refresh(); header();
                Native.Check(link.Visibility == Visibility.Collapsed && favorites.Visibility == Visibility.Visible &&
                    !HasRow("Java") && !FormMain.ShowMorePage(FormMain.PageSubType.OtherAgent) &&
                    Part<Grid>(view, "PrimaryActions").Visibility == Visibility.Collapsed,
                    "Modern visibility controls did not affect the selected pages and launch actions.");
                F12();
                Native.Check(link.Visibility == Visibility.Visible && HasRow("Java") &&
                    FormMain.ShowMorePage(FormMain.PageSubType.OtherAgent) && Settings.Get<bool>("UiHiddenPageLink"),
                    "F12 did not temporarily reveal hidden entries without overwriting preferences.");
                F12();
                Native.Check(link.Visibility == Visibility.Collapsed && !HasRow("Java"), "Second F12 did not restore visibility.");
                Console.WriteLine("PASS visibility preferences and F12 round trip.");
            } finally {
                foreach (var pair in saved) Native.Cache(pair.Key, pair.Value);
                LauncherAppearanceSettings.HiddenForceShow = previousForce;
                LauncherAppearanceSettings.HiddenRefresh();
                refresh(); header();
            }
            int selected = (int)Native.Get(view, "_sidebarSelectedIndex")!;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 300; i++) refresh();
            long steadyBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 300; i++) GC.KeepAlive(GlassSettingsSidebar.Build(window));
            long buildBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Native.Check(steadyBytes < buildBytes / 2,
                $"Steady sidebar refresh allocated {steadyBytes} bytes vs {buildBytes} for the row builder alone.");
            Console.WriteLine($"300 static settings sidebar refreshes: {steadyBytes} B; 300 uncached row builds alone: {buildBytes} B.");

            var javaButton = Descendants<Button>(sidebar).Single(b => AutomationProperties.GetName(b) == "Java");
            selection.SetValue(window, FormMain.PageSubType.SetupJava);
            refresh();
            Native.Check((int)Native.Get(view, "_sidebarSelectedIndex")! != selected, "Subpage selection was cached across settings pages.");
            Native.Check(Descendants<Button>(sidebar).Contains(javaButton) &&
                sidebar.Children.OfType<Grid>().Single(row => Equals(row.Tag, "SidebarSelectedRow")).Children.Contains(javaButton),
                "Selection must move without recreating unchanged sidebar controls.");
            Native.Cache(ModModpackMode.SettingKey, true);
            refresh();
            Native.Check(!HasRow("个性化") && HasRow("启动器"), "Pack mode did not rebuild settings commands.");
            Native.Cache(ModModpackMode.SettingKey, false);
            window.PageCurrent = FormMain.PageType.Download;
            refresh();
            Native.Check(HasRow("原版游戏"), "The downloads sidebar was not rebuilt.");
            window.PageCurrent = FormMain.PageType.Favorites;
            refresh();
            Native.Check(HasRow("Mod") && !HasRow("原版游戏"), "Favorites reused the downloads commands.");
            var browser = (GlassResourceBrowserPage)Native.Get(integration, "_favoritesBrowser")!;
            var folders = browser.FavoriteFolderBar;
            var picker = Descendants<ComboBox>(sidebar).Single(box => box.Name == "FavoriteFolders");
            Native.Check(ReferenceEquals(sidebar.Children[0], folders) && HasRow("新建收藏夹") && HasRow("管理收藏夹") &&
                !Descendants<ComboBox>(browser).Contains(picker), "Folder tools must be above the sidebar categories only.");
            window.PageCurrent = FormMain.PageType.Launch;
            refresh();
            Native.Check(!HasRow("Mod") && folders.Parent is null, "Leaving a static sidebar retained its rows.");
            window.PageCurrent = FormMain.PageType.Favorites;
            refresh();
            Native.Check(HasRow("Mod") && !HasRow("原版游戏") && ReferenceEquals(sidebar.Children[0], folders),
                "Returning from another route failed to restore favorites.");
            Console.WriteLine("PASS favorite folder picker and actions mount only in the favorites sidebar and survive navigation.");
            int invoked = 0;
            GlassSidebarItem Item(int revision) => new() {
                Label = "Test", IsSelected = revision == 2,
                Invoked = () => invoked = revision,
                Actions = [new GlassSidebarAction { ToolTip = "Refresh", Invoked = () => invoked += revision * 10 }]
            };
            view.SetSidebar([Item(1)]);
            var buttons = Descendants<Button>(sidebar).ToArray();
            view.SetSidebar([Item(2)]);
            Native.Check(buttons.Length == 2 && Descendants<Button>(sidebar).SequenceEqual(buttons),
                "Unchanged navigation buttons were rebuilt.");
            foreach (var button in buttons) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(invoked == 22, "Sidebar reused a previous row or accessory callback.");
        } finally {
            Native.Cache(ModModpackMode.SettingKey, previousPack);
            Native.Cache(ModModpackMode.ExportMarkerKey, previousExport);
        }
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

    private static void CheckOnboardingTour(FormMain window, GlassLauncherView view, object integration)
    {
        string[] keys = [OnboardingBackend.OnboardingStepSetting, OnboardingBackend.OnboardingTourSetting];
        var saved = keys.Select(key =>
        {
            var cache = Settings.Entries[key].ValueCache;
            cache.TryGetValue("", out var value);
            return (Cache: cache, Value: value);
        }).ToArray();
        object settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        object host = Native.Get(settings, "host")!;
        var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
        var originalPage = window.PageCurrent;
        var originalSubpage = window.PageCurrentSub;
        try
        {
            Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) =>
            {
                if (!keys.Contains(key, StringComparer.Ordinal)) write(path, key, value);
            }));
            foreach (string key in keys) Native.Cache(key, 0);
            new OnboardingBackend().SaveProgress(new OnboardingProgress(OnboardingStep.Tour, 0));
            var flow = GlassOnboardingFlow.Create(window, view);
            Native.Set(integration, "_onboarding", flow);
            flow!.OnInterfaceShown();
            window.UpdateLayout();
            window.UpdateLayout();
            int[] order = NeuroSceneOptions.Enabled ? [0, 8, 1, 2, 3, 4, 5, 9, 6, 7] : [0, 8, 1, 2, 3, 4, 5, 6, 7];
            var stops = (Array)Native.Property(flow.GetType(), "Stops").GetValue(flow)!;
            Native.Check(stops.Cast<object>().Select(s => (int)Native.Property(s.GetType(), "SavedIndex").GetValue(s)!)
                .SequenceEqual(order), "Guide order changed an existing saved stop or misplaced Neuro Music.");
            Native.Check(new OnboardingBackend().ReadProgress().Step == OnboardingStep.Tour &&
                Descendants<TextBlock>(view).Any(text => text.Text == $"熟悉界面 · 1 / {order.Length}"),
                "The saved tour must resume directly.");
            var tour = Native.Get(integration, "_onboarding")!;
            var layer = (Grid)Native.Get(tour, "_tourLayer")!;
            var forward = (Button)Native.Get(tour, "_cardNext")!;
            forward.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var plus = Part<Button>(view, "ExpandButton");
            Rect bounds = plus.TransformToVisual(layer).TransformBounds(new Rect(plus.RenderSize));
            bounds.Inflate(8, 8);
            VisualAssetChecks.Pump(() => Native.Get(tour, "_hole") is Rect hole && !hole.IsEmpty &&
                Math.Abs(hole.Left - bounds.Left) < 2 && Math.Abs(hole.Top - bounds.Top) < 2 &&
                Math.Abs(hole.Width - bounds.Width) < 2 && Math.Abs(hole.Height - bounds.Height) < 2,
                "the second tour spotlight reaches the launch-options button");
            Native.Check(Descendants<TextBlock>(layer).Any(text => text.Text == $"熟悉界面 · 2 / {order.Length}") &&
                Descendants<TextBlock>(layer).Any(text => text.Text == "更多启动选项") &&
                ((Panel)Native.Get(tour, "_cardDots")!).Children.Count == order.Length &&
                new OnboardingBackend().ReadProgress().TourIndex == 8, "Launch options lost their title, progress or saved position.");
            forward.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(new OnboardingBackend().ReadProgress().TourIndex == 1, "The instance selector lost its old saved ID.");
            ((Button)Native.Get(tour, "_cardBack")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(new OnboardingBackend().ReadProgress().TourIndex == 8, "Back did not return to launch options.");
            Native.Call(tour.GetType(), "StartTour", tour, 7);
            Native.Check(Descendants<TextBlock>(layer).Any(text => text.Text == $"熟悉界面 · {order.Length} / {order.Length}") &&
                Equals(forward.Content, "完成"), "The previous final stop must resume at the end of the tour.");
        }
        finally
        {
            (Native.Get(integration, "_onboarding") as IDisposable)?.Dispose();
            Native.Set(integration, "_onboarding", null);
            Native.Set(host, "WriteRegistry", write);
            foreach (var entry in saved) {
                if (entry.Value is null) entry.Cache.TryRemove("", out _);
                else entry.Cache[""] = entry.Value;
            }
            window.PageChange(originalPage, originalSubpage);
            Refresh(window);
            VisualAssetChecks.Drain();
        }
        Console.WriteLine("PASS resuming the workbench tour from saved progress.");
    }

    private static void Refresh(FormMain window) => Native.Call(typeof(FormMain), "RefreshGlassShell", window);
    private static void RegisterResizeGrips(FormMain window, WindowResizer resizer) {
        var shell = Native.Get(window, "glassShell")!;
        UIElement Grip(int index) => (UIElement)Native.Call(shell.GetType(), "ResizeGrip", shell, index)!;
        resizer.addResizerDown(Grip(0));
        resizer.addResizerLeft(Grip(1));
        resizer.addResizerLeftDown(Grip(2));
        resizer.addResizerLeftUp(Grip(3));
        resizer.addResizerRight(Grip(4));
        resizer.addResizerRightDown(Grip(5));
        resizer.addResizerRightUp(Grip(6));
        resizer.addResizerUp(Grip(7));
    }
    private static void CheckNativeCornerGrowth(FormMain window, WindowResizer resizer) {
        var source = (HwndSource)PresentationSource.FromVisual(window);
        var type = typeof(WindowResizer);
        void Set(string name, object? value) => Native.Field(type, name).SetValue(resizer, value);
        object Struct(string name, params (string Name, int Value)[] fields) {
            Type data = type.GetNestedType(name, BindingFlags.NonPublic)!;
            object boxed = Activator.CreateInstance(data)!;
            foreach (var (field, value) in fields) data.GetField(field)!.SetValue(boxed, value);
            return boxed;
        }
        const int growthPixels = 150;
        double width = window.Width, minimumWidth = window.MinWidth;
        try {
            // Begin inside an attainable width, even on a runner whose desktop already caps the preview window.
            double scale = source.CompositionTarget.TransformToDevice.M11;
            window.MinWidth = Math.Max(1, window.ActualWidth - (growthPixels + 16) / scale);
            window.Width = window.MinWidth;
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(GetWindowRect(source.Handle, out NativeFrameBounds before), "Could not measure the real HWND before resizing.");
            object bounds = Struct("RectangleData", ("Left", before.Left), ("Top", before.Top), ("Right", before.Right), ("Bottom", before.Bottom));
            double startWidth = window.Width;
            Set("initialBounds", bounds);
            Set("currentBounds", bounds);
            Set("initialCursor", Struct("PointData"));
            Set("workAreaBottom", before.Bottom);
            Set("resizeSource", source);
            Set("resizeRight", true);
            Set("resizeDown", true);
            Native.Call(type, "ResizeToCursor", resizer, Struct("PointData", ("X", growthPixels), ("Y", 100)));
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(GetWindowRect(source.Handle, out NativeFrameBounds after) && after.Left == before.Left &&
                after.Right >= before.Right + growthPixels - 1 && after.Bottom == before.Bottom && window.Width > startWidth,
                "Growing from the right corner at the work-area height limit did not increase the native and WPF window width.");
        } finally {
            Set("resizeSource", null);
            Set("resizeRight", false);
            Set("resizeDown", false);
            window.MinWidth = minimumWidth;
            window.Width = width;
            window.UpdateLayout();
        }
    }

    private static void CheckResizeGrips(FormMain window, GlassLauncherView view) {
        PropertyInfo storeProperty = typeof(UIElement).GetProperty("EventHandlersStore", Native.Flags)
            ?? throw new MissingMemberException("UIElement.EventHandlersStore");
        var shell = (GlassShellIntegration)Native.Get(window, "glassShell")!;
        int index = 0;
        foreach (string name in new[] { "ResizerB", "ResizerL", "ResizerLB", "ResizerLT", "ResizerR", "ResizerRB", "ResizerRT", "ResizerT" }) {
            var grip = (FrameworkElement)shell.ResizeGrip(index++);
            object store = storeProperty.GetValue(grip) ?? throw new InvalidOperationException("Resize grip has no actual routed handlers: " + name);
            var handlers = (Array?)Native.Call(store.GetType(), "GetRoutedEventHandlers", store, UIElement.MouseLeftButtonDownEvent);
            bool actual = handlers?.Cast<object>().Any(info => Native.Property(info.GetType(), "Handler").GetValue(info) is Delegate handler &&
                handler.Method.DeclaringType == typeof(WindowResizer) && handler.Method.Name == "MouseDown") == true;
            Native.Check(actual, "Actual native resize handler was not registered on " + name);
        }
        var regions = view.GetSurfaceRegions();
        Native.Check(regions.Count == 4, "Expected four surfaces (rail, body, controls, account card) for resize grip placement.");
        Rect rail = regions[0].Bounds, body = regions[1].Bounds, controls = regions[2].Bounds;
        Point right = view.TranslatePoint(new Point(body.Right - 7, (controls.Bottom + body.Bottom) / 2), window);
        Point left = view.TranslatePoint(new Point(rail.Left + 2, rail.Top + rail.Height / 2), window);
        Point top = view.TranslatePoint(new Point((body.Left + controls.Left) / 2, body.Top + 2), window);
        Point bottom = view.TranslatePoint(new Point(body.Left + body.Width / 2, body.Bottom - 2), window);
        Point topRight = view.TranslatePoint(new Point(controls.Right - 2, controls.Top + 2), window);
        Point outerRight = view.TranslatePoint(new Point(view.ActualWidth - 2, (controls.Bottom + body.Bottom) / 2), window);
        Point outerBottom = view.TranslatePoint(new Point(body.Left + body.Width / 2, view.ActualHeight - 2), window);
        Point outerCorner = view.TranslatePoint(new Point(view.ActualWidth - 2, view.ActualHeight - 2), window);
        foreach (var (point, name, grip) in new[] { (right, "ResizerR", 4), (left, "ResizerL", 1), (top, "ResizerT", 7), (bottom, "ResizerB", 0), (topRight, "ResizerRT", 6),
            (outerRight, "right frame margin", 4), (outerBottom, "bottom frame margin", 0), (outerCorner, "bottom right frame margin", 5) })
            Native.Check(ReferenceEquals(window.InputHitTest(point), shell.ResizeGrip(grip)),
                "Actual glass inner edge is not hit-testable by its original resize grip: " + name);
        var account = Part<Button>(view, "AccountButton");
        Rect avatar = account.TransformToAncestor(view).TransformBounds(new Rect(account.RenderSize));
        var avatarHit = window.InputHitTest(view.TranslatePoint(new Point(avatar.Left + 8, avatar.Bottom - 8), window)) as DependencyObject;
        Native.Check(avatarHit != null && IsDescendant(avatarHit, account), "The corner resize grip covers the login avatar.");
    }
    private static void CheckSurfaces(GlassLauncherView view) {
        GlassShellChecks.CheckChromeTargets(view, includeWindowOverlays: true);
        var regions = view.GetSurfaceRegions();
        Native.Check(regions.Count == 4 && regions.All(region => region.CornerRadius == 12) &&
            Math.Abs(regions[1].Bounds.Left - regions[0].Bounds.Right - 12) < .2,
            "The native window must match the separated rounded rail/body/controls geometry.");
        var window = (FormMain)System.Windows.Window.GetWindow(view);
        var integration = Native.Get(window, "glassShell")!;
        var controller = (GlassWindowRegionClip)Native.Get(integration, "_windowRegion")!;
        var root = (FrameworkElement)Native.Get(integration, "_root")!;
        var resizeLayer = (FrameworkElement)Native.Get(integration, "_resizeLayer")!;
        Native.Check(controller.LastRegionError == 0 && root.Clip is StreamGeometry contour &&
            ReferenceEquals(view.FindName("FrameContour"), contour) && root.OpacityMask is null &&
            Part<Border>(view, "MainSurface") is { Clip: null, OpacityMask: null } &&
            resizeLayer.Clip is null && resizeLayer.OpacityMask is null,
            "The presentation clip did not follow the painted surfaces or clipped the resize grips.");
        nint hwnd = new WindowInteropHelper(window).Handle;
        nint shape = CreateRectRgn(0, 0, 0, 0);
        Native.Check(shape != 0, "Could not allocate the independent native region observation.");
        try {
            NativeFrameBounds frame = default;
            Native.Check(GetWindowRgn(hwnd, shape) != 0 && GetWindowRect(hwnd, out frame),
                "The actual HWND has no readable separated window region.");
            bool Contains(Point point) {
                Point screen = view.PointToScreen(point);
                return PtInRegion(shape, (int)Math.Floor(screen.X - frame.Left), (int)Math.Floor(screen.Y - frame.Top));
            }
            Point gap = new((regions[0].Bounds.Right + regions[1].Bounds.Left) / 2, view.ActualHeight / 2);
            Point topStep = new((regions[1].Bounds.Left + regions[2].Bounds.Left) / 2, regions[1].Bounds.Top / 2);
            Point rightStep = new((regions[1].Bounds.Right + regions[2].Bounds.Right) / 2, (regions[2].Bounds.Bottom + regions[1].Bounds.Bottom) / 2);
            Native.Check(!Contains(gap) && !Contains(topStep) && Contains(rightStep) &&
                Contains(new Point(view.ActualWidth - 2, view.ActualHeight - 2)),
                "The actual HWND must keep the gaps open while including the right and bottom resize margins.");
            if (!view.IsRailExpanded && !view.IsRailAnimating && regions[0].Bounds.Left > 1) {
                Native.Check(!view.ReserveRailInset, "The resting blur companion still reserves the left inset.");
                foreach (double y in new[] { regions[0].Bounds.Top + 8, view.ActualHeight / 2, regions[GlassLauncherView.AccountRegionIndex].Bounds.Bottom - 8 })
                    Native.Check(!Contains(new Point(regions[0].Bounds.Left / 2, y)) && !Contains(new Point(regions[0].Bounds.Left - 1, y)),
                        $"The collapsed rail's invisible expansion space still intercepts pointer input at y={y}.");
            }
            foreach (GlassWindowRegion surface in regions) {
                Rect area = surface.Bounds;
                Native.Check(Contains(new Point(area.Left + area.Width / 2, area.Top + area.Height / 2)), "A painted workspace surface lies outside its native region.");
                foreach (Point corner in new[] { new Point(area.Left + .5, area.Top + .5), new Point(area.Right - .5, area.Top + .5), new Point(area.Left + .5, area.Bottom - .5), new Point(area.Right - .5, area.Bottom - .5) })
                    Native.Check(Contains(corner), "A one-bit native rounded region is cutting off antialiased alpha: " + corner);
            }
        } finally { DeleteObject(shape); }
        var pixels = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        pixels.Render(root);
        GlassShellChecks.CheckSurfacePixels(view, pixels, "actual window presentation and resize layers");
    }

    private static void IsolatePreviewActions(object integration, GlassLauncherView view) {
        object runtime = Native.Get(integration, "_runtime")!;
        foreach (string eventName in new[] { "StartRequested", "CancelRequested", "SelectInstanceRequested", "InstanceSettingsRequested", "AccountRequested", "RecentWorldRequested", "BackRequested", "NavigationRequested", "DependencyCheckChanged", "AutoFillChanged" }) {
            EventInfo actualEvent = typeof(GlassLauncherView).GetEvent(eventName)!;
            MethodInfo actualHandler = Native.Method(runtime.GetType(), "On" + eventName);
            actualEvent.RemoveEventHandler(view, Delegate.CreateDelegate(actualEvent.EventHandlerType!, runtime, actualHandler));
        }
    }

    private static T Part<T>(FrameworkElement element, string name) where T : class => element.FindName(name) as T ?? throw new InvalidOperationException("Actual glass window part missing: " + name);
    private static bool IsDescendant(DependencyObject element, DependencyObject ancestor) {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current)) if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }
    internal static void CheckExperimentForeground(DependencyObject root) {
        foreach (var box in Descendants<ComboBox>(root).Where(item => SettingService.GetKey(item) == "UiEffectsBackend")) {
            var selection = (ContentPresenter)box.Template.FindName("SelectionContent", box);
            var label = Descendants<TextBlock>(selection).Single();
            var color = (SolidColorBrush)box.TryFindResource("GlassPresentationText");
            Native.Check(label.Foreground is SolidColorBrush fg && fg.Color == color.Color,
                $"The selected value must follow the field palette. Actual {label.Foreground}, expected {color}.");
            Console.WriteLine($"PASS active combo foreground {color.Color}.");
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static void WriteWallpaper(string path) {
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen()) {
            context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(67, 124, 149), Color.FromRgb(234, 174, 119), 35), null, new Rect(0, 0, 1200, 800));
            for (int index = 0; index < 9; index++)
                context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), null, new Rect(index * 170 - 160, 80 + index % 3 * 150, 120, 520), 28, 28);
        }
        var bitmap = new RenderTargetBitmap(1200, 800, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
        VisualAssetChecks.Save(bitmap, path);
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowEnabled(nint hwnd);
    [StructLayout(LayoutKind.Sequential)] private struct NativeFrameBounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeFrameBounds rect);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    private static int CountDesktopBackdropWindows() {
        int count = 0;
        EnumWindows((hwnd, _) => {
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != (uint)Environment.ProcessId) return true;
            var name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString().StartsWith("PCLLF.Glass.DesktopBackdrop.", StringComparison.Ordinal)) count++;
            return true;
        }, 0);
        return count;
    }
    private delegate bool WindowVisitor(nint hwnd, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    private static long GetExtendedStyle(nint hwnd) => nint.Size == 8 ? GetWindowLongPtr(hwnd, -20).ToInt64() : GetWindowLong(hwnd, -20);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
