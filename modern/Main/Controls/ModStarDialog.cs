// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

internal sealed class ModStarDialog : Grid
#if !PCLLF_CLASSIC
    , IGlassDialogContent
#endif
{
    public double PreferredWidth => 900;
#if PCLLF_CLASSIC
    private const bool Modern = false;
    private static ComboBox Picker() => new MyComboBox { Height = 30 };
    private static FrameworkElement Command(string text, Action click) {
        var button = new MyButton { Text = text, Height = 30, Padding = new Thickness(14, 0, 14, 0) };
        button.Click += (_, _) => click();
        return button;
    }
#else
    private const bool Modern = true;
    private static ComboBox Picker() {
        var picker = new ComboBox();
        picker.SetResourceReference(StyleProperty, "GlassPresentationComboBox");
        return picker;
    }
    private static FrameworkElement Command(string text, Action click) => GlassControls.Command(text, click);
#endif

    internal static FrameworkElement Button(ResourceProject project, IReadOnlyList<ResourceVersion> versions) {
        string title = LauncherText.Get("模组星图");
        var button = Command(title, () => ModMain.MyMsgBoxContent("", title, () => new ModStarDialog(project, versions)));
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(5, 4, 0, 8);
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, "Resource.ModStars");
        return button;
    }

    internal ModStarDialog(ResourceProject project, IReadOnlyList<ResourceVersion> versions) {
        Height = 458;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var selector = Picker();
        AutomationProperties.SetName(selector, LauncherText.Get("选择模组版本"));
        var names = versions.Select(v => v.Display ?? v.FileName ?? v.Id ?? "").ToArray();
        var duplicates = names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        selector.ItemsSource = versions.Select((v, i) => duplicates.Contains(names[i])
            ? $"{names[i]} · {v.FileName} · {v.Id}" : names[i]).ToArray();
        selector.SelectedIndex = 0;
        var note = new TextBlock { Text = LauncherText.Get("仅展示所选文件的平台前置声明，不代表本地安装状态。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10), FontSize = 12 };
        note.SetResourceReference(TextBlock.ForegroundProperty, Modern ? "GlassPresentationSecondary" : "ColorBrushGray2");
        Children.Add(new StackPanel { Children = { selector, note } });
        ModStarNetwork Build(int i) => ModStarNetwork.ForVersion(project, versions[i], id =>
            ResourceProject.Cache.TryGetValue(ResourceProjectKey.Get(project.Platform, id), out var p) ? p : null);
        var map = new ModStarMap(Build(0), Modern, Picker, Command, item => ResourceThumbnails.ReadAsync((ResourceProject)item));
        SetRow(map, 1);
        Children.Add(map);
        selector.SelectionChanged += (_, _) => {
            if (selector.SelectedIndex >= 0) map.SetNetwork(Build(selector.SelectedIndex));
        };
    }
}
