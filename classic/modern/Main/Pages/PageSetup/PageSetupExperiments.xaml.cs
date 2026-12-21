// SPDX-License-Identifier: MPL-2.0
namespace PCL;

public partial class PageSetupExperiments : MyPageRight {
    public PageSetupExperiments() {
        InitializeComponent();
        // A standard build must not erase the preference saved by an experimental build.
        if (!PCLLF.Wpf.Glass.UiEffects.Available) RenderingBackend.ClearValue(SettingService.KeyProperty);
        Loaded += (_, _) => { PanBack.ScrollToTop(); RefreshOptions(); };
    }

    private void RefreshOptions() {
        ModAnimation.AniControlEnabled++;
        try { SettingService.RefreshSettings(this); }
        finally { ModAnimation.AniControlEnabled--; }
    }

    private void ConfirmLaunchExperiment(object sender, ModBase.RouteEventArgs e) {
        string key = SettingService.GetKey((MyCheckBox)sender);
        e.Handled = ModMain.MyMsgBox(PCLCS.LegacySettingsDefinitions.LaunchExperimentWarning(key),
            "启用实验性功能？", "启用", "取消", IsWarn: true) != 1;
    }

    internal void Reset() {
        SettingService.ResetSettings(this);
        RefreshOptions();
        ModMain.Hint(LauncherText.Get("已初始化实验功能设置。"), ModMain.HintType.Green);
    }
}
