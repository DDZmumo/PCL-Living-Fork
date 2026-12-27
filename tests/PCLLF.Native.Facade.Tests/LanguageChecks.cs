// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCL;
using PCLCS;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

internal static class LanguageChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        var app = Application.Current;
        var active = LauncherText.Active;
        var selected = LauncherText.Selected;
        var priorWindow = app.MainWindow;
        try {
            LauncherText.Initialize(LauncherText.English);
            VerifyEnglishPage();
            CheckSelection();
            var normal = LauncherLanguage.RestartCommand(@"C:\Apps\A Launcher.exe", "");
            var dev = LauncherLanguage.RestartCommand(@"C:\Program Files\dotnet\dotnet.exe", @"C:\A B\LivingPCL.dll");
            Native.Check(!normal.UseShellExecute && normal.ArgumentList.SequenceEqual(new[] {"--wait"}) &&
                !dev.UseShellExecute && dev.ArgumentList.SequenceEqual(new[] { @"C:\A B\LivingPCL.dll", "--wait" }),
                "Language restart must preserve single-instance handoff and not replay arbitrary startup arguments.");
        } finally {
            LauncherText.Initialize(active);
            LauncherText.Select(selected);
            app.MainWindow = priorWindow;
        }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS English pages, placeholders, save failure, deferred restart, repeated choices and safe restart arguments.");
    }

    private static void VerifyEnglishPage()
    {
        LauncherText.Select(LauncherText.Chinese);
        var page = new GlassLanguagePage();
        var owner = Host(page);
        try {
            var button = GlassFeedbackChecks.Visuals(page).OfType<FrameworkElement>().Single(el =>
                AutomationProperties.GetAutomationId(el) == "Language.Restart");
            Native.Check(button.IsVisible && AutomationProperties.GetName(button) == "立即重启",
                "Returning to a pending language must keep the restart action.");
            var picker = GlassFeedbackChecks.Visuals(page).OfType<ComboBox>().Single();
            Native.Check(picker.SelectedIndex == 0 && AutomationProperties.GetName(picker) == "Display language",
                "Active English and pending Chinese interfered.");
        } finally { owner.Close(); VisualAssetChecks.Drain(); }
        LauncherText.Select(LauncherText.English);
        Native.Check(LauncherText.Format("可更新 {0} · 已是最新 {1} · 未确认 {2}", 3, 7, 1) ==
            "Updates 3 · Up to date 7 · Unknown 1", "The Java update summary lost its translated placeholders.");
        using var settings = new GlassPersonalizationPage(() => {}, () => {}, () => new("None", false), () => Array.Empty<Color>());
        var host = Host(settings);
        try {
            settings.Open();
            host.UpdateLayout();
            var selector = GlassFeedbackChecks.Visuals(settings).OfType<VisualProfilePicker>().Single();
            var labels = GlassFeedbackChecks.Visuals(selector).OfType<RadioButton>().Select(AutomationProperties.GetName).ToArray();
            Native.Check(labels.SequenceEqual(new[] { "Quality", "Balanced", "Performance mode" }),
                "Modern visual profile labels were not localized.");
        } finally { settings.Leave(); host.Close(); VisualAssetChecks.Drain(); }
    }

    private static Window Host(FrameworkElement view) {
        var window = new Window { Content = view, Left = -26000, Top = -26000, ShowActivated = false,
            ShowInTaskbar = false, Width = 820, Height = 620, WindowStyle = WindowStyle.None };
        window.Show();
        window.UpdateLayout();
        VisualAssetChecks.Drain();
        return window;
    }

    private static void CheckSelection() {
        LauncherText.Initialize(LauncherText.Chinese);
        var picker = new ComboBox { Items = { "简体中文", "English" } };
        var status = new TextBlock();
        int prompts = 0, restarts = 0, saves = 0;
        bool fail = false, accept = false;
        string sample = "";
        void Save(string _) { saves++; if (fail) throw new IOException("Synthetic failure"); }
        bool Prompt(string code) { prompts++; return accept && code == LauncherText.English; }
        void Preview(string code) => sample = LauncherText.Get(LauncherLanguage.Welcome, code);
        void Restart() => restarts++;
        var apply = LauncherLanguage.Bind(picker, status, Preview, Save, Prompt, Restart);
        var root = new StackPanel { Children = { picker, status, apply } };
        var window = Host(root);
        try {
            Native.Check(prompts + saves + restarts == 0 && !apply.IsVisible, "Loading a language page caused a write or prompt.");
            fail = true;
            picker.SelectedIndex = 1;
            VisualAssetChecks.Drain();
            Native.Check(saves == 1 && prompts == 0 && picker.SelectedIndex == 0 && status.Text == LauncherLanguage.SaveFailed &&
                !apply.IsVisible, "An unsuccessful language save displayed a pending or success state.");
            fail = false;
            picker.SelectedIndex = 1;
            picker.SelectedIndex = 0;
            VisualAssetChecks.Drain();
            Native.Check(!apply.IsVisible && prompts == 0 && restarts == 0, "A stale language selection prompted or restarted.");
            picker.SelectedIndex = 1;
            VisualAssetChecks.Pump(() => prompts == 1, "restart confirmation after saving");
            Native.Check(restarts == 0 && sample == "Welcome to PCL-LF!" && status.Text.Contains("Restart") && apply.IsVisible &&
                LauncherText.Selected == LauncherText.English && LauncherText.Active == LauncherText.Chinese,
                "Deferring a restart did not retain the pending choice.");
            picker.SelectedIndex = 0;
            accept = true;
            picker.SelectedIndex = 1;
            VisualAssetChecks.Pump(() => restarts == 1, "accepted language restart");
            Native.Check(prompts == 2 && saves == 6, "Repeated selection triggered duplicate confirmations.");
        } finally { window.Close(); VisualAssetChecks.Drain(); }
    }
}
