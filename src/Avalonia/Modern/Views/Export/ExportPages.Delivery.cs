// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal static class PackPolicyText
{
    internal static string Label(PackAccess value) => value switch
    {
        PackAccess.Allow => "允许", PackAccess.Warn => "操作前提示", PackAccess.ReadOnly => "只读",
        PackAccess.Disabled => "禁用", PackAccess.Hidden => "隐藏", PackAccess.Preview => "仅预览",
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    internal static string Summary(ModpackPolicy policy) => string.Join('\n',
        ModpackPolicy.Rules.GroupBy(rule => rule.Group).Select(group =>
            group.Key + " · " + string.Join("，", group.Select(rule => $"{rule.Title}（{Label(policy[rule.Feature])}）"))))
        + (policy.CanApply && policy.UpdateProtected ? "\n允许确认后的整包更新替换受保护内容。" : "");
}

internal sealed partial class ExportPages
{
    private sealed record DeliveryEditor(Control Panel, ComboBox Mode, Func<string?> Rules, Action<ExportOptions> Load)
    {
        public ExportDelivery Delivery => (ExportDelivery)Mode.SelectedIndex;
    }

    private DeliveryEditor CreateDeliveryEditor(ComboBox format)
    {
        var source = ExportCatalog.DistributionSummary();
        var mode = Combo(["仅整合包", "附带启动器", "整合包模式"]);
        AutomationProperties.SetName(mode, "导出方式");
        var note = Hint("");
        var choices = Lines(6);
        var preview = Hint("");
        var update = new CheckBox { Content = "允许确认后的整包更新替换受保护内容" };
        var editors = new Dictionary<PackFeature, ComboBox>();
        var policy = new ModpackPolicy();
        bool loading = false;
        void Reflect()
        {
            if (loading) return;
            update.IsEnabled = policy.CanApply;
            policy.UpdateProtected = policy.CanApply && update.IsChecked == true;
            preview.Text = PackPolicyText.Summary(policy);
        }
        foreach (var group in ModpackPolicy.Rules.GroupBy(x => x.Group))
        {
            choices.Children.Add(Text(group.Key, 13, true));
            foreach (var rule in group)
            {
                var picker = Combo(rule.Choices.Select(PackPolicyText.Label), PackPolicyText.Label(rule.Default));
                editors.Add(rule.Feature, picker);
                AutomationProperties.SetName(picker, group.Key + " · " + rule.Title);
                picker.SelectionChanged += (_, _) =>
                {
                    if (loading || picker.SelectedIndex < 0) return;
                    policy[rule.Feature] = rule.Choices[picker.SelectedIndex];
                    Reflect();
                };
                choices.Children.Add(Pair(Text(rule.Title), picker));
            }
        }
        update.IsCheckedChanged += (_, _) => Reflect();
        choices.Children.Add(update);
        choices.IsVisible = false;
        void SetRights(ModpackPolicy next)
        {
            loading = true;
            try
            {
                policy = next;
                foreach (var rule in ModpackPolicy.Rules)
                    editors[rule.Feature].SelectedItem = PackPolicyText.Label(next[rule.Feature]);
                update.IsChecked = next.UpdateProtected;
            }
            finally { loading = false; }
            Reflect();
        }
        var toggle = Btn("自定义权限", () => Reveal(choices, !choices.IsVisible));
        var reset = Btn("恢复推荐权限", () => SetRights(new()));
        var restricted = Lines(8, Pair(toggle, reset), choices, Text("玩家权限预览", 13, true), preview,
            Hint("玩家可以在设置里查看或解除限制。权限用于避免误操作，无法阻止手工改动文件。"));
        void Change()
        {
            bool bundle = mode.SelectedIndex > 0;
            format.IsEnabled = !bundle;
            if (bundle) format.SelectedIndex = 1;
            note.Text = !bundle ? "使用自己的启动器导入 ZIP 或 MRPACK。" :
                source == null ? "需要 Windows 或 Linux x64 独立版，或 Apple Silicon 本地构建且未签名、无下载隔离标记的测试应用。当前仍可保存配置和导出内容包。" :
                $"{source}。整体解压 ZIP 后运行对应程序，首次确认后再下载游戏和加载器。";
            restricted.IsVisible = mode.SelectedIndex == 2;
        }
        mode.SelectionChanged += (_, _) => Change();
        Reflect();
        Change();
        var panel = Lines(8, Pair(Text("导出方式", 14, true), mode), note, restricted);
        panel.Margin = new(0, 0, 0, 12);
        return new(panel, mode, () => mode.SelectedIndex == 2 ? policy.Serialize() : null, options =>
        {
            SetRights(options.Policy == null ? new() : ModpackPolicy.Parse(options.Policy));
            mode.SelectedIndex = (int)options.Delivery;
            Change();
        });
    }
}
