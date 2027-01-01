// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

public partial class Workbench
{
    // The shared option list follows the WPF PageSubType ids. Avalonia's enum has
    // different numbers, so map routes explicitly rather than using a numeric cast.
    private static readonly Dictionary<Route, string> VisibilityKeys = new()
    {
        [Route.Launch] = "UiHiddenSetupLaunch", [Route.Java] = "UiHiddenSetupJava",
        [Route.JavaDownload] = "UiHiddenSetupJava",
        [Route.Sync] = "UiHiddenSetupPersonal", [Route.DownloadSettings] = "UiHiddenSetupDownload",
        [Route.BackupSettings] = "UiHiddenSetupBackup", [Route.Appearance] = "UiHiddenSetupUi",
        [Route.System] = "UiHiddenSetupSystem", [Route.Language] = "UiHiddenSetupLanguage",
        [Route.Experiments] = "UiHiddenSetupExperiments", [Route.Updates] = "UiHiddenSetupUpdate",
        [Route.Agent] = "UiHiddenOtherAgent", [Route.Schematics] = "UiHiddenOtherSchematics",
        [Route.Worlds] = "UiHiddenOtherWorldExplorer", [Route.Tools] = "UiHiddenOtherTest",
        [Route.Help] = "UiHiddenOtherHelp", [Route.Logs] = "UiHiddenOtherLogs",
        [Route.Links] = "UiHiddenOtherLinks", [Route.About] = "UiHiddenOtherAbout",
        [Route.GameModify] = "UiHiddenFunctionInstanceModify"
    };

    public bool IsFeatureHidden(string key) =>
        // F12 reveals preferences but must not override the instance's update policy.
        key == "UiHiddenFunctionModUpdate" && Selected is { } game &&
            Data.Games.TryGetValue(game.Folder, out var settings) && settings.DisableModUpdates ||
        !RevealHidden && Data.HiddenFeatures?.Contains(key) == true;

    public bool IsRailHidden(int row) => row > 0 && row <= LauncherVisibility.Main.Count &&
        LauncherVisibility.PageHidden(LauncherVisibility.Main[row - 1].Key, IsFeatureHidden);

    public bool IsPageHidden(Route page) => page is not (Route.Home or Route.Detail) &&
        (IsRailHidden(Group.For(page).Row) || VisibilityKeys.TryGetValue(page, out var key) && IsFeatureHidden(key));

    public Route VisibleDestination(Route target)
    {
        if (target is Route.Home or Route.Detail || !IsPageHidden(target)) return target;
        var group = Group.For(target);
        if (IsRailHidden(group.Row)) return Route.Home;
        return group.Pages.FirstOrDefault(item => !IsPageHidden(item.Page))?.Page ?? Route.Home;
    }

    public void ToggleHiddenFeatures()
    {
        RevealHidden = !RevealHidden;
        RefreshVisibility();
        Notify(LauncherText.Get(RevealHidden ? "功能隐藏设置已暂时关闭！" : "功能隐藏设置已重新开启！"));
    }

    internal void RefreshVisibility()
    {
        if (IsPageHidden(Route.Agent)) Living = false;
        var target = VisibleDestination(Page);
        if (target == Page) Redraw();
        else Go(target);
    }
}

public sealed partial class WorkspaceHost
{
    private string? changingVisibility;

