// SPDX-License-Identifier: MPL-2.0
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MeloongCore;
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

    internal const string Now = "立即重启";
    internal const string Later = "稍后重启";
    internal const string SaveFailed = "无法确认语言设置已保存，请检查启动器的写入权限后重试。";
    internal const string Busy = "当前有任务或窗口尚未关闭。请等待任务完成，关闭其他窗口后再重启启动器。";

    internal static FrameworkElement Bind(ComboBox picker, TextBlock status, Action<string> renderSample,
        Action<string> save = null, Func<string, bool> confirm = null, Action restart = null)
    {
        save ??= Settings.SaveLauncherLanguage;
        confirm ??= code => ModMain.MyMsgBox(LauncherText.Get(Restart, code), LauncherText.Get("应用界面语言", code),
            LauncherText.Get(Now, code), LauncherText.Get(Later, code)) == 1;
        restart ??= () => _ = RestartAfterDialog(picker);
        AutomationProperties.SetName(picker, LauncherText.Get(Label));
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        bool syncing = false, pendingPrompt = false;
        int revision = 0;
        void RestartIfPending() {
            if (picker.IsLoaded && LauncherText.Selected != LauncherText.Active) restart();
        }
#if PCLLF_CLASSIC
        var apply = new MyButton { Height = 30, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 12, 0, 0) };
        apply.Click += (_, _) => RestartIfPending();
#else
        var apply = GlassControls.Command("", RestartIfPending, GlassControls.Tone.Primary);
        apply.Margin = new Thickness(0, 0, 0, 14);
#endif
        apply.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetAutomationId(apply, "Language.Restart");
        void Sync()
        {
            string code = LauncherText.Selected;
            syncing = true;
            try { picker.SelectedIndex = code == LauncherText.English ? 1 : 0; }
            finally { syncing = false; }
            renderSample(code);
            bool pending = code != LauncherText.Active;
            status.Text = pending ? LauncherText.Get(Restart, code) : LauncherText.Get(Help);
            string caption = LauncherText.Get(Now, code);
#if PCLLF_CLASSIC
            apply.Text = caption;
#else
            apply.Content = caption;
#endif
            AutomationProperties.SetName(apply, caption);
            apply.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
            PackPolicyPanel.ApplySetting(picker, LauncherText.Setting);
        }
        // Let the popup close first. Rapid keyboard changes and reopening the page must
        // not enqueue multiple confirmations or schedule a restart for a stale choice.
        void Prompt()
        {
            if (!pendingPrompt || picker.IsDropDownOpen) return;
            pendingPrompt = false;
            int expected = revision;
            string code = LauncherText.Selected;
            picker.Dispatcher.InvokeAsync(() => {
                if (revision != expected || !picker.IsLoaded || !picker.IsVisible || code == LauncherText.Active ||
                    code != LauncherText.Selected) return;
                if (confirm(code) && revision == expected && code == LauncherText.Selected) RestartIfPending();
            }, DispatcherPriority.ContextIdle);
        }
        Sync();
        picker.Loaded += (_, _) => Sync();
        picker.Unloaded += (_, _) => { revision++; pendingPrompt = false; };
        picker.DropDownClosed += (_, _) => Prompt();
        picker.SelectionChanged += (_, _) => {
            if (syncing || !picker.IsLoaded || picker.SelectedIndex < 0) return;
            string code = picker.SelectedIndex == 1 ? LauncherText.English : LauncherText.Chinese;
            if (code == LauncherText.Selected) return;
            revision++;
            pendingPrompt = false;
            try {
                save(code);
                LauncherText.Select(code);
            } catch (Exception error) {
                Logger.Warn(error, "保存启动器语言失败", LogBehavior.None);
                Sync();
                status.Text = LauncherText.Get(SaveFailed);
                return;
            }
            Sync();
            pendingPrompt = code != LauncherText.Active;
            Prompt();
        };
        return apply;
    }

    private static bool restarting;
    private static async Task RestartAfterDialog(ComboBox picker)
    {
        if (restarting || Window.GetWindow(picker) is not FormMain window) return;
        restarting = true;
        try {
            string selection = LauncherText.Selected;
            // A dismissed modal can still own the input layer during its exit animation.
            // Use the same game, login, install, multiplayer and file guards as shell switching.
            for (int i = 0; i < 20; i++) {
                if (!picker.IsVisible || !ReferenceEquals(ModMain.FrmMain, window) ||
                    LauncherText.Selected != selection || selection == LauncherText.Active) return;
                if (window.IsHitTestVisible && window.DescribeShellSwitchBlock() == null && !window.OwnedWindows.OfType<Window>().Any(other => other.IsVisible)) {
                    using var next = Process.Start(RestartCommand(Environment.ProcessPath, System.Reflection.Assembly.GetEntryAssembly()?.Location));
                    if (next == null) throw new InvalidOperationException("The launcher process did not start.");
                    window.EndProgram(true);
                    return;
                }
                await Task.Delay(50);
            }
            if (picker.IsVisible) ModMain.Hint(LauncherText.Get(Busy, selection), ModMain.HintType.Red, false);
        } catch (Exception error) {
            Logger.Warn(error, "重启启动器失败", LogBehavior.None);
            ModMain.Hint(LauncherText.Get("无法自动重启，请手动关闭并重新打开启动器。", LauncherText.Selected), ModMain.HintType.Red, false);
        } finally { restarting = false; }
    }

    internal static ProcessStartInfo RestartCommand(string executable, string assembly)
    {
        if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable)) throw new InvalidOperationException();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)) {
            if (string.IsNullOrEmpty(assembly) || !Path.IsPathFullyQualified(assembly)) throw new InvalidOperationException();
            start.ArgumentList.Add(assembly);
        }
        // WaitingMutex waits for the old process. Never replay launch, install or update arguments.
        start.ArgumentList.Add("--wait");
        return start;
    }
}

public partial class Settings
{
    internal static void SaveLauncherLanguage(string code)
    {
        if (PackGuard.ProtectsSetting(LauncherText.Setting)) throw new InvalidOperationException("Language is read-only.");
        Backend.SaveLanguage(code);
    }
}
