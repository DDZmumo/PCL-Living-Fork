// SPDX-License-Identifier: MPL-2.0
using System.Windows;

namespace PCL;

public partial class PageSetupModpack : GlassWorkspacePage
{
    private void ViewPackPolicy(object sender, System.Windows.RoutedEventArgs args) => ShowPolicy(false);
    private void UnlockPack(object sender, System.Windows.RoutedEventArgs args) => ShowPolicy(true);

    private void ShowPolicy(bool unlock)
    {
        PackPolicySlot.Content = WorkbenchPackPolicyPanel.Shared.Restrictions(ModModpackMode.Policy,
            () => PackPolicySlot.Content = null, unlock ? ModModpackMode.ConfirmUnlock : null,
            () => ModMain.FrmMain.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI));
        PackPolicySlot.Dispatcher.InvokeAsync(() => PackPolicySlot.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool _refreshing;

    public PageSetupModpack()
    {
        InitializeComponent();
        AttachScroll(PanBack);
        AttachPlaceholder(TextSystemCache, LauncherText.Get("默认"));
        SettingService.BindNativeControls(this);
        Loaded += (_, _) => PageLoaded();
        CheckModpackMode.Checked += ModeChanged;
        CheckModpackMode.Unchecked += ModeChanged;
        TextSystemCache.TextChanged += (_, _) => {
            if (IsLoaded && !_refreshing && ModAnimation.AniControlEnabled == 0 && TextSystemCache.IsValidated)
                ModMain.Hint(LauncherText.Get("缓存文件夹将在重启启动器后生效。"), Log: false);
        };
    }

    private void PageLoaded()
    {
        _refreshing = true;
        try
        {
            PackPolicySlot.Content = null;
            LabVersion.Text = ModBase.LauncherDisplayName + " " + ModBase.VersionBaseName;
            SettingService.RefreshSettings(this);
            CheckModpackMode.IsChecked = ModModpackMode.Enabled;
            PanBack.ScrollToTop();
        }
        finally { _refreshing = false; }
    }

    private void ModeChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || _refreshing) return;
        _refreshing = true;
        try {
            if (ModModpackMode.Enabled && CheckModpackMode.IsChecked != true) {
                CheckModpackMode.IsChecked = true;
                ShowPolicy(true);
            } else ModModpackMode.Toggle(CheckModpackMode);
        }
        finally { _refreshing = false; }
    }
}
