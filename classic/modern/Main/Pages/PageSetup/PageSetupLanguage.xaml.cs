// SPDX-License-Identifier: MPL-2.0
namespace PCL;

public partial class PageSetupLanguage : MyPageRight
{
    public PageSetupLanguage()
    {
        InitializeComponent();
        LauncherLanguage.Bind(Picker, Status, code => Sample.Text = LauncherText.Get(LauncherLanguage.Sample, code));
    }
}
