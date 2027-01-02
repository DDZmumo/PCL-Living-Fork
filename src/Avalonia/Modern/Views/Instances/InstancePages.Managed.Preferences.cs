// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Layout;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.SettingsPages;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private Control ManagedPreferences(ManagedView view, MmcRuntimePreferenceEditor editor, Func<bool> current, CancellationToken page)
    {
        var saved = editor.Original;
        var java = Modes(saved.Java, PackFeature.Java, "限定版本范围");
        var memory = Modes(saved.Memory, PackFeature.Memory, "手动分配");
        var jvm = Modes(saved.Jvm, PackFeature.Jvm, "自定义参数");
        var window = Modes(saved.Window, PackFeature.Arguments, "指定尺寸");
        var range = Edit("例如 [17, 22)", saved.JavaRange);
        var arguments = Edit("自定义 JVM 参数", saved.JvmArguments);
        arguments.MaxLength = 65536;
        var amount = Text("");
        var slider = new Slider { Minimum = 0, Maximum = Math.Max(57, saved.MemoryStep), Value = saved.MemoryStep,
            TickFrequency = 1, IsSnapToTickEnabled = true };
        void Ram() => amount.Text = InstanceRamPolicy.Amount(InstanceRamPolicy.Manual((int)slider.Value)) + " GiB";
        slider.ValueChanged += (_, _) => Ram();
        Ram();
        var width = Edit("宽度", saved.Width);
        var height = Edit("高度", saved.Height);
        width.Width = height.Width = 98;
        var fullscreen = new CheckBox { Content = LauncherText.Get("全屏"), IsChecked = saved.Fullscreen };
        var maximize = new CheckBox { Content = LauncherText.Get("最大化"), IsChecked = saved.Maximized, IsEnabled = !saved.Fullscreen };
        fullscreen.IsCheckedChanged += (_, _) => maximize.IsEnabled = fullscreen.IsChecked != true;
        var size = new WrapPanel();
        size.Children.AddRange([width, Text("  ×  "), height, fullscreen, maximize]);
        var allocation = Pair(slider, amount);
        var prefs = SectionBox("启动偏好",
            WithSettingDetail(Setting("Java", "整合包路径仅供参考。只使用已验证的本机 Java。", java), Custom(java, range)),
            WithSettingDetail(Setting("内存", "手动分配沿用实例设置的内存档位。", memory), Custom(memory, allocation)),
            WithSettingDetail(Setting("JVM 参数", "自定义参数会替换继承的参数。", jvm), Custom(jvm, arguments)),
            WithSettingDetail(Setting("游戏窗口", "仅对此实例生效。", window), Custom(window, size)));
        var save = AsyncBtn("保存启动偏好", async () =>
        {
            if (!current()) return;
            RequireIdle();
            var draft = new MmcRuntimeChoices((MmcPreferenceSource)java.SelectedIndex, range.Text ?? "",
                (MmcPreferenceSource)jvm.SelectedIndex, arguments.Text ?? "", (MmcPreferenceSource)memory.SelectedIndex,
                (int)slider.Value, (MmcPreferenceSource)window.SelectedIndex, width.Text ?? "", height.Text ?? "",
                fullscreen.IsChecked == true, maximize.IsChecked == true);
            if (draft == saved) { vm.Notify("启动偏好没有变化。"); return; }
            var summary = Stack(Text(LauncherText.Format("将更改「{0}」的实例启动偏好。", view.Owner.Id)),
                ManagedFact("Java", java.SelectedItem + (range.IsVisible ? " " + draft.JavaRange : "")),
                ManagedFact("内存", memory.SelectedItem + (allocation.IsVisible ? " " + amount.Text : "")),
                ManagedFact("JVM 参数", jvm.SelectedItem + (arguments.IsVisible ? " " + draft.JvmArguments : "")),
                ManagedFact("游戏窗口", window.SelectedItem + (size.IsVisible ? $" {draft.Width} × {draft.Height}" +
                    (draft.Fullscreen ? " · " + LauncherText.Get("全屏") : draft.Maximized ? " · " + LauncherText.Get("最大化") : "") : "")),
                Hint("只写入当前实例的 Setup.ini，不会启动游戏或执行整合包命令。"));
            if (!await Pages.Downloads.ResourceDialog("保存启动偏好", summary, "确认保存", page) || !current()) return;
            prefs.IsEnabled = false;
            try
            {
                await ManagedJob(view, "保存启动偏好", (_, ct) =>
                {
                    editor.Save(draft, ct);
                    return Task.CompletedTask;
                }, current);
            }
            finally { if (current()) prefs.IsEnabled = true; }
        }, true);
        save.HorizontalAlignment = HorizontalAlignment.Right;
        var commands = Stack(Caption("整合包命令", editor.PackageCommandCount == 0 ? "没有已启用的整合包命令。" :
            LauncherText.Format("共 {0} 条，启动时逐项展示。本次授权不会用于下次启动。", editor.PackageCommandCount)));
        if (editor.HasUserCommand)
            commands.Children.Add(Hint("检测到旧版实例自定义命令。为防止误执行，请先在原启动器中检查并停用该命令。"));
        if (editor.Java.Force || editor.Java.InstanceFolderOnly)
            commands.Children.Add(Hint("实例已有固定 Java 或实例目录限制。保留空白范围将维持原选择，可切换为跟随全局设置。"));
        var options = vm.Runtimes.Where(item => item.Supports(item.Major)).ToArray();
        var picker = new ComboBox { ItemsSource = options, SelectedItem = options.FirstOrDefault(j => j.Path == vm.JavaPath)
            ?? options.FirstOrDefault(), HorizontalAlignment = HorizontalAlignment.Stretch };
        var change = AsyncBtn("预览运行环境", async () =>
        {
            if (!current() || picker.SelectedItem is not JavaRuntime chosen) return;
            RequireIdle();
            var variant = await Task.Run(() => ManagedInstances.PreviewVariantAsync(view, chosen, page), page);
            if (!current() || !ReferenceEquals(picker.SelectedItem, chosen)) return;
            var environment = variant.Environment;
            var panel = Stack(Text(LauncherText.Format("将为「{0}」配置已声明的 Java 环境。", view.Owner.Id)),
                ManagedFact("当前", view.Details!.PublishedRuntime ?? "未记录"),
                ManagedFact("修改后", $"{environment.OperatingSystem} · {environment.Architecture} · Java {environment.JavaMajor}"),
                ManagedFact("Java", variant.Java.ExecutablePath), ManagedFact("SHA-256", variant.Java.ExecutableSha256),
                Hint("会先保存环境还原点，再下载并校验必要文件。完成后请手动启动游戏。"));
            if (!await Pages.Downloads.ResourceDialog("切换运行环境", panel, "确认切换", page) || !current() ||
                !ReferenceEquals(picker.SelectedItem, chosen)) return;
            int workers = Data.Parallelism;
            await ManagedJob(view, "切换运行环境", (progress, ct) => variant.AdoptAsync(workers, progress, ct), current);
        });
        change.IsEnabled = options.Length != 0 && !PackGuard.Locked(PackFeature.Java);
        return Lines(14, prefs, save, Card(commands), Card(Caption("切换运行环境", view.Details!.PublishedRuntime),
            Hint("使用已保存的启动偏好核对所选 Java。预览会运行本机 Java 版本检查。"),
            picker, Row(change, Nav("管理 Java", Route.Java))));

        static ComboBox Modes(MmcPreferenceSource selected, PackFeature feature, string custom)
        {
            var list = new[] { "跟随全局设置", "使用整合包设置", custom }.Select(LauncherText.Get).ToArray();
            var box = Combo(list, list[(int)selected]);
            box.IsEnabled = !PackGuard.Locked(feature);
            return box;
        }

        static Control Custom(ComboBox picker, Control field)
        {
            field.IsEnabled = picker.IsEnabled;
            void Update() => field.IsVisible = picker.SelectedIndex == (int)MmcPreferenceSource.Custom;
            picker.SelectionChanged += (_, _) => Update();
            Update();
            return field;
        }
    }
}
