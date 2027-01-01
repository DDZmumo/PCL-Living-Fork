// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Threading;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    internal SettingsPages(WorkspacePages pages) : base(pages) { }

    private void LanguageSettings(TextBlock welcome, TextBlock instruction, TextBlock locale, Control sample)
    {
        var token = Token;
        var picker = Combo(["简体中文", "English"], Data.Language == LauncherText.English ? "English" : "简体中文");
        var restart = AsyncBtn("立即重启", Apply, true);
        restart.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        Avalonia.Automation.AutomationProperties.SetAutomationId(restart, "Language.Restart");
        Avalonia.Automation.AutomationProperties.SetAutomationId(picker, "Language.Picker");
        int revision = 0;
        bool pending = false, syncing = false;
        Task Apply()
        {
            var selected = Data.Language;
            return TopLevel.GetTopLevel(picker) is MainWindow window
                ? window.RestartIfIdleAsync(vm, () => !token.IsCancellationRequested && picker.IsLoaded &&
                    Data.Language == selected && selected != LauncherText.Active)
                : Task.CompletedTask;
        }
        void RefreshChoice()
        {
            syncing = true;
            try { picker.SelectedIndex = Data.Language == LauncherText.English ? 1 : 0; }
            finally { syncing = false; }
            welcome.Text = LauncherText.Get("欢迎使用 PCL-LF！", Data.Language);
            instruction.Text = LauncherText.Get("选择一个游戏实例，然后点击「启动游戏」。", Data.Language);
            locale.Text = Data.Language;
            restart.Content = LauncherText.Get("立即重启", Data.Language);
            restart.IsVisible = vm.RestartLauncher != null && Data.Language != LauncherText.Active;
        }
        void Prompt()
        {
            if (!pending || picker.IsDropDownOpen) return;
            pending = false;
            int pass = revision;
            Dispatcher.UIThread.Post(async () =>
            {
                if (pass != revision || token.IsCancellationRequested || !picker.IsLoaded ||
                    Data.Language == LauncherText.Active || TopLevel.GetTopLevel(picker) is not MainWindow main) return;
                string value = Data.Language;
                string status = LauncherText.Get("语言已保存。重启启动器后生效。", value);
                if (vm.RestartLauncher == null) { vm.Notify(status); return; }
                if (await main.ShowPanelAsync(LauncherText.Get("应用界面语言", value), MessageText(status),
                    LauncherText.Get("立即重启", value), cancelLabel: LauncherText.Get("稍后重启", value), cancellation: token) &&
                    pass == revision && !token.IsCancellationRequested && Data.Language == value) await Apply();
            }, DispatcherPriority.Background);
        }
        picker.IsEnabled = !PackGuard.ProtectsSetting(LauncherText.Setting);
        picker.SelectionChanged += (_, _) =>
        {
            if (syncing || !picker.IsLoaded || picker.SelectedIndex < 0 || token.IsCancellationRequested) return;
            var code = picker.SelectedIndex == 1 ? LauncherText.English : LauncherText.Chinese;
            if (Data.Language == code) return;
            revision++;
            pending = false;
            string before = Data.Language;
            Data.Language = code;
            if (PackGuard.ProtectsSetting(LauncherText.Setting) || !vm.TrySave())
            {
                Data.Language = before;
                RefreshChoice();
                vm.Notify(LauncherText.Get("无法确认语言设置已保存，请检查启动器的写入权限后重试。"));
                return;
            }
            LauncherText.Select(code);
            RefreshChoice();
            pending = code != LauncherText.Active;
            Prompt();
        };
        picker.DropDownClosed += (_, _) => Prompt();
        RefreshChoice();
        Add(SectionBox("语言", Setting("界面语言", "仅更改启动器的显示语言，不影响 Minecraft 的语言设置。", picker),
            restart), sample);
    }
}
