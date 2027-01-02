// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLCS;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed class GlassExperimentsPage : GlassWorkspacePage {
    internal GlassExperimentsPage() {
        var content = new StackPanel { Margin = new Thickness(25, 16, 25, 20) };
        var scroll = GlassDialogControls.Scroll();
        scroll.Content = content;
        Child = scroll;
        AttachScroll(scroll);

        if (UiEffects.Available) {
            var rendering = GlassSettingRows.Group(content, LauncherText.Get("界面渲染"));
            var device = new ComboBox { Style = Theme.Style("GlassPresentationComboBox") };
            SettingService.SetKey(device, "UiEffectsBackend");
            foreach (var (id, name) in new[] { ("0", "自动"), ("1", "优先 GPU"), ("2", "强制 CPU") }) {
                var item = new ComboBoxItem { Content = LauncherText.Get(name), Style = Theme.Style("GlassPresentationComboItem") };
                SettingService.SetValue(item, id);
                device.Items.Add(item);
            }
            var row = GlassSettingRows.Row(rendering, LauncherText.Get("界面效果渲染"), UiEffects.GetStatus(this), device);
            row.ToolTip = LauncherExperiments.RenderingHelp;
            UiEffects.BindStatus(row.Description);
        }

        var launch = GlassSettingRows.Group(content, LauncherText.Get("启动性能"));
        GlassSettingRows.Row(launch, LauncherText.Get("启动流程加速"), LauncherExperiments.PrepareHelp, Experiment("LaunchFastPrepare"));
        GlassSettingRows.Row(launch, LauncherText.Get("启动性能分析"), LauncherExperiments.TimingHelp, Experiment("LaunchTiming"));
        SettingService.BindNativeControls(this);
        Loaded += (_, _) => {
            SettingService.RefreshSettings(this);
            scroll.ScrollToTop();
        };
    }

    private sealed class ExperimentalSwitch(string key) : CheckBox
    {
        protected override void OnToggle()
        {
            if (IsChecked != true && ModMain.MyMsgBox(LegacySettingsDefinitions.LaunchExperimentWarning(key),
                "启用实验性功能？", "启用", "取消", IsWarn: true) != 1) return;
            base.OnToggle();
        }
    }

    private static CheckBox Experiment(string key)
    {
        var toggle = new ExperimentalSwitch(key) {
            Style = GlassDialogControls.Style("GlassPresentationSwitch"), VerticalAlignment = VerticalAlignment.Center
        };
        SettingService.SetKey(toggle, key);
        return toggle;
    }

    internal void Reset() {
        SettingService.ResetSettings(this);
        SettingService.RefreshSettings(this);
        ModMain.Hint(LauncherText.Get("已初始化实验功能设置。"), ModMain.HintType.Green);
    }
}
