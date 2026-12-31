// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
        var meter = new ProgressBar { Height = 3, Minimum = 0, Maximum = 1, IsIndeterminate = true };
        var loading = Card(InstanceIcon(game, 38, page), message, meter);
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (page.IsCancellationRequested || loading.Parent == null) return;
            meter.IsIndeterminate = false;
            meter.Value = (double)p.Done / p.Total;
            message.Text = $"正在读取已安装组件 · {p.Done}/{p.Total}";
        });
        loading.HorizontalAlignment = HorizontalAlignment.Center;
        loading.Margin = new Thickness(0, Math.Max(0, (Bounds.Height - 196) / 2), 0, 0);
        var bottom = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 14) };
        documentHost.Children.Add(bottom);
        _ = LoadInto(stage, async () =>
        {
            var original = await Task.Run(() => ModifyBaseline.Read(game, progress, page), page);
            page.ThrowIfCancellationRequested();
            if (vm.Root != game.Root || !ReferenceEquals(vm.Selected, game)) throw new IOException("实例已切换，请刷新后重试。");
            return [InstallSelection([], game.Version, game, game.Root, requestLoader, vm.Back, bottom, page, original)];
        }, page, loading);
    }

    private static GlassPanel UnavailableComponent(string component)
    {
        var locked = Glyph("M6,10 V7 A6,6 0 0 1 18,7 V10 M4,10 H20 V22 H4 Z");
        locked.Width = locked.Height = 12;
        var status = Row(locked, Hint("当前版本暂不支持安装"));
        var plate = Card(Pair(Text(component, 15, true), status));
        plate.Opacity = .65;
        return plate;
    }

    private async Task<bool> ConfirmModifiedInstance(Instance game, ModifyBaseline original, string target,
        string version, string? loader, CatalogFile? api, CancellationToken token)
    {
        var rows = Stack();
        void Change(string action, string? oldValue, string? next)
        {
            if (oldValue == next) return;
            rows.Children.Add(Pair(Text(action, 14, true), Text((oldValue ?? "无") + " → " + (next ?? "移除"))));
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