    // Keep the option marks in sync with modern/Main/Glass/GlassPersonalizationPage.
    private static string VisibilityGlyph(string key) => key switch {
        "UiHiddenPageDownload" => "M8,1.5 V10 M4.5,6.5 L8,10 11.5,6.5 M2,10 V14 H14 V10",
        "UiHiddenPageFavorites" => "M8,14 L2.5,8.5 C-1,4.2 4,0 8,4.1 C12,0 17,4.2 13.5,8.5 Z",
        "UiHiddenPageLink" => "M5.5,6 L9,2.5 A3.2,3.2 0 0 1 13.5,7 L11.8,8.7 M10.5,10 L7,13.5 A3.2,3.2 0 0 1 2.5,9 L4.2,7.3 M6,10 L10,6",
        "UiHiddenPageSetup" => "M8,1 L14,4.5 V11.5 L8,15 2,11.5 V4.5 Z M5.5,8 A2.5,2.5 0 1 0 10.5,8 A2.5,2.5 0 1 0 5.5,8",
        "UiHiddenPageOther" => "M2,8 h1 M7.5,8 h1 M13,8 h1",
        "UiHiddenSetupLaunch" => "M4,2 L14,8 4,14 Z",
        "UiHiddenSetupJava" => "M2,6 H12 V9 Q12,14 7,14 Q2,14 2,9 Z M12,7 H13 A2,2 0 0 1 13,11 H12 M5,1 V3 M9,1 V3",
        "UiHiddenSetupPersonal" => "M1.5,4 H14 L11,1 M14.5,12 H2 L5,15 M6,8 H10",
        "UiHiddenSetupDownload" => "M2,5 H14 V14 H2 Z M1,2 H15 V5 H1 Z M6,8 H10",
        "UiHiddenSetupBackup" => "M2,6 A6.2,6.2 0 1 1 2.5,11 M1.5,2.5 V6 H5 M8,4.5 V8 L11,10",
        "UiHiddenSetupUi" => "M2,10 L10.5,1.5 14.5,5.5 6,14 1.5,14.5 Z M8.5,3.5 L12.5,7.5",
        "UiHiddenSetupSystem" => "M2,4 H14 M2,12 H14 M5,2 V6 M11,10 V14",
        "UiHiddenSetupLanguage" => "M1.5,8 A6.5,6.5 0 1 1 14.5,8 A6.5,6.5 0 1 1 1.5,8 M1.5,8 H14.5 M8,1.5 Q2,8 8,14.5 Q14,8 8,1.5",
        "UiHiddenSetupExperiments" => "M5,1.5 H11 M6,2 V6 L2,13 Q2,14.5 4,14.5 H12 Q14,14.5 14,13 L10,6 V2 M4.5,9 H11.5",
        "UiHiddenSetupUpdate" => "M2,6 A6,6 0 0 1 13.5,5 L14,6 M14,2 V6 H10 M14,10 A6,6 0 0 1 2,10 M2,14 V10 H6",
        "UiHiddenOtherAgent" => "M7,1 Q7,7 1,8 Q7,9 7,15 Q8,9 14,8 Q8,7 7,1 M13,1 V5 M11,3 H15",
        "UiHiddenOtherSchematics" => "M1.5,4.5 L8,1 14.5,4.5 V11.5 L8,15 1.5,11.5 Z M1.5,4.5 L8,8 14.5,4.5 M8,8 V15",
        "UiHiddenOtherWorldExplorer" => "M1.5,3 L6,1.5 10,3 14.5,1.5 V13 L10,14.5 6,13 1.5,14.5 Z M6,1.5 V13 M10,3 V14.5",
        "UiHiddenOtherTest" => "M2,5 H14 V14 H2 Z M5,5 V2 H11 V5 M2,8.5 H14 M8,7 V10",
        "UiHiddenOtherLogs" => "M2,1.5 H14 V14.5 H2 Z M5,5 H11 M5,8 H11 M5,11 H8",
        "UiHiddenOtherLinks" => "M6,5 L8.5,2.5 A3.5,3.5 0 0 1 13.5,7.5 L11,10 M10,11 L7.5,13.5 A3.5,3.5 0 0 1 2.5,8.5 L5,6 M5.5,10.5 L10.5,5.5",
        "UiLauncherEmail" => "M1.5,3 H14.5 V13 H1.5 Z M1.5,3 L8,8.5 14.5,3",
        "UiHiddenFunctionSelect" => "M2,2 H6.5 V6.5 H2 Z M9.5,2 H14 V6.5 H9.5 Z M2,9.5 H6.5 V14 H2 Z M9.5,9.5 H14 V14 H9.5 Z",
        "UiHiddenFunctionInstanceModify" => "M9,6 A4,4 0 0 1 13,1.5 L10.5,4 12,5.5 14.5,3 A4,4 0 0 1 10,8 L4,14 A1.5,1.5 0 0 1 2,12 Z",
        "UiHiddenFunctionModUpdate" => "M2,11 V14 H14 V11 M8,11 V2 M4,6 L8,2 12,6",
        "UiHiddenFunctionHidden" => "M1,8 Q8,-2 15,8 Q8,18 1,8 Z M6,8 A2,2 0 1 0 10,8 A2,2 0 1 0 6,8",
        "UiHiddenOtherHelp" => "M1.5,8 A6.5,6.5 0 1 1 14.5,8 A6.5,6.5 0 1 1 1.5,8 M6,6 A2,2 0 1 1 9,7.7 Q8,8 8,9.5 M8,12 v.1",
        _ => "M1.5,8 A6.5,6.5 0 1 1 14.5,8 A6.5,6.5 0 1 1 1.5,8 M8,7 V11.5 M8,4.5 v.1"
    };

