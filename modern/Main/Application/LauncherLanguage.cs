// SPDX-License-Identifier: MPL-2.0
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using PCLCS;

namespace PCL;

/// <summary>Only explicitly marked launcher labels are localized. Bound data is left untouched.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension(string source) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => LauncherText.Get(source);
}

internal static class LauncherLanguage
{
    internal const string Icon = "M12,1 A11,11 0 1 1 12,23 A11,11 0 1 1 12,1 Z M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 Z M1,11 H23 V13 H1 Z M12,1 C5,5 5,19 12,23 C19,19 19,5 12,1 Z M12,3 C17,7 17,17 12,21 C7,17 7,7 12,3 Z";
    internal const string Label = "界面语言";
    internal const string Preview = "示例文本";
    internal const string Welcome = "欢迎使用 PCL-LF！";
    internal const string Instruction = "选择一个游戏实例，然后点击「启动游戏」。";
    internal const string Sample = Welcome + Instruction;
    internal const string Help = "仅更改启动器的显示语言，不影响 Minecraft 的语言设置。";
    internal const string Restart = "语言已保存。重启启动器后生效。";

    internal static void Bind(ComboBox picker, TextBlock status, Action<string> renderSample)
    {
        AutomationProperties.SetName(picker, LauncherText.Get(Label));
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        void PreviewSelection()
        {
            string code = LauncherText.Selected;
            renderSample(code);
            status.Text = code == LauncherText.Active ? LauncherText.Get(Help) : LauncherText.Get(Restart, code);
        }
        void Sync()
        {
            picker.SelectedIndex = LauncherText.Selected == LauncherText.English ? 1 : 0;
            PreviewSelection();
        }
        Sync();
        picker.Loaded += (_, _) => Sync();
        picker.SelectionChanged += (_, _) => {
            if (!picker.IsLoaded || picker.SelectedIndex < 0) return;
            string code = picker.SelectedIndex == 1 ? LauncherText.English : LauncherText.Chinese;
            if (code == LauncherText.Selected) return;
            Settings.Set(LauncherText.Setting, code);
            LauncherText.Select(code);
            PreviewSelection();
        };
    }
}
