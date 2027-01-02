// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages
{
    private void BundleSettings(DesktopBundle bundle)
    {
        var token = Token;
        var items = new List<Control> { Text($"{bundle.Name} · {bundle.Version}", 14, true),
            Hint(!bundle.Restricted ? "使用独立的随包配置。" : bundle.Enabled ? "作者权限已生效。" :
                bundle.PermanentlyUnlocked ? "此配置的限制已永久解除。" : "限制已临时解除，重启时恢复。") };
        if (!bundle.Prepared) items.Add(AsyncBtn("准备随包实例", vm.PrepareBundleAsync));
        if (bundle.ReadRules() is { } policy)
        {
            items.Add(Hint(PackPolicyText.Summary(policy)));
            if (bundle.Enabled) items.Add(AsyncBtn("本次运行解除限制", () => vm.ReleaseBundle(false, token)));
            if (!bundle.PermanentlyUnlocked) items.Add(AsyncBtn("永久解除此包限制", () => vm.ReleaseBundle(true, token)));
        }
        Add(SectionBox(bundle.Restricted ? "整合包模式" : "随包启动器", items.ToArray()));
    }
}
