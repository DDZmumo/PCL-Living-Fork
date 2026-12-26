// SPDX-License-Identifier: MPL-2.0
#nullable enable
extern alias classic;
extern alias classicPresentation;
using ClassicTheme = classicPresentation::PCLLF.Presentation.Controls.ClassicTheme;
using ClassicFrost = classicPresentation::PCLLF.Presentation.Controls.ClassicFrost;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Wpf.Glass;
using Classic = classic::PCLLF.Classic.ClassicFrontend;
using ClassicMain = classic::PCL.ModMain;

namespace PCL;

/// <summary>One set of shared Agent views per classic window. No second launcher window or login session.</summary>
internal sealed class ClassicAgentSession(LauncherAgentChatHistoryStore history) : classic::PCLLF.Classic.IClassicAgentSession
{
    private readonly LauncherAgentChatHistoryStore _history = history;
    private GlassHomePage? _home;
    private GlassAgentSettingsPage? _settings;

    internal static void Configure()
    {
        Classic.ConfigureAgent(() => new ClassicAgentSession(new LauncherAgentChatHistoryStore(LauncherAgentConfigStore.DataDirectory)), () => GlassHomePage.AgentAvailable);
        LauncherAgentConfigStore.Changed -= Classic.NotifyAgentConfigChanged;
        LauncherAgentConfigStore.Changed += Classic.NotifyAgentConfigChanged;
    }

    internal static LauncherAgentHostBridges CreateBridges(ISystemPlatformBridge platform) =>
        Classic.CreateAgentBridges(platform, new LauncherWorldBridge());

    public FrameworkElement CreateHome(ScrollViewer original) => _home = ClassicPageStyle.Adopt(new GlassHomePage(_history, original));
    public FrameworkElement SettingsView => _settings ??= ClassicPageStyle.Adopt(new GlassAgentSettingsPage(
        () => _home?.RefreshAgentAvailability(), ClearHistoryAsync, classicStyle: true) { Margin = new Thickness(25) });
    public void OpenSettings() => _settings?.Open();
    public void OpenCrashDiagnosis(string text, ILauncherRepairSession? repair = null) => _home?.OpenCrashDiagnosis(text, repair);
    public bool IsBusy => _home?.AgentBusy == true;

    private Task ClearHistoryAsync()
    {
        if (_home != null) return _home.ClearAgentHistoryAsync();
        _history.ClearAll();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _home?.Dispose();
        _settings?.CancelModelFetch();
    }
}

internal static class ClassicPageStyle
{
    internal const double CardRadius = ClassicTheme.CardRadius;
    internal const double ControlRadius = ClassicTheme.ControlRadius;

    internal static ScrollViewer Scroll() => new classic::PCL.MyScrollViewer {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly
    };

    internal static FrameworkElement Card(UIElement body, Thickness padding, string title = "")
    {
        var card = new classic::PCL.MyCard { Title = title, UseAnimation = false };
        card.Children.Add(new Border { Child = body, Padding = padding });
        return card;
    }

    internal static T Adopt<T>(T view) where T : FrameworkElement
    {
        view.SetResourceReference(GlassMaterial.FallbackBrushProperty, "ColorBrushCard");
        // The two WPF assemblies have distinct inherited properties. Sample the same
        // wallpaper as ClassicFrost, keeping a shared blurred frame per host and radius.
        view.SetBinding(GlassMaterial.WallpaperHostProperty, new Binding {
            RelativeSource = RelativeSource.Self, Path = new PropertyPath("(0)", ClassicFrost.BackdropProperty) });
        view.SetBinding(GlassMaterial.WallpaperSourceProperty, new Binding {
            RelativeSource = RelativeSource.Self, Path = new PropertyPath("(0).(1).(2)",
                ClassicFrost.BackdropProperty, Panel.BackgroundProperty, ImageBrush.ImageSourceProperty),
            FallbackValue = null });
        GlassMaterial.SetOpacityMultiplier(view, .78);
        GlassMaterial.SetMinimumBackdropOpacity(view, .67);
        view.Resources[typeof(ClassicPageStyle)] = true;
        Classic.AdoptSharedPage(view);
        return view;
    }
}

internal static class AgentUi
{
    internal static ILauncherWorkspaceBridge CreateWorkspace() => LauncherShellSession.UsesClassic
        ? Classic.CreateAgentWorkspace() : new LauncherAgentWorkspaceBridge();

    internal static string? InstanceName => LauncherShellSession.UsesClassic
        ? Classic.AgentInstanceName : ModMinecraft.McInstanceSelected?.Name;

    internal static void OpenSettings()
    {
        if (LauncherShellSession.UsesClassic) Classic.OpenAgentSettings();
        else ModMain.FrmMain?.PageChange(FormMain.PageType.Other, FormMain.PageSubType.OtherAgent);
    }

    internal static void Hint(string text, ModMain.HintType type = ModMain.HintType.Blue)
    {
        if (LauncherShellSession.UsesClassic) ClassicMain.Hint(text, type switch {
            ModMain.HintType.Green => ClassicMain.HintType.Green,
            ModMain.HintType.Red => ClassicMain.HintType.Red,
            _ => ClassicMain.HintType.Blue
        });
        else ModMain.Hint(text, type);
    }

    internal static bool HasModalHost => LauncherShellSession.UsesClassic
        ? ClassicMain.FrmMain is { IsLoaded: true } classicMain && classicMain.FindName("PanMsg") is Panel
        : ModMain.FrmMain is { IsLoaded: true };

    internal static int MyMsgBox(string text, string title, string first, string second = "", bool IsWarn = false) =>
        LauncherShellSession.UsesClassic
            ? ClassicMain.MyMsgBox(text, title, first, second, IsWarn: IsWarn)
            : ModMain.MyMsgBox(text, title, first, second, IsWarn: IsWarn);
}
