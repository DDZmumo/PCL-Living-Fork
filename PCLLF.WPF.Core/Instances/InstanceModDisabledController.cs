using System;
using System.Windows;
namespace PCLCS;
public sealed class InstanceModDisabledController {
    public FrameworkElement Download = null!, Version = null!;
    public Func<bool> Modpack = null!, DownloadHidden = null!, HiddenForceShow = null!, SelectShowHidden = null!;
    public Action DownloadPage = null!, LaunchPage = null!, SelectPage = null!, Resize = null!;
    public System.Windows.Controls.TextBlock? Hint;
    private bool CanInstall => !SelectShowHidden() &&
        PackGuard.CanOfferInstall(Modpack(), !DownloadHidden() || HiddenForceShow());
    private bool CanSwitch => !Modpack() || PackGuard.ReadPolicy()?.Locked(PackFeature.Switch) == false;
    public void OpenDownload() {
        if (CanInstall) DownloadPage();
    }
    public void OpenVersions() {
        if (!CanSwitch) return;
        LaunchPage();
        SelectPage();
    }
    public void Loaded() {
        bool install = CanInstall, select = CanSwitch;
        if (Hint is not null) {
            Hint.Text = "该版本未安装可用的 Mod 加载器。"
                + (install ? "\n点击「转到下载页面」，安装带有 Forge、Fabric 等加载器的版本。" : "")
                + (select ? "\n如果已经安装，请点击「版本选择」切换到对应版本。" : "")
                + (!install && !select ? "请确认整合包已完整安装。" : "");
        }
        Visibility download = install ? Visibility.Visible : Visibility.Collapsed;
        Visibility version = select ? Visibility.Visible : Visibility.Collapsed;
        if (Download.Visibility == download && Version.Visibility == version) return;
        Download.Visibility = download;
        Version.Visibility = version;
        Resize();
    }
}
