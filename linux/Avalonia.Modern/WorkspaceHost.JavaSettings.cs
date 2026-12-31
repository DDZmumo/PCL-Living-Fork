// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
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
        var versions = new[] { expected, 25, 21, 17, 16, 11, 8 }.Distinct().Select(v => v.ToString());
        var version = Combo(versions, expected.ToString());
        var kind = Combo(["JDK", "JRE"], "JDK");
        var vendors = JavaRuntimeCatalog.Distributions.Values.ToArray();
        var vendor = Combo(["全部可下载", .. vendors]);
        var status = Hint("选择下载条件后点击搜索。");
        var results = Stack();
        var open = Btn("Temurin 官网", () => Visit("https://adoptium.net/temurin/releases/" +
            $"?os={target.JavaOS}&arch={target.JavaArch}&version={version.SelectedItem}&package={kind.SelectedItem?.ToString()?.ToLowerInvariant()}"));
        var filters = Stack(Setting("Java 版本", target.Label + " · " + target.JavaArch, version), Divider(),
            Setting("类型", "JRE 适合运行游戏。JDK 还包含开发工具。", kind));
        filters.Spacing = 0;
        if (!target.Windows) return Card(Text("下载 Java", 16, true), filters,
            Pair(Hint("在官网下载解压后，从本机 Java 列表中导入 bin/java。"), open));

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

        async Task Search()
        {
            var distribution = vendor.SelectedIndex > 0 ? JavaRuntimeCatalog.Distributions.Keys.ElementAt(vendor.SelectedIndex - 1) : null;
            var packageType = kind.SelectedIndex == 0 ? "jdk" : "jre";
            int major = int.Parse((string)version.SelectedItem!);
            results.Children.Clear();
            status.Text = "正在搜索可下载的 Java…";
            filters.IsEnabled = false;
            try
            {
                var packages = await JavaSettingsDownloads.Catalog.SearchAsync(major, target.JavaArch, distribution, packageType, token);
                token.ThrowIfCancellationRequested();
                status.Text = packages.Count == 0 ? "没有符合条件的安装包。" : $"共 {packages.Count} 个安装包。下载并解压后，可导入 bin/java.exe。";
                foreach (var package in packages)
                {
                    var brand = JavaGraphics.VendorOf(package.Distribution);
                    var logo = new Image { Width = 34, Height = 34, Source = brand.Logo };
                    var name = SingleLine($"{brand.Name}  {package.Version}", 14, true);
                    ToolTip.SetTip(name, package.FileName);
                    var details = Hint($"{package.PackageType.ToUpperInvariant()} · {package.Architecture}" +
                        (package.Size > 0 ? $" · {package.Size / 1048576d:0.#} MiB" : ""));
                    results.Children.Add(Divider());
                    results.Children.Add(Pair(Leading(logo, Stack(name, details)), AsyncBtn("开始下载", () => Save(package))));
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested) { status.Text = e.GetBaseException().Message; }
            finally { filters.IsEnabled = true; }
        }
        void Reset()
        {
            status.Text = "选择下载条件后点击搜索。";
            results.Children.Clear();
        }
        foreach (var combo in new[] { version, vendor, kind }) combo.SelectionChanged += (_, _) => Reset();
        filters.Children.Add(Divider());
        filters.Children.Add(Setting("发行版", "仅显示可下载的正式版 ZIP。", vendor));
        return Card(Pair(Text("下载 Java", 16, true), open), filters,
            Pair(status, AsyncBtn("搜索", Search, true)), results);
    }
}
