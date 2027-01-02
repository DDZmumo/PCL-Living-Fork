using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using PCLLF.Presentation.Accounts;

namespace PCL
{
    public partial class PageLoginMs
    {
        private readonly LegacyMicrosoftLoginPage<ModLaunch.McLoginLegacy, ModLaunch.McLoginMs, ModLaunch.McLoginServer> Native;
        public PageLoginMs()
        {
            Native = CreateController(this);
            this.InitializeComponent();
        }

        private static LegacyMicrosoftLoginPage<ModLaunch.McLoginLegacy, ModLaunch.McLoginMs, ModLaunch.McLoginServer> CreateController(PageLoginMs Page)
        {
            return new LegacyMicrosoftLoginPage<ModLaunch.McLoginLegacy, ModLaunch.McLoginMs, ModLaunch.McLoginServer>(
                LoginPageRuntime.Accounts, new LegacyMicrosoftLoginView {
                    SelectedIndex = () => Page.ComboAccounts.SelectedIndex,
                    SelectIndex = value => Page.ComboAccounts.SelectedIndex = value,
                    ClearItems = () => Page.ComboAccounts.Items.Clear(),
                    AddNewAccount = () => Page.ComboAccounts.Items.Add(new MyComboBoxItem { Content = LauncherText.Get("添加新账号") }),
                    AddAccount = name => Page.AddAccount(name),
                    SelectedItem = () => Page.ComboAccounts.SelectedItem,
                    HasPresenter = () => Page.ComboAccounts.ContentPresenter is not null,
                    IsAccountItem = item => item is MyListItem,
                    IsNewAccountItem = item => item is MyComboBoxItem,
                    AccountName = item => ((MyListItem)item).Title,
                    NewAccountContent = item => ((MyComboBoxItem)item).Content,
                    SetPresenterContent = value => Page.ComboAccounts.ContentPresenter.Content = value
                });
        }

        private void AddAccount(string Name)
        {
            MyListItem Item = (MyListItem)((DataTemplate)this.FindResource("ComboBoxItemTemplateWithDelete")).LoadContent();
            Item.Title = Name;
            Item.Buttons.ElementAtOrDefault(0).Tag = Name;
            this.ComboAccounts.Items.Add(Item);
        }

        public void Reload(bool KeepInput)
        {
            Native.Reload(KeepInput);
        }

        private void ComboAccounts_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Native.SelectionChanged();
        }

        public static ModLaunch.McLoginMs GetLoginData()
        {
            lock (LauncherApplicationServices.Session.Accounts.SyncRoot)
                return CreateController(ModMain.FrmLoginMs).GetLoginData(ModMain.FrmLoginMs is not null);
        }

        public static string IsVaild(ModLaunch.McLoginMs LoginData)
        {
            return CreateController(ModMain.FrmLoginMs).IsVaild(LoginData);
        }

        public string IsVaild()
        {
            return IsVaild(GetLoginData());
        }

        private void BtnLogin_Click(object sender, EventArgs e) => StartLogin(null);

        internal async void StartLogin(Action succeeded)
        {
            if (!BtnLogin.IsEnabled || LauncherApplicationServices.IsAccountOperationActive()) return;
            var picker = InstanceLogin.Picking;
            try {
                var input = GetLoginData();
                if (picker != null) input.Picker = new(picker);
                if (!ModLaunch.TryStartMicrosoft(input, out var login) || picker == null) return;
                if (await login && picker.Current) succeeded?.Invoke();
            } catch (OperationCanceledException) { }
            catch (Exception error) { MicrosoftLoginDialog.Report(error); }
        }
    }
}
