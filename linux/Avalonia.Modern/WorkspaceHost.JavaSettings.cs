// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private Control JavaDownloadSettings(int expected)
    {
        var token = Token;
        var target = DesktopTarget.Current;
        string architecture = target.JavaArch;
        string? distribution = null, packageType = target.Windows ? null : "jdk";
        var version = Edit("21", expected.ToString());
        version.Width = 120;
        version.MaxLength = 2;
        AutomationProperties.SetName(version, LauncherText.Get("Java 主版本"));
        var status = Hint("选择下载条件后点击搜索。");
        var results = Stack();
        results.Spacing = 0;
        var search = new Button { Content = LauncherText.Get("搜索"), Classes = { "slim" }, MinWidth = 88 };
        var loading = new ProgressBar { Height = 3, IsVisible = false, IsIndeterminate = Data.Motion && Data.VisualMode != 2 };
        CancellationTokenSource? request = null;
        Button cancel = null!;
        cancel = Btn("取消", () => Stop("已取消搜索。"));
        cancel.MinWidth = 88;
        cancel.IsVisible = false;
        var sections = Lines(14);
        AutomationProperties.SetAutomationId(sections, "Java.Catalog");
        var reveal = JavaReveal(sections);
        sections.Loaded += (_, _) => reveal();
        void Section(string title, string note, Control content)
        {
            sections.Children.Add(new GlassPanel { Padding = new Thickness(20.7, 16.7), CornerRadius = new(16),
                Child = Lines(12, Lines(3, Text(title, 16, true), Hint(note)), content) });
        }
        Button Tile(string name, Control content, Action choose)
        {
            var tile = Btn(name, choose);
            tile.Classes.Clear();
            tile.Classes.Add("row");
            tile.Padding = new Thickness(14, 12);
            tile.CornerRadius = new(8);
            tile.BorderThickness = new Thickness(1.2);
            tile.Margin = new Thickness(4);
            tile.VerticalAlignment = VerticalAlignment.Stretch;
            tile.VerticalContentAlignment = VerticalAlignment.Top;
            tile.Content = content;
            AutomationProperties.SetName(tile, LauncherText.Get(name));
            return tile;
        }
        void SetBusy(bool running)
        {
            search.IsEnabled = !running;
            cancel.IsVisible = loading.IsVisible = running;
        }
        void Stop(string text)
        {
            var prior = request;
            request = null;
            prior?.Cancel();
            SetBusy(false);
            results.Children.Clear();
            status.Text = LauncherText.Get(text);
        }
        void Reset() => Stop("选择下载条件后点击搜索。");
        int Major()
        {
            if (!int.TryParse(version.Text, out int major) || major is < JavaRuntimeCatalog.MinimumMajor or > JavaRuntimeCatalog.MaximumMajor)
                throw new IOException(LauncherText.Format("请输入 {0} 至 {1} 的 Java 主版本。", JavaRuntimeCatalog.MinimumMajor, JavaRuntimeCatalog.MaximumMajor));
            return major;
        }
        var majors = new UniformGrid { Columns = 4, Margin = new Thickness(-5) };
        var marks = new Dictionary<string, Action<bool>>();
        foreach (var (number, note) in new[] { ("8", "Minecraft 1.16.5 及更早"), ("17", "Minecraft 1.18 – 1.20.4"),
                     ("21", "Minecraft 1.20.5 及以上"), ("25", "最新的长期支持版") })
        {
            var heading = Text(number, 24, true);
            heading.FontWeight = FontWeight.Bold;
            var caption = Hint("Java " + number);
            caption.FontSize = 12.5;
            caption.Margin = new Thickness(0, 0, 0, 4);
            var tile = Tile("Java " + number, Lines(0, heading, caption, Hint(note)), () => version.Text = number);
            tile.Margin = new Thickness(5);
            marks.Add(number, JavaTileSelection(tile, version.Text == number));
            majors.Children.Add(tile);
        }
        majors.SizeChanged += (_, e) => majors.Columns = e.NewSize.Width < 540 ? 2 : 4;
        version.TextChanged += (_, _) =>
        {
            foreach (var pair in marks) pair.Value(pair.Key == version.Text?.Trim());
            Reset();
        };
        var custom = Hint("其他主版本");
        custom.FontSize = 13;
        var customLine = Row(custom, version);
        customLine.Spacing = 12;
        Section("Java 版本", "不同版本的 Minecraft 需要不同的 Java，选择与游戏对应的主版本。",
            Lines(12, majors, customLine));

        Control Choices(string title, string[] labels, Action<string> choose)
        {
            var options = new WrapPanel();
            var selection = new Dictionary<string, Action<bool>>();
            foreach (var value in labels)
            {
                string caption = title == "架构" ? JavaGraphics.ArchitectureLabel(value) : value;
                var button = Tile(caption, Text(caption, 13), () =>
                {
                    foreach (var pair in selection) pair.Value(pair.Key == value);
                    choose(value);
                    Reset();
                });
                button.Padding = new Thickness(13, 4, 13, 5);
                button.Margin = new Thickness(0, 0, 8, 8);
                button.CornerRadius = new(15);
                AutomationProperties.SetName(button, LauncherText.Get(title) + " " + caption);
                selection.Add(value, JavaTileSelection(button, value == labels[0]));
                options.Children.Add(button);
            }
            var label = Hint(title);
            label.Width = 58;
            return Leading(label, options, 6);
        }
        var open = Btn("Temurin 官网", () => Visit("https://adoptium.net/temurin/releases/" +
            $"?os={target.JavaOS}&arch={target.JavaArch}&version={Major()}" + (packageType == null ? "" : "&package=" + packageType)));
        if (target.Windows) AddVendors();
        Section("架构与包类型", "运行游戏只需要 JRE。JDK 还包含开发工具，体积更大。",
            Lines(4, Choices("架构", target.Windows ? [target.JavaArch, "x86"] : [target.JavaArch], value => architecture = value),
                Choices("包类型", target.Windows ? ["全部", "JDK", "JRE"] : ["JDK", "JRE"],
                    value => packageType = value == "全部" ? null : value.ToLowerInvariant())));
        if (!target.Windows)
        {
            sections.Children.Add(Card(Pair(Hint("在官网下载解压后，从本机 Java 列表中导入 bin/java。"), open)));
            return sections;
        }

        void AddVendors()
        {
            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 6, -4, -4) };
            var vendorTiles = new Dictionary<string, Action<bool>>();
            var selected = Hint("");
            selected.IsVisible = false;
            var chevron = Glyph("M1,1 L5,5 9,1");
            chevron.Width = 12;
            chevron.Height = 7;
            chevron.Margin = default;
            var rotation = new RotateTransform();
            chevron.RenderTransform = rotation;
            var clip = new Border { Child = grid, ClipToBounds = true, IsVisible = false };
            bool expanded = false;
            var rotate = new Motion(chevron, 0, .22, 1, value => rotation.Angle = 180 * Motion.Unit(value));
            Control Body(JavaGraphics.JavaVendor vendor, string title, TextBlock description)
            {
                var mark = new Image { Width = 34, Height = 34, Source = vendor.Logo };
                var name = SingleLine(title, 13.5, true);
                ToolTip.SetTip(name, title);
                description.FontSize = 11.5;
                return Leading(mark, Lines(2, name, description), 12);
            }
            Action<bool> allMark = null!, chooseMark = null!;
            Button choose = null!;
            void Show(bool show)
            {
                if (!show && grid.IsKeyboardFocusWithin) choose.Focus();
                expanded = grid.IsEnabled = show;
                AutomationProperties.SetHelpText(choose, LauncherText.Get(show ? "收起发行版列表" : "展开发行版列表"));
                Reveal(clip, show);
                rotate.To(show ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
            }
            void PickVendor(string? key)
            {
                distribution = key;
                selected.Text = key == null ? "" : JavaRuntimeCatalog.Distributions[key];
                selected.IsVisible = key != null;
                allMark(key == null);
                chooseMark(key != null);
                foreach (var entry in vendorTiles) entry.Value(key == entry.Key);
                Reset();
            }
            var all = JavaGraphics.AllVendors;
            var every = Tile(all.Name, Body(all, all.Name, Hint(all.Description)), () => { PickVendor(null); Show(false); });
            choose = Tile("选择发行版", Pair(Body(JavaGraphics.VendorOf(null), "选择发行版", selected), chevron), () => Show(!expanded));
            allMark = JavaTileSelection(every, true);
            chooseMark = JavaTileSelection(choose, false);
            var main = new UniformGrid { Columns = 2, Margin = new Thickness(-4), Children = { every, choose } };
            string[] order = ["temurin", "microsoft", "zulu", "corretto", "oracle", "liberica", "oracle_open_jdk", "redhat",
                "semeru", "graalvm_community", "graalvm", "jetbrains", "dragonwell", "kona", "sap_machine", "liberica_native",
                "mandrel", "aoj", "aoj_openj9", "ojdk_build"];
            var ranks = order.Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index);
            foreach (var pair in JavaRuntimeCatalog.Distributions.OrderBy(v => ranks.GetValueOrDefault(v.Key, int.MaxValue)))
            {
                var vendor = JavaGraphics.VendorOf(pair.Key);
                var tile = Tile(pair.Value, Body(vendor, pair.Value, Hint(vendor.Description)), () => PickVendor(pair.Key));
                vendorTiles.Add(pair.Key, JavaTileSelection(tile, false));
                grid.Children.Add(tile);
            }
            main.SizeChanged += (_, e) =>
            {
                main.Columns = e.NewSize.Width < 358 ? 1 : 2;
                grid.Columns = e.NewSize.Width >= 590 ? 3 : e.NewSize.Width >= 355 ? 2 : 1;
            };
            var previous = escapeAction;
            escapeAction = () =>
            {
                if (!expanded || !main.IsEffectivelyVisible) return previous?.Invoke() == true;
                Show(false);
                return true;
            };
            Section("发行版", "都是基于 OpenJDK 的构建，运行 Minecraft 没有明显差别，任选其一即可。", Lines(0, main, clip));
        }

        async Task Save(JavaRuntimePackage package)
        {
            var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "下载 Java", SuggestedFileName = package.FileName, DefaultExtension = "zip"
            });
            token.ThrowIfCancellationRequested();
            if (file?.TryGetLocalPath() is not { } path) return;
            await vm.Job("下载 Java " + package.Version, (progress, ct) => JavaSettingsDownloads.Save(package, path, progress, ct),
                () => DesktopPaths.RevealFileAsync(path));
        }

        var controls = Row(search, cancel);
        controls.Spacing = 8;
        var header = Pair(Lines(3, Text("可下载的安装包", 16, true), status), controls);

        async Task Search()
        {
            Stop("");
            int major = Major();
            using var next = CancellationTokenSource.CreateLinkedTokenSource(token);
            request = next;
            status.Text = "正在搜索可下载的 Java…";
            SetBusy(true);
            try
            {
                var packages = await JavaSettingsDownloads.Catalog.SearchAsync(major, architecture, distribution, packageType, next.Token);
                if (next.IsCancellationRequested || request != next) return;
                status.Text = packages.Count == 0 ? "没有符合条件的安装包。" : $"共 {packages.Count} 个安装包。下载并解压后，可导入 bin/java.exe。";
                if (architecture == "x86" && packages.Count > 0) status.Text += " 当前启动环境不支持使用 32 位 Java。";
                var items = packages.ToArray();
                ResourcePager? pager = null;
                void RenderPage(bool reset)
                {
                    results.Children.Clear();
                    foreach (var package in pager!.Slice(items, reset))
                    {
                        var brand = JavaGraphics.VendorOf(package.Distribution);
                        var logo = new Image { Width = 40, Height = 40, Source = brand.Logo };
                        var name = SingleLine($"{brand.Name}  {package.Version}", 14.5, true);
                        ToolTip.SetTip(name, package.FileName);
                        var details = new WrapPanel();
                        foreach (var value in new[] { package.PackageType.ToUpperInvariant(), JavaGraphics.ArchitectureLabel(package.Architecture),
                                     package.Size > 0 ? $"{package.Size / 1048576d:0.#} MiB" : "" }.Where(s => s.Length > 0))
                        {
                            var tag = Chip(value, 11.5);
                            tag.Margin = new Thickness(0, 0, 6, 0);
                            details.Children.Add(tag);
                        }
                        var file = SingleLine(package.FileName, 11.5);
                        file.Classes.Add("muted");
                        ToolTip.SetTip(file, package.FileName);
                        var row = Pair(Leading(logo, Lines(5, name, details, file), 16), AsyncBtn("开始下载", () => Save(package)));
                        row.MinHeight = 72;
                        row.Margin = new Thickness(0, 8);
                        results.Children.Add(Divider());
                        results.Children.Add(row);
                    }
                    Cascade(results.Children.OfType<Grid>().Take(15));
                    if (items.Length > 15) results.Children.Add(pager.Panel);
                    if (!reset) header.BringIntoView();
                }
                pager = new ResourcePager(this, () => RenderPage(false), independent: true);
                RenderPage(true);
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                if (request == next && !next.IsCancellationRequested) status.Text = e.GetBaseException().Message;
            }
            finally { if (request == next) { request = null; SetBusy(false); } }
        }
        search.Click += (_, _) => _ = Guard(Search);
        Enter(version, Search);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        sections.Children.Add(new GlassPanel { Padding = new Thickness(20.7, 16.7), CornerRadius = new(16),
            Child = Lines(8, header, loading, results, open) });
        return sections;
    }
}
