// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

internal sealed class GlassLanguagePage : GlassWorkspacePage
{
    internal GlassLanguagePage()
    {
        var content = new StackPanel { Margin = new Thickness(25, 16, 25, 20) };
        var scroll = GlassDialogControls.Scroll();
        scroll.Content = content;
        Child = scroll;
        AttachScroll(scroll);

        var group = GlassSettingRows.Group(content, LauncherText.Get("语言"));
        var picker = new ComboBox { Style = Theme.Style("GlassPresentationComboBox") };
        foreach (string name in new[] { "简体中文", "English" })
            picker.Items.Add(new ComboBoxItem { Content = name, Style = Theme.Style("GlassPresentationComboItem") });
        var choice = GlassSettingRows.Row(group, LauncherText.Get(LauncherLanguage.Label), LauncherText.Get(LauncherLanguage.Help), picker);

        var heading = GlassSettingRows.Heading(LauncherText.Get(LauncherLanguage.Preview));
        heading.Margin = GlassSettingRows.HeadingMargin;
        content.Children.Add(GlassSettingRows.HeadingPlate(heading));

        var welcome = Theme.Text("");
        var instruction = Theme.Note("", 13);
        var locale = new TextBlock();
        var preview = new GlassHeroCard {
            Icon = LauncherLanguage.Icon,
            TitleContent = welcome,
            Status = instruction,
            Actions = GlassHeroCard.Chip(locale, accent: true)
        }.Built();
        content.Children.Add(preview);

        group.Children.Add(LauncherLanguage.Bind(picker, choice.Description, code => {
            welcome.Text = LauncherText.Get(LauncherLanguage.Welcome, code);
            instruction.Text = LauncherText.Get(LauncherLanguage.Instruction, code);
            locale.Text = code;
            AutomationProperties.SetName(preview, welcome.Text);
        }));
    }
}
