// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private enum ManagedEdit { Version, Enable, Disable, Patch, Reset }

    private Control ManagedEditor(ManagedView view, ManagedInstances.Editor editor, Func<bool> current, CancellationToken page)
    {
        ManagedComponent? selected = null;
        MmcComponentFileFact? patchFile = null;
        string? fileText = null;
        var locals = new List<MmcComponentLocalFile>();
        var libraryList = Stack();
        var target = Edit("目标文件名，例如 example.jar");
        var patch = Edit("组件 JSON 补丁");
        patch.AcceptsReturn = true;
        patch.TextWrapping = TextWrapping.NoWrap;
        patch.MinHeight = patch.Height = 210;
        patch.MaxLength = 16 << 20;
        ScrollViewer.SetVerticalScrollBarVisibility(patch, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(patch, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        var version = Edit("输入组件的精确版本号");
        var action = Combo([]);
        var kinds = new List<ManagedEdit>();
        var info = Hint("");
        var chosen = Text("", 15, true);
        var fileLabel = Hint("");
        var selectedPatch = Stack(AsyncBtn("选择本地 JSON…", async () =>
        {
            if (await Pick("选择组件 JSON 补丁", "*.json") is not { } path || !current()) return;
            var item = selected;
            var read = await Task.Run(() => MmcComponentInputs.ReadPatchFile(path, page), page);
            if (!current() || selected != item) return;
            fileText = read.Text;
            patchFile = read.Fact;
            patch.Text = read.Text;
            fileLabel.Text = path + " · SHA-256 " + read.Fact.Sha256[..12];
        }), fileLabel, patch);
        patch.TextChanged += (_, _) =>
        {
            if (fileText == null || patch.Text == fileText) return;
            patchFile = null;
            fileText = null;
            fileLabel.Text = LauncherText.Get("已改为文本编辑，将按当前内容预览。");
        };
        var edit = Card(chosen, Setting("本次修改", "每次修改一个已有组件。", action),
            info, version, selectedPatch);
        var libraries = Card(Caption("本地运行库", "只使用明确选择的原件。预览和提交前都会重新校验文件。"),
            Pair(target, AsyncBtn("添加运行库", async () =>
            {
                if (await Pick("选择本地运行库", "*.jar", "*.zip") is not { } path || !current()) return;
                var name = string.IsNullOrWhiteSpace(target.Text) ? Path.GetFileName(path) : target.Text.Trim();
                if (locals.Any(entry => entry.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("该目标文件名已在列表中。");
                var file = new MmcComponentLocalFile(name, path);
                var row = Pair(Caption(name, path), Btn("移除", () => Remove(file)));
                locals.Add(file);
                libraryList.Children.Add(row);
                target.Text = "";

                void Remove(MmcComponentLocalFile entry)
                {
                    int index = locals.IndexOf(entry);
                    if (index < 0) return;
                    locals.RemoveAt(index);
                    libraryList.Children.RemoveAt(index);
                }
            })), libraryList);
        var list = Stack();
        var tabs = Row();
        var cancel = new Button { Content = LauncherText.Get("取消预览"), IsVisible = false };
        CancellationTokenSource? previewing = null;
        cancel.Click += (_, _) => previewing?.Cancel();
        var status = Hint("");
        var body = Stack(tabs, list, edit, libraries);
        var submit = AsyncBtn("预览组件修改", Preview, true);
        list.Children.Add(ManagedComponents(editor.Components, page, Select));
        var form = Lines(12, body, Pair(status, Row(cancel, submit)));
        action.SelectionChanged += (_, _) => Describe();
        Show(0);
        return form;

        void Select(ManagedComponent item)
        {
            if (!current()) return;
            if (selected != item)
            {
                selected = item;
                chosen.Text = item.Uid + "  ·  " + item.Version;
                version.Text = item.Version ?? "";
                patchFile = null;
                fileText = null;
                fileLabel.Text = "";
                patch.Text = editor.Patches[item.Uid];
                kinds.Clear();
                kinds.Add(ManagedEdit.Version);
                if (!item.Enabled) kinds.Add(ManagedEdit.Enable);
                if (item.CanDisable) kinds.Add(ManagedEdit.Disable);
                kinds.Add(ManagedEdit.Patch);
                if (item.Overridden) kinds.Add(ManagedEdit.Reset);
                action.ItemsSource = kinds.Select(kind => LauncherText.Get(kind switch
                {
                    ManagedEdit.Enable => "启用此组件", ManagedEdit.Disable => "禁用此组件",
                    ManagedEdit.Patch => "编辑或选择组件 JSON 补丁", ManagedEdit.Reset => "恢复作者设置",
                    _ => "指定精确版本"
                })).ToArray();
                action.SelectedIndex = 0;
                Describe();
            }
            Show(1);
        }

        void Describe()
        {
            if (action.SelectedIndex < 0 || action.SelectedIndex >= kinds.Count) return;
            var kind = kinds[action.SelectedIndex];
            version.IsVisible = kind == ManagedEdit.Version;
            selectedPatch.IsVisible = kind == ManagedEdit.Patch;
            info.Text = LauncherText.Get(kind switch
            {
                ManagedEdit.Version => "预览会请求 Prism 组件元数据。指定版本将替换现有个人补丁。",
                ManagedEdit.Patch => "补丁可更改游戏入口和运行库。请检查来源和实际差异。",
                ManagedEdit.Reset => "移除该组件的全部个人覆盖，恢复作者设置。",
                _ => "预览将核对组件依赖和 Java 要求。"
            });
        }

        void Show(int section)
        {
            tabs.Children.Clear();
            var change = Tab("本次修改", section == 1, () => Show(1));
            change.IsEnabled = selected != null;
            tabs.Children.AddRange([Tab("当前组件", section == 0, () => Show(0)), change,
                Tab("本地运行库", section == 2, () => Show(2))]);
            list.IsVisible = section == 0;
            edit.IsVisible = section == 1;
            libraries.IsVisible = section == 2;
            submit.IsVisible = section != 0 && selected != null;
            status.Text = section == 0 ? "" : selected?.Uid ?? LauncherText.Get("请先选择已有组件。");
            viewer.Offset = default;
        }

        async Task Preview()
        {
            if (!current() || selected == null || action.SelectedIndex < 0 || previewing != null) return;
            RequireIdle();
            var kind = kinds[action.SelectedIndex];
            string uid = selected.Uid;
            var modification = kind switch
            {
                ManagedEdit.Enable => new MmcInstanceComponentEdit(uid, Enabled: true),
                ManagedEdit.Disable => new MmcInstanceComponentEdit(uid, Enabled: false),
                ManagedEdit.Patch when !string.IsNullOrWhiteSpace(patch.Text) =>
                    new MmcInstanceComponentEdit(uid, PatchContentUtf8: patch.Text),
                ManagedEdit.Reset => new MmcInstanceComponentEdit(uid, Reset: true),
                ManagedEdit.Version when !string.IsNullOrWhiteSpace(version.Text) =>
                    new MmcInstanceComponentEdit(uid, ExactVersion: version.Text.Trim()),
                _ => throw new IOException("请先填写本次修改。")
            };
            var files = locals.ToArray();
            var input = kind == ManagedEdit.Patch && patch.Text == fileText ? patchFile : null;
            var java = vm.SelectedJava;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(page);
            previewing = stop;
            body.IsEnabled = false;
            cancel.IsVisible = true;
            status.Text = LauncherText.Get("正在计算组件实际差异…");
            try
            {
                var proposal = await Task.Run(() => editor.PreviewAsync(modification, [.. files], input, java, stop.Token), stop.Token);
                if (!current() || stop.IsCancellationRequested) return;
                cancel.IsVisible = false;
                var result = proposal.Result;
                var panel = Stack(Text(uid, 15, true));
                if (!string.IsNullOrWhiteSpace(result.Failure)) panel.Children.Add(MessageText(result.Failure));
                foreach (var diagnostic in result.Diagnostics.AddRange(result.Preview?.Diagnostics ?? []).Distinct())
                    panel.Children.Add(MessageText(diagnostic.Code + " · " + diagnostic.Message));
                if (!proposal.CanCommit || result.Preview is not { } preview)
                {
                    await Pages.Downloads.ResourceDialog("MMC 组件尚不能提交", panel, "修改选择", page);
                    return;
                }
                var environment = preview.Selection.Environment;
                panel.Children.Add(Hint($"{environment.OperatingSystem} · {environment.Architecture} · Java {environment.JavaMajor}"));
                panel.Children.Add(ManagedFact("候选 SHA-256", preview.CandidateSha256));
                panel.Children.Add(Text(preview.Differences.Any(d => d.Field == "minecraft")
                    ? "将先备份当前存档并保存环境还原点，全部成功后才会更改 Minecraft 版本。"
                    : "应用前会保存环境还原点。缺少的运行文件将从受支持的来源下载。"));
                foreach (var file in proposal.Inputs)
                    panel.Children.Add(ManagedFact(file.FileName, file.AbsolutePath + "\nSHA-256 " + file.Sha256));
                foreach (var diff in preview.Differences)
                {
                    var name = diff.Field switch
                    {
                        "minecraft" => "Minecraft 版本", "mainClass" => "游戏入口", "mainJar" => "游戏主运行库",
                        "jvmArguments" => "JVM 参数", "gameArguments" => "游戏参数", "tweakers" => "启动 Tweaker",
                        "classpath" => "运行库", "natives" => "本机运行库", "javaPolicy" => "Java 要求",
                        "environment" => "Java 与平台环境", "userOverrides" => "个人覆盖",
                        _ => diff.Field.StartsWith("component:", StringComparison.Ordinal) ? diff.Field[10..] : diff.Field
                    };
                    panel.Children.Add(Divider());
                    panel.Children.Add(Text(name, 14, true));
                    panel.Children.Add(ManagedFact("当前", diff.Before));
                    panel.Children.Add(ManagedFact("修改后", diff.After));
                }
                if (!await Pages.Downloads.ResourceDialog("确认 MMC 组件修改", panel, "按以上结果修改", page) || !current()) return;
                if (java != vm.SelectedJava) throw new IOException("Java 选择已变化，请重新预览。");
                int workers = Data.Parallelism;
                await ManagedJob(view, "修改 MMC 组件", (progress, ct) =>
                    proposal.CommitAsync(preview.CandidateSha256, workers, progress, ct), current);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                previewing = null;
                if (current())
                {
                    body.IsEnabled = true;
                    cancel.IsVisible = false;
                    status.Text = uid;
                }
            }
        }
    }
}