    private Control VisibilitySettings()
    {
        if (vm.IsFeatureHidden("UiHiddenFunctionHidden")) return new StackPanel { IsVisible = false };
        var items = Data.HiddenFeatures ??= [];
        var shortcut = Row(Chip("F12"), Hint(vm.RevealHidden ? "恢复隐藏" : "暂时显示"));
        var help = Pair(Hint("点击项目即可隐藏，再次点击恢复。"), shortcut);
        help.Margin = new Thickness(0, 13);
        var rows = Stack(help);
        rows.Spacing = 0;
        void Options(string title, IReadOnlyList<LauncherVisibility.Option> options)
        {
            var count = Hint(LauncherText.Format("已隐藏 {0} / {1}", options.Count(o => items.Contains(o.Key)), options.Count));
            var header = Pair(Text(title, 14, true), count);
            header.Margin = new Thickness(0, 12, 0, 8);
            var choices = new WrapPanel();
            foreach (var option in options)
            {
                var hidden = items.Contains(option.Key);
                var button = Btn(option.Label, () =>
                {
                    if (!items.Remove(option.Key)) items.Add(option.Key);
                    if (!vm.TrySave())
                    {
                        if (hidden) items.Add(option.Key); else items.Remove(option.Key);
                        return;
                    }
                    var offset = viewer.Offset;
                    changingVisibility = option.Key;
                    try { vm.RefreshVisibility(); }
                    finally { changingVisibility = null; }
                    if (vm.Page == Route.Appearance)
                    {
                        var active = viewer;
                        active.Loaded += (_, _) => active.Offset = offset;
                    }
                });
                StackPanel Face(bool selected)
                {
                    var glyph = Glyph(selected
                        ? "M1.5,1.5 L14.5,14.5 M6,3.5 Q11,2 15,8 Q14.4,9.3 13,10.6 M3,5 Q1.8,6.2 1,8 Q5,14.6 11,12 M6.3,6.3 A2.4,2.4 0 0 0 9.7,9.7"
                        : VisibilityGlyph(option.Key));
                    glyph.Width = glyph.Height = 16;
                    glyph.StrokeThickness = 1.35;
                    glyph.Margin = default;
                    var label = SingleLine(option.Label, 13);
                    if (selected)
                    {
                        glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("GlassOnAccent"));
                        label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("GlassOnAccent"));
                    }
                    var content = Row(glyph, label);
                    content.Spacing = 7;
                    content.Margin = new Thickness(11, 0, 12, 0);
                    return content;
                }
                var active = Surface(Face(true), "GlassAccent", 9, false);
                bool animate = changingVisibility == option.Key && AnimateSettings;
                active.Opacity = (animate ? !hidden : hidden) ? 1 : 0;
                if (animate)
                {
                    var fade = new Motion(active, active.Opacity, .22, 1, p => active.Opacity = Motion.Unit(p));
                    active.Loaded += (_, _) => fade.To(hidden ? 1 : 0, !AnimateSettings);
                }
                button.Content = new Grid { IsHitTestVisible = false, MinHeight = 32, Children = { Face(false), active } };
                button.Padding = default;
                button.CornerRadius = new CornerRadius(9);
                button.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Button.IsPressedProperty) button.Opacity = button.IsPressed ? .74 : 1;
                };
                button.Margin = new Thickness(0, 0, 8, 8);
                Avalonia.Automation.AutomationProperties.SetName(button,
                    LauncherText.Get(option.Label) + " · " + LauncherText.Get(hidden ? "已隐藏" : "显示"));
                if (option.Hint != null) ToolTip.SetTip(button, LauncherText.Get(option.Hint));
                choices.Children.Add(button);
            }
            rows.Children.Add(Divider());
            rows.Children.Add(header);
            rows.Children.Add(choices);
        }
        Options("主页面", LauncherVisibility.Main);
        Options("设置子页面", LauncherVisibility.Setup);
        Options("更多子页面", LauncherVisibility.More);
        Options("特定功能", LauncherVisibility.Features.Where(item => item.Key != "UiLauncherEmail").ToArray());
        return SectionBox(vm.RevealHidden ? "功能隐藏 · 暂时显示中" : "功能隐藏", rows);
    }
}
