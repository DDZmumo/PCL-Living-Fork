// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using System.Security.Cryptography;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed record InstalledApi(string Display, string Digest);
    private sealed record ModifyBaseline(Release Current, DirectoryBinding Folder, InstalledApi[] Apis,
        string? Pack, string? Notice)
    {
        public string? ApiName => Apis.Length switch { 0 => null, 1 => Apis[0].Display, _ => $"已安装 {Apis.Length} 个版本" };

        public bool Matches(CatalogFile? api) => api != null && Apis.Length == 1 &&
            StringComparer.OrdinalIgnoreCase.Equals(api.Hash, Apis[0].Digest);

        public static async Task<ModifyBaseline> Read(Instance game, IProgress<(int Done, int Total)> progress, CancellationToken token)
        {
            var folder = DirectoryBinding.Capture(game.Folder);
            InstalledGameService.VerifyOrdinaryInstance(game.Folder, token);
            JObject? Json(string relative)
            {
                token.ThrowIfCancellationRequested();
                var path = LibraryFiles.Child(game.Folder, relative);
                if (!File.Exists(path)) return null;
                using var file = LauncherWorkspace.OpenRegularFile(path);
                if (file.Length > 16 << 20) throw new IOException("实例清单过大。");
                using var reader = new StreamReader(file);
                return JObject.Parse(reader.ReadToEnd());
            }
            var metadata = Json(game.Id + ".json") ?? throw new IOException("实例版本文件不存在。");
            if ((string?)metadata["id"] != game.Version || (string?)metadata["pcllfFabric"] != game.Fabric ||
                InstanceCatalogService.ResolveInstanceIsolation(game.Folder, (bool?)metadata["pcllfIsolated"]) != game.Isolated)
                throw new IOException("实例信息已变化，请刷新列表。");

            // Display the local profile without a network lookup. For a new install
            // the downloader must obtain the release URL and digest from Mojang.
            DateTimeOffset.TryParse(metadata["releaseTime"]?.ToString(), out var releaseTime);
            var current = new Release(game.Version, releaseTime, Channel.Stable, "", "", false);
            string? pack = null;
            var warnings = new List<string>();
            try
            {
                var origin = Json("PCL/ModpackOrigin.json") ?? Json("modrinth.index.json") ?? Json("manifest.json");
                if (origin?["files"] is JArray or JObject)
                {
                    var name = origin.Value<string>("name") ?? "整合包";
                    var version = origin.Value<string>("version") ?? origin.Value<string>("versionId");
                    var platform = (origin["source"] as JObject)?.Value<string>("platform") ?? "本地整合包";
                    pack = (name + " " + version).TrimEnd() + " · " + platform;
                }
            }
            catch (Exception error) when (error is IOException or Newtonsoft.Json.JsonException or UnauthorizedAccessException or InvalidCastException)
            {
                warnings.Add("无法确认整合包来源。");
            }

            var installed = new List<InstalledApi>();
            int unreadable = 0;
            if (game.Fabric != null)
            {
                var mods = LocalMods.List(game).Where(LocalMods.Enabled).ToArray();
                for (int i = 0; i < mods.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var path = mods[i];
                    if (i % Math.Max(1, mods.Length / 80) == 0) progress.Report((i, mods.Length));
                    try
                    {
                        var info = LocalMods.ReadInfo(game, path, token);
                        if (info.Loader != "Fabric" || !info.Ids.Any(id => id is "fabric-api" or "fabric")) continue;
                        LocalMods.Validate(game, path);
                        await using var file = LauncherWorkspace.OpenRegularFile(path);
                        var hash = await SHA512.HashDataAsync(file, token).ConfigureAwait(false);
                        installed.Add(new(info.Version ?? Path.GetFileName(path), Convert.ToHexString(hash)));
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        unreadable++;
                    }
                }
                if (mods.Length > 0) progress.Report((mods.Length, mods.Length));
            }
            if (unreadable > 0) warnings.Add($"有 {unreadable} 个模组无法读取，组件识别可能不完整。");
            if (installed.Count > 1) warnings.Add("发现多个 Fabric API 文件。更改组件时请明确选择一个版本或移除。");
            token.ThrowIfCancellationRequested();
            folder.Validate();
            return new(current, folder, installed.ToArray(), pack, warnings.Count == 0 ? null : string.Join(" ", warnings));
        }
    }

    private void ModifyPage(Instance game)
    {
        var page = Token;
        bool requestLoader = requestFabric;
        requestFabric = false;
        var stage = Stack();
        stage.VerticalAlignment = VerticalAlignment.Top;
        stage.Margin = new Thickness(24, 0, 24, 78);
        Add(stage);
        var message = Hint("正在读取已安装组件");
        var meter = new ProgressBar { Height = 3, Minimum = 0, Maximum = 1, IsIndeterminate = Data.Motion && Data.VisualMode != 2 };
        AutomationProperties.SetName(meter, LauncherText.Get("正在读取已安装组件"));
        var loading = Card(Leading(InstanceIcon(game, 38, page),
            Lines(3, SingleLine(game.Id, 15, true), message)), meter);
        loading.MaxWidth = 375;
        var progressMotion = new Motion(meter, 0, .22, 1, t => meter.Value = Motion.Unit(t));
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (page.IsCancellationRequested || loading.Parent == null) return;
            meter.IsIndeterminate = false;
            progressMotion.To((double)p.Done / p.Total, !Data.Motion || Data.VisualMode == 2);
            message.Text = $"正在读取已安装组件 · {p.Done}/{p.Total}";
        });
        loading.HorizontalAlignment = HorizontalAlignment.Center;
        loading.Margin = new Thickness(0, Math.Max(0, (Bounds.Height - 196) / 2), 0, 0);
        var bottom = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 14) };
        // The instance form is capped at 800 DIP. Its floating command belongs to
        // that column, even if the document viewport is wider than the column.
        var host = documentHost;
        var column = body;
        void AlignCommand()
        {
            if (column.Bounds.Width <= 0 || host.Bounds.Width <= 0) return;
            var gap = Math.Max(0, host.Bounds.Width - column.Bounds.Width);
            var left = Math.Clamp(column.TranslatePoint(default, host)?.X ?? 0, 0, gap);
            bottom.Margin = new Thickness(left, 0, gap - left, 14);
        }
        host.SizeChanged += (_, _) => AlignCommand();
        column.SizeChanged += (_, _) => AlignCommand();
        host.Children.Add(bottom);
        AlignCommand();
        _ = LoadInto(stage, async () =>
        {
            var original = await Task.Run(() => ModifyBaseline.Read(game, progress, page), page);
            page.ThrowIfCancellationRequested();
            if (vm.Root != game.Root || !ReferenceEquals(vm.Selected, game)) throw new IOException("实例已切换，请刷新后重试。");
            var form = InstallSelection([], game.Version, game, game.Root, requestLoader, vm.Back, bottom, page, original);
            if (bottom.Child is Control command) InstallTransition(command, 0, 12);
            return [form];
        }, page, loading);
    }

    private static GlassPanel UnavailableComponent(string component, bool modifying = false)
    {
        var locked = Glyph("M6,10 V7 A6,6 0 0 1 18,7 V10 M4,10 H20 V22 H4 Z");
        locked.Width = locked.Height = 12;
        locked.Margin = default;
        var label = SingleLine("当前版本暂不支持安装", 12.5);
        label.Classes.Add("muted");
        var status = Surface(Leading(locked, label, 6), "Picked", 12, false);
        status.Padding = new Thickness(10, modifying ? 3 : 4);
        status.VerticalAlignment = VerticalAlignment.Center;
        Control trailing = status;
        if (modifying)
        {
            var arrow = Glyph("M7,4 L15,12 7,20");
            arrow.Width = arrow.Height = 10;
            arrow.Margin = default;
            var circle = Surface(arrow, "Picked", 13, false);
            circle.Width = circle.Height = 26;
            status.Background = Brushes.Transparent;
            trailing = Row(status, circle);
        }
        var row = Pair(SingleLine(component, 15, true), trailing);
        row.Opacity = modifying ? .55 : 1;
        row.Margin = modifying ? default : new Thickness(10, 0);
        row.MinHeight = modifying ? 36 : 48;
        row.SizeChanged += (_, e) => status.MaxWidth = Math.Clamp(e.NewSize.Width - 108, 70, 240);
        var plate = new GlassPanel { Child = row, CornerRadius = new(modifying ? 14 : 12),
            Padding = modifying ? new Thickness(18, 10) : new Thickness(8, 5), Opacity = modifying ? 1 : .7 };
        var description = component + " · " + LauncherText.Get("当前版本暂不支持安装");
        AutomationProperties.SetName(plate, description);
        ToolTip.SetTip(plate, description);
        return plate;
    }

    private async Task<bool> ConfirmModifiedInstance(Instance game, ModifyBaseline original, string target,
        string version, string? loader, CatalogFile? api, CancellationToken token)
    {
        var rows = Stack();
        void Change(string action, string? oldValue, string? next)
        {
            if (oldValue == next) return;
            var oldLabel = SingleLine(oldValue ?? "无", 13);
            oldLabel.Classes.Add("muted");
            var newLabel = SingleLine(next ?? "移除", 13, true);
            ToolTip.SetTip(oldLabel, oldLabel.Text);
            ToolTip.SetTip(newLabel, newLabel.Text);
            var arrow = Glyph("M3,12 H21 M15,6 L21,12 15,18");
            arrow.Width = arrow.Height = 15;
            arrow.Margin = default;
            var row = new Grid { ColumnDefinitions = new("92,*,16,*"), ColumnSpacing = 8, MinHeight = 36 };
            var change = Surface(newLabel, "Picked", 9, false);
            change.Padding = new Thickness(8, 4);
            change.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(oldLabel, 1);
            Grid.SetColumn(arrow, 2);
            Grid.SetColumn(change, 3);
            row.Children.AddRange([Text(action, 14, true), oldLabel, arrow, change]);
            AutomationProperties.SetName(row, action + " " + oldLabel.Text + " → " + newLabel.Text);
            InstallTransition(row, 0, 6);
            rows.Children.Add(row);
        }
        Change("名称", game.Id, target);
        Change("Minecraft", game.Version, version);
        Change("Fabric", game.Fabric, loader);
        if (!original.Matches(api)) Change("Fabric API", original.ApiName,
            api != null && original.ApiName == api.Version ? api.Name : api?.Version);
        rows.Children.Add(Divider());
        rows.Children.Add(Text("将在以下位置安装新实例，保留原实例及其全部文件。"));
        rows.Children.Add(Hint(Downloads.NewTarget(game.Root, target)));
        rows.Children.Add(Hint("存档、其他模组、资源包和设置不会自动复制。"));
        if (original.Pack != null) rows.Children.Add(Hint("新实例不包含整合包内容和更新记录。"));
        if (game.Fabric != null && (game.Version != version || game.Fabric != loader))
            rows.Children.Add(Hint("更换游戏或加载器版本后，原有模组可能不兼容。"));
        if (!game.Isolated) rows.Children.Add(Hint("原实例使用共享目录，新实例使用独立游戏目录。"));
        return await ResourceDialog("修改确认", rows, "安装为新实例", token);
    }
}
