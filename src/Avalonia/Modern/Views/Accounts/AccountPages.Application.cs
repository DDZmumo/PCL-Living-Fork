// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class AccountPages
{
    private string ApplicationId => MicrosoftApplication.Resolve(Data.MicrosoftClientId);

    private Control ApplicationSettings()
    {
        var id = Edit("应用程序（客户端）ID", Data.MicrosoftClientId);
        id.MaxLength = 38;
        AutomationProperties.SetAutomationId(id, "Account.ApplicationId");
        AutomationProperties.SetName(id, "Microsoft 应用程序客户端 ID");
        var page = Token;
        var apply = AsyncBtn("保存应用", async () =>
        {
            RequireIdle();
            string next = MicrosoftApplication.Normalize(id.Text);
            if (Data.MicrosoftClientId == next) return;
            string current = ApplicationId;
            bool changed = current != MicrosoftApplication.Resolve(next);
            if (changed && signedAccounts.Count > 0 && !await vm.Confirm("更换授权应用",
                "本次运行的 Microsoft 会话将退出。之前保存的授权仍与原应用绑定，可在此页单独移除。")) return;
            if (page.IsCancellationRequested || vm.CancelDeviceLogin != null) return;
            RequireIdle();
            string previous = Data.MicrosoftClientId;
            Data.MicrosoftClientId = next;
            if (!vm.TrySave()) { Data.MicrosoftClientId = previous; return; }
            if (changed)
            {
                foreach (var account in signedAccounts) vm.ForgetSession(account);
                signedAccounts.Clear();
                focusedAccount = null;
            }
            vm.Notify(next == "" ? "已改用环境变量中的应用 ID。" : "已保存 Microsoft 应用 ID。");
            vm.Redraw();
        });
        var panel = Lines(6, Hint("填写已获 Minecraft 服务授权且启用设备代码流的公共客户端 ID。留空可使用 PCL_MS_CLIENT_ID。请勿输入客户端密钥。"),
            Pair(id, apply));
        panel.IsVisible = ApplicationId.Length == 0;
        return Lines(6, Btn("配置 Microsoft 应用", () => Reveal(panel, !panel.IsVisible)), panel);
    }
}
