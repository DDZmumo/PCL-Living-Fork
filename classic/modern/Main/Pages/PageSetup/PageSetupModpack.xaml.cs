using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS;

namespace PCL
{
    public partial class PageSetupModpack
    {
        private void ShowPolicy(bool unlock)
        {
            PackPolicySlot.Content = WorkbenchPackPolicyPanel.Shared.Restrictions(ModModpackMode.Policy,
                () => PackPolicySlot.Content = null, unlock ? ModModpackMode.ConfirmUnlock : null,
                () => ModMain.FrmMain.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI));
            PackPolicySlot.Dispatcher.InvokeAsync(() => PackPolicySlot.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private bool Refreshing;
        private ModpackSetupPageController<MyCheckBox> PageController;
        private ModpackSetupPageController<MyCheckBox> Controller
        {
            get
            {
                if (PageController is null)
                    PageController = new ModpackSetupPageController<MyCheckBox>(new ModpackSetupPageHost<MyCheckBox>() { Refreshing = new Func<bool>(() => Refreshing), SetRefreshing = new Action<bool>(Value => Refreshing = Value), AdjustAnimation = new Action<int>(Value => ModAnimation.AniControlEnabled += Value), Animation = new Func<int>(() => ModAnimation.AniControlEnabled), TouchTitle = TouchTitle, BrandText = LabBrand, VersionText = LabVersion, Brand = new Func<string>(() => ModBase.LauncherDisplayName), Version = new Func<string>(() => ModBase.VersionBaseName), RefreshSettings = new Action(() => SettingService.RefreshSettings(this)), Enabled = new Func<bool>(() => ModModpackMode.Enabled), SetChecked = new Action<bool>(Value => this.CheckModpackMode.Checked = Value), ScrollHome = new Action(() => this.PanBack.ScrollToHome()), Toggle = new Action<MyCheckBox, bool>((Sender, User) => ModModpackMode.Toggle(Sender, User)), HintWithoutLog = new Action<string>(Message => ModMain.Hint(Message, Log: false)) });
                return PageController;
            }
        }

        public PageSetupModpack()
        {
            __LfAttachOwnHandles();
            this.InitializeComponent();
            CardVersion.BorderChild = new LauncherUpdateCardBackground();
            ImgLauncher.Source = PageSetupUpdate.LauncherIcon();
            LabBuildStatus.Text = LauncherText.Get(ModBase.VersionBaseName == "dev_edition" ? "本机开发构建" : "当前版本");
            VersionContents.SizeChanged += (_, e) => {
                if (!e.WidthChanged) return;
                bool narrow = e.NewSize.Width < 510;
                Grid.SetRow(PolicyActions, narrow ? 1 : 0);
                Grid.SetColumn(PolicyActions, narrow ? 0 : 2);
                Grid.SetColumnSpan(PolicyActions, narrow ? 3 : 1);
                PolicyActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                PolicyActions.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness();
            };
            ModModpackMode.StylePackPanel(PackPolicySlot);
            BtnViewPackPolicy.Click += (_, _) => ShowPolicy(false);
            BtnUnlockPack.Click += (_, _) => ShowPolicy(true);
        }

        private void TouchTitle()
        {
            var Title = this.CardLauncher.MainTextBlock;
        }

        private void PageLoaded()
        {
            PackPolicySlot.Content = null;
            Controller.Loaded();
        }

        private void ModeChanged(object sender, bool User)
        {
            if (User && !Refreshing && ModModpackMode.Enabled && !CheckModpackMode.Checked) {
                CheckModpackMode.Checked = true;
                ShowPolicy(true);
                return;
            }
            Controller.ModeChanged(this.CheckModpackMode, User);
        }

        private void CacheChanged()
        {
            Controller.CacheChanged();
        }
    }
}
