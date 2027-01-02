// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    internal DownloadPages(WorkspacePages pages) : base(pages) { }

    private Control ResourceStatus(string message, int size, bool center, Button? retry = null, bool empty = false)
    {
        var lines = Stack();
        lines.Spacing = 10;
        if (!empty && retry == null) lines.Children.Add(ResourceLoader(size));
        else
        {
            var mark = Glyph(empty ? "M3,7 L12,2 21,7 21,17 12,22 3,17 Z M3,7 L12,12 21,7 M12,12 V22" :
                "M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 M12,7 V13 M12,16 V17");
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.Width = mark.Height = 46;
            mark.Margin = default;
            lines.Children.Add(mark);
        }
        var label = Hint(message);
        label.FontSize = 14;
        label.TextAlignment = TextAlignment.Center;
        label.MaxWidth = 475;
        label.TextWrapping = TextWrapping.Wrap;
        Avalonia.Automation.AutomationProperties.SetLiveSetting(label, Avalonia.Automation.AutomationLiveSetting.Polite);
        lines.Children.Add(label);
        if (retry != null)
        {
            retry.HorizontalAlignment = HorizontalAlignment.Center;
            lines.Children.Add(retry);
        }
        lines.Margin = new Thickness(18, 16, 18, 12);
        lines.HorizontalAlignment = HorizontalAlignment.Center;
        if (!center) return new GlassPanel { Child = lines, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 14) };
        var view = viewer;
        var frame = new Grid { Children = { lines } };
        void SizeToViewport(object? sender, EventArgs args) => frame.MinHeight = Math.Max(0, view.Bounds.Height - 24);
        frame.Loaded += (_, e) => { SizeToViewport(frame, e); view.SizeChanged += SizeToViewport; };
        frame.Unloaded += (_, _) => view.SizeChanged -= SizeToViewport;
        return frame;
    }

    internal async Task ImportPack(string root, string name, string file, CatalogFile? online = null,
        bool fromDesktop = false)
    {
        RequireIdle();
        var page = Token;
        var unchanged = vm.CaptureSelection();
        name = LibraryFiles.Leaf(name.Trim());
        var target = Downloads.NewTarget(root, name);
        if (online != null) file = ProjectCompatibility.PackCache(DesktopPaths.Cache, online);
        var source = fromDesktop ? file : online?.Name ?? Path.GetFileName(file);
        if (!await vm.Confirm("安装整合包", $"将 {source} 安装到新实例。\n{target}\n整合包可能含有可执行的 Mod，请确认来源可信。若清单引用 CurseForge 文件，将向该平台发送文件编号以核对下载和校验信息。")) return;
        page.ThrowIfCancellationRequested();
        RequireIdle();
        if (root != vm.Root || !unchanged()) throw new IOException("游戏目录或实例已更改，请重新选择。");
        int workers = Data.Parallelism;
        var localJava = vm.Runtimes.ToArray();
        await vm.Job("安装整合包 " + name, async (progress, ct) =>
        {
            if (root != vm.Root) throw new IOException("游戏目录已更改，请重新选择。");
            _ = Downloads.NewTarget(root, name);
            if (online != null) await DesktopPackPreview.FetchArchive(online, file, ct);
            if (root != vm.Root) throw new IOException("游戏目录已更改，请重新选择。");
            await Modpacks.Install(file, root, name, workers, progress, ct, localJava, online);
        }, vm.AfterInstall(root, name), access: JobAccess.Install(root, name));
    }

    private bool requestFabric;

    internal bool TakeFabricRequest()
    {
        bool requested = requestFabric;
        requestFabric = false;
        return requested;
    }

    internal void InstallPage(Instance? source = null)
    {
        bool fabricRequested = source != null && requestFabric;
        requestFabric = false;
        var ct = Token;
        var root = vm.Root;
        var stage = Stack();
        stage.VerticalAlignment = VerticalAlignment.Top;
        Add(stage);
        var loading = Card(ResourceLoader(38), Text("正在读取 Minecraft 版本列表", 13));
        loading.HorizontalAlignment = HorizontalAlignment.Center;
        loading.Margin = new Thickness(0, Math.Max(0, (deck.Bounds.Height - 170) * .5), 0, 0);
        _ = LoadInto(stage, async () =>
        {
            var versions = await Downloads.BrowseVersions(ct);
            ct.ThrowIfCancellationRequested();
            browserVersions = versions.Where(row => row.Channel == Channel.Stable).Select(row => row.Id).Distinct().ToArray();
            Control home = null!;
            if (source != null)
            {
                if (!versions.Any(v => v.Installable && v.Id == source.Version))
                    return [Card(Hint("此版本暂不支持修改。"), Nav("浏览可安装版本", Route.Install))];
                var configuration = Stack();
                Install(source.Version, configuration);
                return [configuration];
            }
            home = Browse(versions, id => Install(id, stage));
            void Install(string id, StackPanel targetPanel)
            {
                var offset = viewer.Offset;
                var actionHost = documentHost;
                var scope = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var form = scope.Token;
                var bottom = new Border { HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 14) };
                void Exit()
                {
                    if (form.IsCancellationRequested) return;
                    vm.InvalidateInstallFlow();
                    scope.Cancel();
                    scope.Dispose();
                    actionHost.Children.Remove(bottom);
                    stage.Children.Clear();
                    if (source == null) stage.Children.Add(home);
                    cancelSelection = null;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested) viewer.Offset = offset; });
                }
                if (source == null)
                {
                    cancelSelection = Exit;
                    stage.Children.Clear();
                    viewer.Offset = default;
                }
                actionHost.Children.Add(bottom);
                var panel = InstallSelection(versions, id, source, root, fabricRequested, Exit, bottom, form);
                panel.DetachedFromVisualTree += (_, _) =>
                {
                    if (!form.IsCancellationRequested) scope.Cancel();
                    scope.Dispose();
                };
                panel.Margin = new Thickness(24, 0, 24, 78);
                targetPanel.Children.Add(panel);
            }
            return [home];
        }, ct, loading, (message, retry) => ResourceStatus(message, 38, false, retry));
    }

    private static readonly Dictionary<Route, string> Kinds = new()
    {
        [Route.Mod] = "mod", [Route.Modpack] = "modpack", [Route.ResourcePack] = "resourcepack",
        [Route.Shader] = "shader", [Route.Datapack] = "datapack", [Route.Map] = "map"
    };
    private sealed record ProjectSearch(string Query = "", string Version = "", string Loader = "", string Category = "",
        int Order = 0, int Offset = 0, int Size = Catalog.PageSize)
    {
        public PCLCS.ResourcePlatforms Sources { get; init; } = PCLCS.ResourcePlatforms.Modrinth;
    }
    private readonly Dictionary<Route, ProjectSearch> queries = new();
    private readonly Dictionary<Route, (ProjectSearch Filter, Results Results)> cached = new();

    internal IEnumerable<Favorite> KnownProjects => cached.Values.SelectMany(entry => entry.Results.Hits);

    internal void Invalidate(Route route) => cached.Remove(route);

    internal void ClearCache()
    {
        thumbnails.Clear();
        cached.Clear();
    }
}
