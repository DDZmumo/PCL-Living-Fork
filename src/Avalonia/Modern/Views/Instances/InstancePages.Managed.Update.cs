// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Layout;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private async Task AttachManagedOrigin(DesktopPackUpdate state, Func<bool> current, CancellationToken page)
    {
        RequireIdle();
        if (!current() || await Pick("选择导入时的原始 MMC / Prism ZIP", "*.zip") is not { } path) return;
        if (!current()) return;
        string[] ways = ["Modrinth · 用原包摘要查询", "Modrinth · 输入项目和版本 ID", "CurseForge · 输入项目和文件 ID"];
        var method = Combo(ways, ways[0]);
        var project = Edit("项目 ID");
        var version = Edit("版本 ID");
        project.MaxLength = version.MaxLength = 64;
        var ids = Stack(project, version);
        var disclosure = Hint("");
        void Describe()
        {
            ids.IsVisible = method.SelectedIndex != 0;
            version.PlaceholderText = method.SelectedIndex == 2 ? "文件 ID" : "版本 ID";
            disclosure.Text = method.SelectedIndex switch
            {
                0 => "先在本机核对原包。匹配后将 ZIP 的 SHA-512 发送给 Modrinth 查询对应项目。",
                1 => "只发送两个 ID。请填写项目 ID 和版本 ID，不要填写网址或版本名。",
                _ => Catalog.CurseForgeAvailable ? "只发送项目和文件的数字 ID。在本机比对原包和平台摘要。" :
                    "请先设置 PCL_CURSEFORGE_API_KEY 并重启预览版。"
            };
        }
        method.SelectionChanged += (_, _) =>
        {
            project.Clear();
            version.Clear();
            Describe();
        };
        Describe();
        if (!await Pages.Downloads.ResourceDialog("核实平台来源", Stack(method, ids, disclosure,
            Hint("不会上传 ZIP。仅可绑定导入时的同一份 MMC / Prism 整合包。")), "查询", page) || !current()) return;
        string projectId = project.Text?.Trim() ?? "", versionId = version.Text?.Trim() ?? "";
        if (method.SelectedIndex != 0 && (projectId == "" || versionId == "")) throw new IOException("请完整填写两个 ID。");
        var platform = method.SelectedIndex == 2 ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth;
        var choices = await Task.Run(() => state.OriginCandidates(path, page, platform, projectId, versionId), page);
        if (!current()) return;
        if (choices.Length == 0) throw new IOException($"{platform} 没有返回与此 ZIP 一致的文件。");
        var pick = new ComboBox
        {
            ItemsSource = choices.Select(c => $"{c.ProjectId} · {c.Display?.Name} · {c.VersionId} · {c.File.FileName}").ToArray(),
            PlaceholderText = "选择核实过的项目和文件", HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (!await Pages.Downloads.ResourceDialog("选择整合包来源", Stack(Hint("同一文件可能由不同项目发布。请核对项目和版本 ID。"), pick),
            "核对来源", page) || !current()) return;
        if (pick.SelectedIndex < 0) throw new IOException("请选择要绑定的项目。");
        var selected = choices[pick.SelectedIndex];
        var preview = await Task.Run(() => state.PreviewOrigin(path, selected, page), page);
        if (!current() || !await vm.Confirm("保存已核实的来源",
            $"{selected.Platform} · {selected.ProjectId} · {selected.VersionId}\n{selected.File.FileName}\nSHA-256 {preview.PackageSha256}\n写入来源记录后，将使用该项目查询在线更新。")) return;
        page.ThrowIfCancellationRequested();
        await ManagedJob(state.Managed, "核实 MMC 来源", (_, ct) => state.CommitOrigin(preview, ct), current);
    }

    private async Task DecideManagedUpdate(ManagedView view, DesktopPackUpdate.ManagedUpdate update,
        Func<bool> current, CancellationToken page)
    {
        var initial = update.Preview;
        var components = new List<MmcPackageComponentDecision>();
        var files = new List<MmcPackageFileDecision>();
        var options = new List<(string Title, string Detail, Action<bool> Choose)>();
        foreach (var component in initial.Components.Where(c => c.HasUserOverride))
        {
            if (component.Removed)
            {
                if (!await vm.Confirm("新版移除了组件", $"新版不含 {component.Uid}。继续将移除该组件的个人覆盖，仍可从更新前的还原点恢复。")) return;
                components.Add(new(component.Uid, false));
            }
            else options.Add((component.Uid, "组件设置", author => components.Add(new(component.Uid, !author))));
        }
        var keys = new Dictionary<string, List<string>>();
        foreach (var file in initial.Files)
        {
            if (file.MergeConfiguration)
            {
                if (file.ConfigurationConflicts.IsEmpty) continue;
                var selected = keys[file.ChangeId] = [];
                foreach (var key in file.ConfigurationConflicts)
                    options.Add((file.RelativePath, "配置项 " + key.Key, author => { if (author) selected.Add(key.Key); }));
            }
            else if (file.CanChoose && (file.Conflict || file.Ownership == PackUpdateOwnership.Disabled))
                options.Add((file.RelativePath, file.Reason ?? "存在本地修改", author => files.Add(new(file.ChangeId,
                    author ? PackUpdateChoice.UseAuthor : PackUpdateChoice.PreservePersonal))));
        }
        // Bound the number of live controls even for very large packs. Every
        // conflict is visited before the engine produces the final snapshot.
        foreach (var group in options.Chunk(24))
        {
            page.ThrowIfCancellationRequested();
            var content = Stack(Hint("勾选后使用新版内容，未勾选的项目保留本地设置。已禁用的模组保持禁用。"));
            var choices = group.Select(item =>
            {
                var use = new CheckBox { Content = "使用新版", IsChecked = false };
                content.Children.Add(Pair(Caption(item.Title, item.Detail), use));
                return (use, item.Choose);
            }).ToArray();
            if (!await Pages.Downloads.ResourceDialog("处理 MMC 更新冲突", content, "采用这些选择", page) || !current()) return;
            foreach (var (use, choose) in choices) choose(use.IsChecked == true);
        }
        foreach (var entry in keys)
            files.Add(new(entry.Key, PackUpdateChoice.UseAuthor) { AuthorConfigurationKeys = [.. entry.Value] });
        var decisions = new MmcInstancePackageUpdateChoices([.. components], [.. files]);
        if (components.Count + files.Count > 0)
            await update.Choose(initial.PreviewSha256, decisions, page);
        if (update.Preview.RequiresChoices && update.Preview.Errors.IsEmpty)
        {
            var warnings = string.Join("\n", update.Preview.Warnings.Take(12));
            if (!await vm.Confirm("部分依赖无法核实", warnings + "\n是否接受无法核实的依赖并继续预览？")) return;
            await update.Choose(update.Preview.PreviewSha256, decisions with { AllowUnverifiedDependencies = true }, page);
        }
        var plan = update.Preview;
        if (plan.RequiresChoices || !plan.Errors.IsEmpty)
            throw new IOException("更新仍有未解决的冲突。\n" + string.Join("\n", plan.Errors.Take(10)));
        var changes = plan.Components.Select(c => $"{c.Uid} · {(c.KeepUserOverride == true ? "保留个人覆盖" : "采用新版")}")
            .Concat(plan.RuntimeChanges.Select(c => $"{c.Field} · {c.Before} → {c.After}"))
            .Concat(plan.Files.Select(f => $"{(f.MergeConfiguration ? "合并配置" : f.ApplyAuthor ? "应用新版" : "保留本地")} · {f.RelativePath}"))
            .GetEnumerator();
        using (changes)
        {
            var content = Stack(Text($"组件 {plan.Components.Length} 项 · 文件 {plan.Files.Length} 项", 15, true),
                Hint("安装前创建环境还原点。" + (plan.ChangesMinecraftVersion ? "Minecraft 版本将变化，另行备份存档。" : "")),
                Hint("整合包 SHA-256 " + plan.PackageSha256));
            foreach (string warning in plan.Warnings.Take(12)) content.Children.Add(Hint(warning));
            var more = new Button { Content = LauncherText.Get("显示更多变更"), Classes = { "slim" } };
            more.Click += (_, _) => Append();
            void Append()
            {
                content.Children.Remove(more);
                var rows = new List<string>();
                while (rows.Count < 50 && changes.MoveNext()) rows.Add(changes.Current);
                if (rows.Count > 0) content.Children.Add(Text(string.Join("\n", rows), 12));
                if (rows.Count == 50) content.Children.Add(more);
            }
            Append();
            if (update.Refusal is { } refusal)
            {
                content.Children.Add(Hint(refusal));
                await Pages.Downloads.ResourceDialog("预览 MMC 更新", content, "关闭", page);
                return;
            }
            if (!await Pages.Downloads.ResourceDialog("确认 MMC 更新", content, "创建还原点并更新", page) || !current()) return;
        }
        page.ThrowIfCancellationRequested();
        await ManagedJob(view, "更新 MMC 整合包", (progress, ct) => update.Apply(plan.PreviewSha256, progress, ct), current);
    }
}
