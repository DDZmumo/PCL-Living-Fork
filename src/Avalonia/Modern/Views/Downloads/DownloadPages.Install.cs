// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.InstancePages;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    internal StackPanel InstallSelection(Release[] catalog, string id, Instance? source, string root,
        bool requestLoader, Action back, Border bottom, CancellationToken token, ModifyBaseline? original = null)
    {
        var initial = original?.Current ?? catalog.First(v => v.Id == id && v.Installable);
        var selection = new InstallConfiguration(initial, requestLoader && !PackGuard.Locked(PackFeature.Loader), source?.Fabric);
        var originalComponent = OriginalComponent(source);
        string? originalOptiFine = OriginalOptiFine(source);
        if (originalComponent != null && !requestLoader) selection.SelectComponent(originalComponent);
        bool keepBridge = original?.Bridge != null;
        bool keepApi = original?.ApiName != null;
        bool asking = false;
        bool recommendApi = original != null && source?.Fabric == null;
        int recommendation = 0;
        bool recommending = false;
        if (original != null && source?.Fabric != null) selection.SelectFabric(source.Fabric);
        RestoreOptiFine();
        var icon = source == null ? Block(Channel.Stable, 32) : Pages.Instances.InstanceIcon(source, 32, token);
        var name = Edit("版本名称", "");
        name.MaxLength = Math.Max(70, source?.Id.Length ?? 0);
        AutomationProperties.SetName(name, "版本名称");
        string suggestion = "";
        var restoreName = Symbol(ReloadIcon, original == null ? "恢复建议名称" : "恢复原名",
            () => name.Text = original == null ? suggestion : source!.Id);
        var oldName = SingleLine("原名 " + source?.Id, 12);
        oldName.MaxWidth = 160;
        oldName.Classes.Add("muted");
        ToolTip.SetTip(oldName, source?.Id);
        restoreName.Width = restoreName.Height = 26;
        var previous = Symbol("M20,12 H4 M11,5 L4,12 11,19", "返回版本列表", back);
        previous.IsVisible = source == null;
        var location = Symbol(Icon(Route.Instances), "更改游戏目录", () => Go(Route.Instances));
        var settings = Symbol(Icon(Route.DownloadSettings), "下载设置", () => Go(Route.DownloadSettings));
        bool modifying = original != null;
        var nameActions = modifying ? Row(oldName, restoreName) : Row(restoreName, location, settings);
        var nameRow = Pair(Leading(Row(previous, icon), name), nameActions);
        var nameCard = modifying
            ? new GlassPanel { Child = nameRow, Padding = new Thickness(20), CornerRadius = new(14) }
            : Card(nameRow);
        if (modifying)
            nameRow.SizeChanged += (_, e) => oldName.MaxWidth = Math.Clamp(e.NewSize.Width - 245, 0, 160);
        var issue = Hint("");
        issue.Classes.Remove("muted");
        issue.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        issue.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(issue, AutomationLiveSetting.Polite);
        var notice = Card(issue);
        var path = SingleLine(root, 12);
        path.Classes.Add("muted");
        ToolTip.SetTip(path, root);
        var destination = Hint("");
        var summary = Stack(destination, path);
        summary.Spacing = 3;
        GlassPanel Notice(string message, string tone)
        {
            var label = Hint(LauncherText.Get(message));
            label.Classes.Remove("muted");
            label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(tone));
            label.TextWrapping = TextWrapping.Wrap;
            return new GlassPanel { Child = label, Padding = new Thickness(18, 10), CornerRadius = new(12) };
        }
        var warning = Notice("如果不安装 Fabric API，大多数 Mod 都会无法使用！", "DangerInk");
        var bridgeHint = Notice("必须安装 OptiFabric 才能正常使用 OptiFine！", "DangerInk");
        var originsHint = Notice("安装结束后，请在 Mod 下载中搜索 OptiFabric Origins 并下载，否则 OptiFine 会无法使用！", "WarningInk");
        var remapHint = Notice(OptiFabricRemapping.Advice, "WarningInk");
        var optiHint = Notice("OptiFine 与一部分 Mod 的兼容性不佳，请谨慎安装。", "WarningInk");
        var form = Stack(nameCard);
        form.Spacing = 16;
        if (original?.Pack != null) form.Children.Add(Card(Hint(original.Pack)));
        InstallPicker minecraft = null!, fabric = null!, api = null!;
        var alternatives = new Dictionary<string, InstallPicker>();
        InstallPicker opti = null!, bridge = null!;
        var caption = original == null ? "开始下载" : "开始修改";
        Button start = null!;
        var action = Text(caption, 14, true);
        minecraft = new InstallPicker(this, "Minecraft", ShowMinecraft, null, RestoreMinecraft, token, compact: modifying, modifying: modifying);
        fabric = new InstallPicker(this, "Fabric", ShowFabric, ClearFabric, RestoreFabric, token, modifying: modifying);
        api = new InstallPicker(this, "Fabric API", ShowApi, ClearApi, RestoreApi, token, modifying: modifying);
        form.Children.Add(minecraft.View);
        form.Children.Add(notice);
        if (original?.Notice != null) form.Children.Add(Card(Hint(original.Notice)));
        form.Children.Add(warning);
        form.Children.Add(bridgeHint);
        form.Children.Add(originsHint);
        form.Children.Add(remapHint);
        form.Children.Add(optiHint);
        void AddPicker(string title)
        {
            var picker = new InstallPicker(this, title, () => ShowComponent(title),
                () => ChooseComponent(null), () => ChooseComponent(originalComponent), token, modifying: modifying);
            alternatives.Add(title, picker);
            form.Children.Add(picker.View);
        }
        AddPicker("Forge");
        AddPicker("NeoForge");
        form.Children.Add(fabric.View);
        form.Children.Add(api.View);
        opti = new InstallPicker(this, "OptiFine", ShowOptiFine, () => ChooseOptiFine(null),
            () => ChooseOptiFine(originalOptiFine), token, modifying: modifying);
        form.Children.Add(opti.View);
        bridge = new InstallPicker(this, "OptiFabric", () => ShowBridge(false), ClearBridge,
            () => ShowBridge(true, restore: true), token, modifying: modifying);
        form.Children.Add(bridge.View);
        AddPicker("LiteLoader");
        AddPicker("Quilt");
        form.Children.Add(modifying
            ? new GlassPanel { Padding = new Thickness(18, 10), CornerRadius = new(14), Child = summary }
            : summary);
        start = AsyncBtn(caption, Start, true);
        var save = Glyph(Filled(original == null ? LegacyBaseIcons.IconButtonSave : LegacyBaseIcons.IconButtonEdit));
        save.Width = save.Height = 16;
        save.Margin = default;
        var command = Row(save, action);
        if (modifying) command.Spacing = 9;
        start.Content = command;
        start.Padding = modifying ? new Thickness(16, 6) : new Thickness(24, 9);
        start.MinHeight = modifying ? 38 : 42;
        start.CornerRadius = new CornerRadius(modifying ? 8 : 21);
        AutomationProperties.SetName(start, caption);
        bottom.Child = start;
        var previousEscape = escapeAction;
        bool Escape()
        {
            foreach (var picker in alternatives.Values.Concat([bridge, opti, api, fabric, minecraft]))
            {
                if (!picker.Open) continue;
                picker.Dismiss();
                return true;
            }
            return false;
        }
        escapeAction = Escape;
        form.DetachedFromVisualTree += (_, _) =>
        {
            if (escapeAction == Escape) escapeAction = previousEscape;
        };
        InstallTransition(form, 50);
        name.TextChanged += (_, _) => Validate();
        Enter(name, () => bottom.IsEnabled ? Start() : Task.CompletedTask);
        Update();
        if (selection.WantsFabric && selection.Loader == null) ShowFabric();
        return form;

        bool BaseChanged() => source != null && (source.Version != selection.Minecraft.Id || source.Fabric != selection.Loader ||
            originalComponent != selection.Component || originalOptiFine != selection.OptiFine);
        bool ApiPending() => keepApi && selection.Api == null && BaseChanged() && selection.Loader != null;
        bool SameBridge() => original?.Bridge != null && (selection.OptiFabric is { } choice
            ? StringComparer.OrdinalIgnoreCase.Equals(original.Bridge.Digest, choice.Hash)
            : keepBridge && !BaseChanged());
        bool ComponentsChanged() => original == null || BaseChanged() ||
            (selection.OptiFabric != null || original.Bridge != null) && !SameBridge() ||
            (selection.Api == null ? !keepApi && original.ApiName != null : !original.Matches(selection.Api));
        bool Ready() => !ApiPending() && (selection.Ready ||
            original != null && !ComponentsChanged() && selection.NeedsOptiFabric && SameBridge());
        bool Isolated() => source != null || selection.Api != null || selection.OptiFine != null && selection.HasLoader ||
            Data.IsolateNewGame(selection.HasLoader);

        void Validate()
        {
            if (!form.IsEnabled) return;
            bool renamed = original != null && name.Text != source!.Id;
            if (modifying)
            {
                nameActions.IsVisible = renamed;
                nameRow.ColumnSpacing = renamed ? 10 : 0;
            }
            oldName.IsVisible = renamed;
            restoreName.IsVisible = original == null ? name.Text != suggestion : renamed;
            bool changes = ComponentsChanged();
            action.Text = original == null ? caption : changes ? "安装为新实例" : renamed ? "重命名" : "开始修改";
            AutomationProperties.SetName(start, action.Text);
            try
            {
                if (original != null && !renamed)
                {
                    path.Text = source!.Folder;
                    ToolTip.SetTip(path, path.Text);
                    bottom.IsEnabled = false;
                    if (changes && Ready())
                        throw new IOException("修改组件需要新建实例，请使用其他名称。原实例将完整保留。");
                    notice.IsVisible = false;
                    return;
                }
                var folder = Downloads.NewTarget(root, name.Text ?? "");
                if (original != null)
                {
                    path.Text = folder;
                    ToolTip.SetTip(path, folder);
                    if (changes && PackGuard.Locked(PackFeature.Create)) throw new IOException(PackGuard.Reason(PackFeature.Create));
                }
                notice.IsVisible = false;
                bottom.IsEnabled = Ready() && !asking && !recommending;
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                issue.Text = error.Message;
                notice.IsVisible = true;
                bottom.IsEnabled = false;
            }
        }

        void Update()
        {
            string version = selection.Minecraft.Id;
            string? loader = selection.Loader;
            bool changed = ComponentsChanged();
            bool pending = selection.Pending || selection.PreferredOptiFine != null && selection.OptiFine == null;
            string next = version + (loader == null ? "" : "-Fabric " + loader.Split('+')[0]);
            if (selection.Component is { } extra) next += "-" + extra.Name + " " + extra.Version;
            if (selection.OptiFine != null) next += "-OptiFine " + OptiFineName(selection.OptiFine);
            if (original != null && (!changed || pending)) next = source!.Id;
            else if (next == source?.Id) next += "-2";
            if (suggestion.Length == 0 || name.Text == suggestion && !pending) name.Text = next;
            if (pending && suggestion.Length > 0) next = suggestion;
            suggestion = next;
            if (source == null || source.Logo == null && Data.For(source).DisplayIcon == null)
                icon.Source = Asset(ComponentIcon(selection.RequestedComponent?.Name ??
                    (selection.WantsFabric ? "Fabric" : selection.PreferredOptiFine != null ? "OptiFine" : "Minecraft")));
            bool allowGame = original == null || !PackGuard.Locked(PackFeature.Minecraft);
            bool allowLoader = !PackGuard.Locked(PackFeature.Loader);
            minecraft.Update(version, version, allowGame, false, allowGame && version != id,
                version == id ? null : id);
            bool loaderChanged = original != null && !pending && source!.Fabric != loader;
            var none = original == null ? "未选择" : "可以添加";
            bool supportsFabric = Downloads.SupportsComponent(version, "Fabric");
            var label = loader ?? (selection.WantsFabric ? "请选择版本" : loaderChanged ? "移除" : supportsFabric ? none : "不兼容");
            bool compatibleFabric = selection.OptiFine == null || Downloads.AllowsOptiFine(version, "Fabric");
            fabric.Update(loader, compatibleFabric ? label : "与 OptiFine 不兼容", allowLoader && supportsFabric && compatibleFabric, allowLoader && selection.WantsFabric,
                allowLoader && loaderChanged && source?.Fabric != null, loaderChanged ? source!.Fabric ?? "无" : null);
            var activeApi = selection.Api?.Version ?? (keepApi && !ApiPending() ? original?.ApiName : null);
            bool apiChanged = original != null && !ApiPending() && !pending &&
                (selection.Api != null ? !original.Matches(selection.Api) : !keepApi && original.ApiName != null);
            var apiLabel = activeApi ?? (recommending ? "正在选择推荐版本" : apiChanged ? "移除" : loader == null ? "请先选择 Fabric" :
                selection.PreferredApiId == null && !ApiPending() ? none : "请重新选择版本");
            bool canPickApi = allowLoader && loader != null;
            api.Update(selection.Api?.VersionId ?? activeApi, apiLabel, canPickApi,
                canPickApi && (keepApi || selection.PreferredApiId != null),
                canPickApi && apiChanged && original?.ApiName != null && version == id,
                apiChanged ? original!.ApiName ?? "无" : null);
            bool snap = TopLevel.GetTopLevel(form) == null;
            Reveal(api.View, loader != null || original?.ApiName != null, snap);
            foreach (var (key, picker) in alternatives)
            {
                string? before = originalComponent?.Name == key ? originalComponent.Version : null;
                bool wanted = selection.RequestedComponent?.Name == key;
                bool supported = Downloads.SupportsComponent(version, key);
                string? current = wanted ? selection.Component?.Version : null;
                bool differs = modifying && before != current && !pending;
                var text = current ?? (wanted ? "请选择版本" : before != null ? "移除" : supported ? none : "不兼容");
                picker.Update(current, text, supported && allowLoader, wanted && allowLoader,
                    differs && before != null && allowLoader && version == id, differs ? before ?? "无" : null);
                Reveal(picker.View, key == "Forge" || supported || before != null || wanted, snap);
            }
            bool canOpti = !selection.Pending && Downloads.AllowsOptiFine(version,
                selection.WantsFabric ? "Fabric" : selection.RequestedComponent?.Name);
            bool changedOpti = modifying && !pending && originalOptiFine != selection.OptiFine;
            opti.Update(selection.OptiFine, OptiFineName(selection.OptiFine) ??
                (selection.PreferredOptiFine != null ? "请重新选择" : originalOptiFine != null ? "移除" :
                    canOpti ? none : "不兼容"), allowLoader && canOpti, allowLoader && selection.PreferredOptiFine != null,
                allowLoader && changedOpti && originalOptiFine != null && version == id && originalComponent == selection.Component,
                changedOpti ? OptiFineName(originalOptiFine) ?? "无" : null);
            bool old = selection.NeedsOrigins;
            string? chosen = selection.OptiFabric?.Version ?? (SameBridge() ? original?.Bridge?.Display : null);
            bridge.Update(chosen, chosen ?? (old ? "请手动下载 OptiFabric Origins" : "请选择版本"),
                selection.NeedsOptiFabric && allowLoader, chosen != null && allowLoader,
                original?.Bridge != null && !SameBridge() && selection.NeedsOptiFabric && version == id && allowLoader,
                modifying && !SameBridge() && chosen != null ? original?.Bridge?.Display ?? "无" : null);
            Reveal(bridge.View, selection.FabricWithOptiFine, snap);
            Reveal(bridgeHint, selection.NeedsOptiFabric && chosen == null, snap);
            Reveal(originsHint, old, snap);
            bool remapping = OptiFabricRemapping.Matches(version, loader, selection.OptiFine, activeApi, chosen);
            Reveal(remapHint, remapping, snap);
            Reveal(optiHint, !remapping && selection.OptiFine != null && (loader != null || selection.Component?.Name is "Forge" or "NeoForge")
                && !old, snap);
            Reveal(warning, loader != null && selection.PreferredApiId == null && !keepApi && !recommending, snap);
            destination.Text = selection.Api != null ? "安装到独立游戏目录。将校验 Fabric API 与所选组件的兼容性。"
                : Isolated() ? "使用独立游戏目录" : "共用游戏目录、存档与模组";
            if (original != null)
                destination.Text = changed ? "更改组件将安装为独立的新实例。存档、其他模组和设置不会自动复制。"
                    : source!.Id + "  ·  " + (source.Isolated ? "独立游戏目录" : "共享游戏目录") + "  ·  Java " + source.Java;
            if (!Ready())
                destination.Text = selection.Pending ? LauncherText.Format("请选择 {0} 版本或取消选择。", selection.RequestedComponent?.Name ?? "Fabric") :
                    selection.PreferredOptiFine != null && selection.OptiFine == null ? "请重新选择 OptiFine 版本或取消选择。" :
                    selection.NeedsOptiFabric && selection.OptiFabric == null ? "请先选择兼容的 OptiFabric 版本。" :
                    "请重新选择 Fabric API 版本或取消选择。";
            destination.Text = LauncherText.Get(destination.Text ?? "");
            Validate();
        }

        void ShowMinecraft()
        {
            void Choices(Release[] versions)
            {
                catalog = versions;
                minecraft.Choices(versions.Where(item => item.Installable)
                    .Select(item => new InstallChoice(item.Id, item.Name, item.Date, "Grass", () => ChooseMinecraft(item))).ToArray());
            }
            if (catalog.Length > 0) Choices(catalog);
            else _ = minecraft.Read(Downloads.BrowseVersions, Choices);
        }

        void RestoreMinecraft()
        {
            if (original == null) { ChooseMinecraft(initial); return; }
            minecraft.Collapse();
            fabric.Reset();
            api.Reset();
            selection = new InstallConfiguration(initial, false, source!.Fabric);
            selection.SelectFabric(source.Fabric);
            ResetComponents();
            if (originalComponent != null) selection.SelectComponent(originalComponent);
            keepBridge = original.Bridge != null;
            RestoreOptiFine();
            recommendApi = source.Fabric == null;
            keepApi = original.ApiName != null;
            Update();
        }

        void ChooseMinecraft(Release release)
        {
            if (release.Id == selection.Minecraft.Id) return;
            minecraft.Collapse();
            fabric.Reset();
            api.Reset();
            ResetComponents();
            selection.ChangeMinecraft(release);
            Update();
            if (selection.WantsFabric && Downloads.SupportsComponent(release.Id, "Fabric")) ShowFabric();
            else if (selection.RequestedComponent is { } requested && Downloads.SupportsComponent(release.Id, requested.Name))
                ShowComponent(requested.Name);
            else if (!selection.Pending && selection.PreferredOptiFine != null) ShowOptiFine();
        }

        void ResetComponents()
        {
            opti.Reset();
            bridge.Reset();
            foreach (var picker in alternatives.Values) picker.Reset();
        }

        void ChooseComponent(LoaderComponent? candidate)
        {
            fabric.Reset();
            api.Reset();
            ResetComponents();
            keepApi = false;
            recommendation++;
            recommending = recommendApi = false;
            selection.SelectComponent(candidate);
            if (candidate?.Name == "Quilt") selection.SelectOptiFine(null);
            Update();
            if (selection.PreferredOptiFine != null && selection.OptiFine == null) ShowOptiFine();
        }

        void ShowComponent(string title)
        {
            var picker = alternatives[title];
            string game = selection.Minecraft.Id;
            _ = picker.Read(ct => Downloads.ComponentVersions(game, title, ct), candidates =>
            {
                bool resolving = selection.RequestedComponent?.Name == title && selection.Component == null;
                bool found = resolving && candidates.Any(c => c.Version == selection.RequestedComponent!.Version);
                if (found) selection.SelectComponent(selection.RequestedComponent);
                var rows = candidates.Select(row => new InstallChoice(row.Version, row.Version,
                    row.Stable ? "稳定版" : "测试版", ComponentIcon(title), () =>
                    ChooseComponent(new LoaderComponent(title, row.Version)),
                    title is "Forge" or "NeoForge" ? new(game, title, row.Version) : null)).ToArray();
                Update();
                picker.Choices(rows, resolving && !found ? LauncherText.Format("原 {0} 版本不适用于 Minecraft {1}，请重新选择。", title, game) : null, !found);
                if (found && selection.PreferredOptiFine != null && selection.OptiFine == null) ShowOptiFine();
            });
        }

        void ChooseOptiFine(string? file)
        {
            opti.Reset();
            bridge.Reset();
            selection.SelectOptiFine(file);
            RefreshBridge();
        }

        void RestoreOptiFine()
        {
            if (originalOptiFine != null && !selection.Pending && Downloads.AllowsOptiFine(id,
                    selection.WantsFabric ? "Fabric" : originalComponent?.Name))
                selection.SelectOptiFine(originalOptiFine);
        }

        void ClearBridge()
        {
            bridge.Reset();
            keepBridge = false;
            selection.SelectOptiFabric(null);
            Update();
        }

        void RefreshBridge()
        {
            Update();
            if (selection.NeedsOptiFabric && selection.OptiFabric == null && !bridge.Loading &&
                (!SameBridge() || ComponentsChanged()) && !PackGuard.Locked(PackFeature.Loader))
                ShowBridge(true);
        }

        void ShowBridge(bool recommend, bool restore = false)
        {
            if (!selection.NeedsOptiFabric) return;
            string version = selection.Minecraft.Id;
            _ = bridge.Read(ct => Downloads.OptiFabricVersions(version, ct), choices =>
            {
                if (recommend && !asking && form.IsEnabled)
                {
                    var pick = (restore || keepBridge) && original?.Bridge != null
                        ? choices.FirstOrDefault(row => StringComparer.OrdinalIgnoreCase.Equals(row.Hash, original.Bridge.Digest))
                        : choices[0];
                    if (pick != null) selection.SelectOptiFabric(pick);
                }
                var rows = choices.Select(item => new InstallChoice(item.Version, item.Version, item.FileName, "OptiFabric",
                    () => { selection.SelectOptiFabric(item); Update(); })).ToArray();
                Update();
                bridge.Choices(rows, null, !recommend || selection.OptiFabric == null);
            });
        }

        void ShowOptiFine()
        {
            string game = selection.Minecraft.Id;
            var component = selection.Loader == null ? selection.Component : new LoaderComponent("Fabric", selection.Loader);
            if (!Downloads.AllowsOptiFine(game, component?.Name)) return;
            _ = opti.Read(ct => Downloads.OptiFineVersions(game, component, ct), candidates =>
            {
                bool resolving = selection.PreferredOptiFine != null && selection.OptiFine == null;
                bool found = resolving && candidates.Any(c => c.Version == selection.PreferredOptiFine);
                if (found) selection.SelectOptiFine(selection.PreferredOptiFine);
                var rows = candidates.Select(row => new InstallChoice(row.Version, OptiFineName(row.Version)!,
                    string.IsNullOrWhiteSpace(row.Detail) ? (row.Stable ? "稳定版" : "预览版") : row.Detail, "GrassPath",
                    () => ChooseOptiFine(row.Version), new(game, "OptiFine", row.Version, component))).ToArray();
                RefreshBridge();
                opti.Choices(rows, resolving && !found ? "原 OptiFine 不兼容，请重新选择或移除。" : null, !found);
            });
        }

        void ClearFabric()
        {
            bridge.Reset();
            fabric.Reset();
            api.Reset();
            keepApi = false;
            recommendApi = original != null;
            selection.SelectFabric(null);
            Update();
        }

        void RestoreFabric()
        {
            if (source?.Fabric == null) { ClearFabric(); return; }
            ResetComponents();
            fabric.Reset();
            api.Reset();
            if (original != null && selection.Minecraft.Id == id)
            {
                selection.SelectFabric(source.Fabric);
                RefreshApi();
                return;
            }
            selection.RequestFabric(source.Fabric);
            Update();
            ShowFabric();
        }

        void ShowFabric()
        {
            var game = selection.Minecraft.Id;
            _ = fabric.Read(ct => Downloads.FabricVersions(game, ct), versions =>
            {
                bool resolving = selection.WantsFabric && selection.Loader == null;
                bool picked = resolving && selection.ResolveFabric(versions);
                if (resolving && !picked && original != null && game != id &&
                    versions.FirstOrDefault(row => row.Stable) is { } fallback)
                {
                    selection.SelectFabric(fallback.Version);
                    picked = true;
                }
                var message = resolving && !picked ? "没有找到原选版本或稳定版，请手动选择 Fabric 版本。" : null;
                var rows = versions.Select(row => new InstallChoice(row.Version, row.Version,
                    row.Stable ? "稳定版" : "测试版", "Fabric", () =>
                    {
                        ResetComponents();
                        selection.SelectFabric(row.Version);
                        RefreshApi();
                    })).ToArray();
                Update();
                fabric.Choices(rows, message, !picked);
                if (picked) RefreshApi();
            });
        }

        void RefreshApi()
        {
            RefreshBridge();
            if (selection.PreferredOptiFine != null && selection.OptiFine == null && !opti.Loading) ShowOptiFine();
            if ((selection.PreferredApiId != null && selection.Api == null || ApiPending()) && !api.Loading) ShowApi();
            else if (recommendApi && !api.Loading && !keepApi && selection.Api == null && !PackGuard.Locked(PackFeature.Loader))
            {
                recommendApi = false;
                _ = LookupApi(true);
            }
        }

        void ClearApi()
        {
            api.Reset();
            keepApi = false;
            recommendApi = false;
            selection.SelectApi(null);
            RefreshBridge();
        }

        void RestoreApi()
        {
            if (original?.ApiName == null || selection.Minecraft.Id != id || selection.Loader == null) return;
            api.Reset();
            keepApi = true;
            selection.SelectApi(null);
            RefreshApi();
        }

        void ShowApi() => _ = LookupApi(false);

        async Task LookupApi(bool recommend)
        {
            if (selection.Loader == null) return;
            string game = selection.Minecraft.Id;
            int request = ++recommendation;
            recommending = recommend;
            if (recommend) Update();
            try
            {
                await api.Read(async ct => (await Catalog.Files("fabric-api", game, true, ct))
                    .Where(item => item.Loaders.Contains("Fabric") && item.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    .ToArray(), files =>
                {
                    bool resolving = selection.Api == null && (selection.PreferredApiId != null || ApiPending());
                    var choice = resolving ? files.FirstOrDefault(file => keepApi ? original!.Matches(file) :
                        file.VersionId == selection.PreferredApiId) : null;
                    if (recommend && !asking && form.IsEnabled && selection.Loader != null && selection.Api == null)
                        choice = files.FirstOrDefault(file => file.Channel == "Release");
                    if (choice != null) selection.SelectApi(choice);
                    var message = resolving && choice == null ? "未找到相同的 Fabric API 文件，请重新选择或移除。" : null;
                    var rows = files.Select(item => new InstallChoice(item.VersionId, item.Version,
                        item.Published?.ToLocalTime().ToString("yyyy-MM-dd") ?? item.Channel, item.Channel,
                        () => { keepApi = original?.Matches(item) == true; selection.SelectApi(item); RefreshBridge(); })).ToArray();
                    Update();
                    api.Choices(rows, message, choice == null);
                });
            }
            finally
            {
                if (recommend && request == recommendation && !token.IsCancellationRequested)
                {
                    recommending = false;
                    Update();
                }
            }
        }

        async Task Start()
        {
            Validate();
            if (asking || !form.IsEnabled || !bottom.IsEnabled || token.IsCancellationRequested || vm.Root != root) return;
            if (vm.Running) throw new IOException("请先退出游戏。");
            var target = name.Text!;
            var selected = selection.Minecraft;
            var chosenLoader = selection.Loader;
            var alternative = selection.Component;
            var optiFine = selection.OptiFine;
            var selectedBridge = selection.OptiFabric;
            bool origins = selection.NeedsOrigins;
            var component = selection.Api;
            void GuardComponents()
            {
                if (source?.Fabric != chosenLoader || originalComponent != alternative ||
                    originalOptiFine != optiFine || selectedBridge != null || component != null || original?.ApiName != null && !keepApi)
                    PackGuard.ThrowIfLocked(PackFeature.Loader);
            }
            var workers = Data.Parallelism;
            bool isolated = Isolated();
            bool Unchanged() => root == vm.Root && target == name.Text && selection.Minecraft == selected &&
                selection.Loader == chosenLoader && selection.Component == alternative && selection.OptiFine == optiFine &&
                selection.OptiFabric == selectedBridge && selection.Api == component && Ready();
            if (origins && ComponentsChanged())
            {
                asking = true;
                bottom.IsEnabled = false;
                try
                {
                    if (!await vm.Confirm("OptiFabric Origins",
                        "安装结束后，请在 Mod 下载中搜索 OptiFabric Origins 并下载，否则 OptiFine 会无法使用！") ||
                        token.IsCancellationRequested || !Unchanged()) return;
                }
                finally { asking = false; if (!token.IsCancellationRequested) Validate(); }
            }
            if (original != null && source != null)
            {
                Pages.Worlds.CheckSelection(source, token);
                original.Folder.Validate();
                bool changeComponents = ComponentsChanged();
                asking = true;
                bottom.IsEnabled = false;
                try
                {
                    if (!changeComponents)
                    {
                        await Pages.Instances.RenameInstanceAsync(source, target);
                        return;
                    }
                    void CheckRestrictions()
                    {
                        PackGuard.ThrowIfLocked(PackFeature.Create);
                        if (selected.Id != source.Version) PackGuard.ThrowIfLocked(PackFeature.Minecraft);
                        GuardComponents();
                    }
                    CheckRestrictions();
                    if (!await Pages.Instances.ConfirmModifiedInstance(source, original, target, selected.Id, chosenLoader, alternative, optiFine, selectedBridge, component, token)) return;
                    Pages.Worlds.CheckSelection(source, token);
                    original.Folder.Validate();
                    CheckRestrictions();
                    if (!Unchanged())
                        throw new IOException("安装选项已更改，请重新确认。");
                    Downloads.NewTarget(root, target);
                }
                finally
                {
                    asking = false;
                    if (!token.IsCancellationRequested) Validate();
                }
            }
            GuardComponents();
            var rootOwner = Directory.Exists(root) ? PCLCS.Applications.DirectoryBinding.Capture(root) : null;
            var queue = vm.JobQueue;
            var task = queue.Enqueue(new("安装 " + target, (progress, ct) =>
            {
                rootOwner?.Validate();
                original?.Folder.Validate();
                return Downloads.Install(root, target, selected.Id, chosenLoader, workers, progress, ct,
                    isolated: isolated, selected: selected.Installable ? selected : null, fabricApi: component,
                    component: alternative, optiFine: optiFine, optiFabric: selectedBridge, manualOrigins: origins, javaSource: vm.Services.Java);
            }, vm.AfterInstall(root, target), Access: JobAccess.Install(root, target)));
            form.IsEnabled = false;
            var detail = SingleLine("", 12);
            var progressBar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4 };
            var status = Stack(detail, progressBar);
            status.Width = Math.Clamp(documentHost.Bounds.Width - 186, 100, 270);
            status.Spacing = 5;
            var cancel = Symbol("M5,5 L19,19 M19,5 L5,19", "取消本次安装", () => queue.Cancel(task));
            var tasks = Symbol(Icon(Route.Tasks), "查看全部任务", () => Go(Route.Tasks));
            bottom.Child = new GlassPanel { Child = Row(status, tasks, cancel), Padding = new Thickness(16, 6, 8, 6) };
            void Progress()
            {
                if (token.IsCancellationRequested) return;
                detail.Text = Workbench.DescribeJob(task);
                ToolTip.SetTip(detail, detail.Text);
                progressBar.IsIndeterminate = task.Fraction == null;
                progressBar.Value = task.Fraction ?? 0;
                cancel.IsEnabled = task.CanCancel;
            }
            vm.JobProgressChanged += Progress;
            try
            {
                Progress();
                await task.Completion;
            }
            finally
            {
                vm.JobProgressChanged -= Progress;
                if (!token.IsCancellationRequested)
                {
                    bottom.Child = start;
                    form.IsEnabled = true;
                    Validate();
                    if (task.State == DesktopJobState.Failed)
                    {
                        issue.Text = task.Error;
                        notice.IsVisible = true;
                    }
                }
            }
        }
    }
}
