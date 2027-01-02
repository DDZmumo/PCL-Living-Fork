// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    private static string[] DatapackWorlds(Instance game) =>
        LibraryFiles.Items(LibraryFiles.DataFolder(game, "saves"))
            .Where(p => Directory.Exists(p) && File.Exists(Path.Combine(p, "level.dat"))
                && new FileInfo(Path.Combine(p, "level.dat")).LinkTarget == null)
            .Select(p => Path.GetFileName(p)).ToArray();

    internal async Task<bool> ResourceDialog(string title, Control content, string accept, CancellationToken ct)
    {
        if (TopLevel.GetTopLevel(deck) is not MainWindow owner) return false;
        Control? focus = content as TextBox;
        if (content is StackPanel panel)
        {
            focus = panel.Children.OfType<TextBox>().FirstOrDefault(field => field.IsVisible);
            focus ??= panel.Children.OfType<ComboBox>().FirstOrDefault(picker => picker.IsVisible);
        }
        bool accepted = await owner.ShowPanelAsync(title, content, accept, canCancel: accept != "关闭",
            focus: focus, cancellation: ct);
        return accepted && !ct.IsCancellationRequested;
    }

    private CancellationTokenSource? preparingProjects;
    private async Task PrepareProjects(Favorite[] projects, Instance game, CatalogFile? chosen, bool dependencies,
        string? world, CancellationToken page)
    {
        page.ThrowIfCancellationRequested();
        RequireIdle();
        if (preparingProjects != null) return;
        if (projects.Length is 0 or > 50) throw new IOException("请一次选择 1 至 50 个项目。");
        if (!game.HasDataDirectory || projects.Any(p => p.Type == "mod" && !game.HasLoader))
            throw new IOException("请先选择兼容的实例，安装 Mod 需要兼容的加载器。");
        var unchanged = vm.CaptureSelection();
        void VerifyTarget()
        {
            if (!unchanged() || !ReferenceEquals(vm.Selected, game) || vm.Root != game.Root)
                throw new IOException("目标实例已更改，请重新选择。");
        }
        VerifyTarget();

        using var request = CancellationTokenSource.CreateLinkedTokenSource(page);
        var token = request.Token;
        var host = documentHost;
        var status = Text("正在检查文件和前置…");
        var busy = Card(Pair(Leading(ResourceLoader(34), status), Btn("取消", () => request.Cancel())));
        busy.MaxWidth = 460;
        busy.Margin = new Thickness(14);
        if (projects[0].Type == "mod" && projects.Any(p => !CatalogIdentity.IsCurseForge(p.Id)) && busy.Child is StackPanel panel)
            panel.Children.Add(Hint("向 Modrinth 查询已启用 Mod 的 SHA-512 校验值。"));
        busy.HorizontalAlignment = HorizontalAlignment.Center;
        busy.VerticalAlignment = VerticalAlignment.Center;
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(85, 0, 0, 0)), CornerRadius = new(16), Child = busy };
        Grid.SetRowSpan(shade, Math.Max(1, host.RowDefinitions.Count));
        var previous = escapeAction;
        escapeAction = () => { request.Cancel(); return true; };
        preparingProjects = request;
        host.Children.Add(shade);
        Cascade([busy]);
        CatalogInstallPlan plan;
        List<(Favorite Project, CatalogFile File)> selected = [];
        try
        {
            foreach (var project in projects)
            {
                token.ThrowIfCancellationRequested();
                var file = chosen;
                if (file == null)
                {
                    status.Text = $"正在查找兼容版本 · {selected.Count + 1}/{projects.Length}";
                    var loader = project.Type == "mod" ? game.LoaderName : project.Type == "shader" ? favoriteFilter.Loader : "";
                    var matches = await Catalog.FilesFor(project, game.Version, loader, token);
                    file = matches.Where(f => ProjectCompatibility.CanInstall(project, f, game, world))
                        .OrderByDescending(f => f.Channel == "Release").FirstOrDefault();
                }
                if (file == null || !ProjectCompatibility.CanInstall(project, file, game, world))
                    throw new IOException($"找不到适配 {game.Version} 的 {project.Title} 文件，未开始下载。");
                selected.Add((project, file));
            }
            VerifyTarget();
            status.Text = LauncherText.Get("正在检查文件和前置…");
            plan = await Catalog.Prepare(selected, game, dependencies, token, world);
            token.ThrowIfCancellationRequested();
            VerifyTarget();
            if (plan.Files.Count == 0) { vm.Notify("所选文件已安装。"); return; }
            var main = projects.Select(project => project.Id).ToHashSet();
            var folder = world == null ? LibraryFiles.DataFolder(game, Catalog.Folder(projects[0].Type)) :
                LibraryFiles.Child(game.Data, "saves/" + LibraryFiles.Leaf(world) + "/datapacks");
            var details = Stack(Caption($"{game.Id}  ·  {game.Version}  ·  {game.Loader}",
                (game.Isolated ? "实例目录" : "共享目录") + " · " + folder));
            if (projects[0].Type == "mod")
                details.Children.Add(Hint(dependencies ? "Mod 可执行代码。请确认你信任以下项目和前置。" :
                    "未启用前置下载。请自行检查依赖，并确认来源可信。"));
            foreach (var group in plan.Files.GroupBy(file => main.Contains(file.ProjectKey)).OrderByDescending(group => group.Key))
            {
                details.Children.Add(Text((group.Key ? "所选文件" : "必需前置") + $" ({group.Count()})", 14, true));
                foreach (var file in group)
                    details.Children.Add(Leading(new Image { Source = Asset(file.Channel), Width = 23, Height = 23 },
                        Stack(Text(file.Name, 13), Hint($"{file.Platform} · {file.Channel} · {file.Size / 1048576d:F2} MiB"))));
            }
            status.Text = LauncherText.Get("等待确认");
            if (!await ResourceDialog("确认下载", details, "开始下载", token)) return;
            VerifyTarget();
            RequireIdle();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        finally
        {
            preparingProjects = null;
            if (!page.IsCancellationRequested) escapeAction = previous;
            host.Children.Remove(shade);
        }
        var title = projects.Length == 1 ? "下载 " + projects[0].Title : $"批量下载 {projects.Length} 项资源";
        var access = plan.Feature == PackFeature.Mods ? await JobAccess.ReviewModsAsync(game, vm.Confirm) :
            JobAccess.Update(game) with { Feature = plan.Feature };
        if (access == null || page.IsCancellationRequested) return;
        VerifyTarget();
        bool review = plan.Feature == PackFeature.Mods && PackGuard.ReadPolicy()?[PackFeature.Mods] == PackAccess.Warn;
        await vm.Job(title, (progress, ct) => Catalog.Install(plan, progress, ct, VerifyTarget), retryable: !review, access: access);
    }
}
