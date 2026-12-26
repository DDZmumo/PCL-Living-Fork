// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using JsonSerializer = System.Text.Json.JsonSerializer;
using JsonException = System.Text.Json.JsonException;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MeloongCore;
using PCLCS;

namespace PCL;

/// <summary>CE shares a single folder as a JSON array of raw project IDs, without platform or metadata.</summary>
internal static class FavoriteShare {
    private static ResourcePlatforms Provider(string id) =>
        int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth;

    internal static ResourceFavoriteIdentity[] Parse(string code) {
        if (code.Length > 256 * 1024) throw new InvalidDataException();
        var ids = JsonSerializer.Deserialize<string[]>(code);
        if (ids is null || ids.Length == 0 || ids.Length > ResourceFavoriteStore.MaxCount) throw new InvalidDataException();
        var seen = new HashSet<ResourceFavoriteIdentity>();
        foreach (var raw in ids) {
            if (string.IsNullOrEmpty(raw) || !ResourceFavoriteIdentity.TryCreate(Provider(raw), raw, out var id))
                throw new InvalidDataException();
            seen.Add(id);
        }
        return seen.ToArray();
    }

    internal static string Encode(IEnumerable<ResourceFavoriteIdentity> entries) {
        var ids = entries.Distinct().ToArray();
        // CE uses Int32.TryParse. Never silently turn a numeric Modrinth ID into a different project.
        if (ids.Any(id => Provider(id.ProjectId) != id.Platform)) throw new InvalidDataException();
        return JsonSerializer.Serialize(ids.Select(id => id.ProjectId));
    }

    internal static ResourceFavorite[] Resolve(ResourceFavoriteIdentity[] ids, IReadOnlyList<ResourceFavorite> local,
        Func<IEnumerable<string>, ResourcePlatforms, IEnumerable<ResourceProject>> fetch) {
        var known = local.ToDictionary(item => item.Identity);
        foreach (var platform in ids.Where(id => !known.ContainsKey(id)).GroupBy(id => id.Platform)) {
            foreach (var batch in platform.Chunk(50)) {
                try {
                    foreach (var project in fetch(batch.Select(id => id.ProjectId), platform.Key)) {
                        if (!ResourceFavorites.CanFavorite(project) ||
                            !ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out var id) || !batch.Contains(id)) continue;
                        known.TryAdd(id, ResourceFavorites.Capture(project));
                    }
                } catch (Exception ex) {
                    // Keep previously resolved entries. The user explicitly approves any partial import.
                    Logger.Warn(ex, "读取收藏分享码中的项目失败", LogBehavior.None);
                }
            }
        }
        return ids.Where(known.ContainsKey).Select(id => known[id]).ToArray();
    }
}

/// <summary>One workflow for the two shells. All writes go through the shared, locked favorite store.</summary>
internal static class FavoriteFolders {
    private static string T(string text) => LauncherText.Get(text);
    private static void Fail(Exception error) {
        Logger.Warn(error, "收藏夹操作失败", LogBehavior.None);
        ModMain.Hint(error is ArgumentException or InvalidOperationException or InvalidDataException
            ? T(error.Message) : T("收藏夹操作失败，请检查文件权限后重试。"), ModMain.HintType.Red);
    }

    private static string? Name(string? initial = null) {
        var name = ModMain.MyMsgBoxInput(T(initial is null ? "新建收藏夹" : "重命名收藏夹"),
            T("收藏夹名称"), initial ?? "", [new ValidateNullOrWhiteSpace(), new ValidateLength(1, ResourceFavoriteStore.MaxGroupNameLength)]);
        return name is null ? null : ResourceFavoriteStore.ValidateGroupName(name);
    }

    internal static void Click(FrameworkElement anchor, ResourceProject project, ResourceVersion? version = null) {
        var store = ResourceFavorites.Store;
        if (!ResourceFavorites.CanFavorite(project) || !ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out var id)) return;
        var groups = store.Groups;
        if (groups.Count == 0) { ResourceFavorites.Toggle(project, version); return; }
        bool saved = store.Contains(id);
        var actions = new List<(string Label, string Icon, Action Run)>();
        void Command(string label, string icon, Action run) => actions.Add((label, icon, run));
        if (!saved) Command(T("默认收藏夹"), ModBase.Logo.IconButtonLikeLine, () => Save("", true));
        foreach (var group in groups) {
            var member = store.InGroup(group.Name, id);
            Command(LauncherText.Format(member ? "移出「{0}」" : "加入「{0}」", group.Name),
                member ? ModBase.Logo.IconButtonLikeFill : ModBase.Logo.IconButtonLikeLine, () => Save(group.Name, !member));
        }
        Command(T("新建收藏夹"), ModBase.Logo.IconButtonOpen, () => Save(null, true));
        if (saved) Command(T("从所有收藏夹取消收藏"), ModBase.Logo.IconButtonDelete, () => Save(null, false));
        // A long list uses the shell's scrollable chooser, so groups cannot fall off screen.
        if (actions.Count > 8 || groups.Any(g => g.Name.Length > 22)) {
            if (Select(actions.Select(item => item.Label), T("管理收藏夹")) is int index && index >= 0 && index < actions.Count)
                actions[index].Run();
            return;
        }
#if PCLLF_CLASSIC
        var menu = new ContextMenu();
        foreach (var option in actions) {
            var item = new MyMenuItem { Header = option.Label, Icon = option.Icon };
            item.Click += (_, _) => option.Run();
            menu.Items.Add(item);
        }
        ClassicAccountOps.ShowMenu(menu, anchor);
#else
        GlassChoicePopup.Show(anchor, actions.Select(item => new GlassChoicePopup.Option(item.Label, item.Run, item.Icon)).ToArray());
#endif
        async void Save(string? name, bool add) {
            using var lease = store.TryBeginToggle(id);
            if (lease is null) return;
            try {
                if (name is null && !add) {
                    await Task.Run(() => { if (!store.TryRemove([id], out _, out var error)) throw error!; });
                    return;
                }
                if (name is null) {
                    name = Name();
                    if (name is null) return;
                    if (groups.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("收藏夹名称已存在。");
                }
                if (saved && !add) await RemoveAsync(store, name, [id]);
                else {
                    var value = ResourceFavorites.Capture(project, version);
                    await Task.Run(() => store.ImportGroup(name, [value]));
                    ModMain.Hint(LauncherText.Format("已加入「{0}」。", name == "" ? T("默认收藏夹") : name), ModMain.HintType.Green);
                }
            } catch (Exception error) { Fail(error); }
        }
    }

    internal static async Task<string?> ManageAsync(ResourceFavoriteStore store, string? current, string action) {
        try {
            switch (action) {
                case "create":
                    if (Name() is { } name) {
                        await Task.Run(() => store.CreateGroup(name));
                        return name;
                    }
                    break;
                case "rename" when !string.IsNullOrEmpty(current):
                    if (Name(current) is { } next && next != current) {
                        await Task.Run(() => store.RenameGroup(current, next));
                        return next;
                    }
                    break;
                case "delete" when !string.IsNullOrEmpty(current):
                    if (ModMain.MyMsgBox(LauncherText.Format("删除收藏夹「{0}」？其中的资源仍会保留在全部收藏中。", current),
                        T("删除收藏夹"), T("删除"), T("取消"), IsWarn: true) != 1) break;
                    await Task.Run(() => store.DeleteGroup(current));
                    return null;
                case "import": return await ImportAsync(store, current);
                case "export":
                    CopyCode(store.Snapshot.Select(item => item.Identity).Where(id => store.InGroup(current, id)).ToArray());
                    break;
            }
        } catch (Exception error) { Fail(error); }
        return current;
    }

    private static int? Select(IEnumerable<string> choices, string title) {
#if PCLLF_CLASSIC
        return ModMain.MyMsgBoxSelect(choices.Select(text => (IMyRadio)new MyRadioBox { Text = text }), title, T("确定"), T("取消"));
#else
        return ModMain.SelectChoice(choices.Select(text => new DialogChoice(text)), title, T("确定"), T("取消"));
#endif
    }

    private static string? Choose(ResourceFavoriteStore store, string title, string? preferred = null) {
        var groups = store.Groups.OrderByDescending(g => g.Name == preferred).ToArray();
        if (groups.Length == 0) return Name();
        var choices = groups.Select(g => $"{g.Name} ({g.Members.Count})").Append("＋ " + T("新建收藏夹"));
        var selected = Select(choices, title);
        if (selected is not int index || index < 0) return null;
        return index == groups.Length ? Name() : groups[index].Name;
    }

    internal static async Task<bool> AddAsync(ResourceFavoriteStore store, IReadOnlyCollection<ResourceFavoriteIdentity> ids) {
        try {
            var selected = ids.ToArray();
            var name = Choose(store, T("添加到收藏夹"));
            if (name is null) return false;
            bool exists = store.Groups.Any(g => g.Name == name);
            await Task.Run(() => {
                if (exists) store.SetGroupMembers(name, selected, true);
                else store.CreateGroup(name, selected);
            });
            ModMain.Hint(LauncherText.Format("已加入「{0}」。", name), ModMain.HintType.Green);
            return true;
        } catch (Exception error) { Fail(error); return false; }
    }

    internal static async Task<bool> RemoveAsync(ResourceFavoriteStore store, string name, IReadOnlyCollection<ResourceFavoriteIdentity> ids) {
        try {
            var selected = ids.ToArray();
            await Task.Run(() => store.SetGroupMembers(name, selected, false));
            ModMain.Hint(LauncherText.Format("已移出「{0}」，仍保留在全部收藏中。", name), ModMain.HintType.Green);
            return true;
        } catch (Exception error) { Fail(error); return false; }
    }

    internal static void CopyCode(IReadOnlyCollection<ResourceFavoriteIdentity> ids) {
        if (ids.Count == 0) { ModMain.Hint(T("收藏夹为空。")); return; }
        try {
            Clipboard.SetText(FavoriteShare.Encode(ids));
            ModMain.Hint(LauncherText.Format("已复制 {0} 个项目的分享码，可在 PCL-CE 中导入。", ids.Count), ModMain.HintType.Green);
        } catch (InvalidDataException) {
            ModMain.Hint(T("所选项目包含 PCL-CE 无法区分的平台 ID，请取消勾选后重试。"), ModMain.HintType.Red);
        } catch (Exception error) { Fail(error); }
    }

    private static async Task<string?> ImportAsync(ResourceFavoriteStore store, string? current) {
        var code = ModMain.MyMsgBoxInput(T("导入分享码"), T("粘贴 LF 或 PCL-CE 的收藏分享码。仅缺少的项目会联网查询。"), "");
        if (string.IsNullOrWhiteSpace(code)) return current;
        ResourceFavoriteIdentity[] ids;
        try { ids = FavoriteShare.Parse(code); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) {
            ModMain.Hint(T("分享码无效，请粘贴包含 1 至 2000 个项目 ID 的数组。"), ModMain.HintType.Red);
            return current;
        }
        var name = Choose(store, LauncherText.Format("导入 {0} 个项目到收藏夹", ids.Length), current);
        if (name is null) return current;
        ModMain.Hint(T("正在读取收藏项目信息……"));
        var resolved = await Task.Run(() => FavoriteShare.Resolve(ids, store.Snapshot, ResourceProject.FromProjectIds));
        if (resolved.Length == 0) {
            ModMain.Hint(T("未找到可导入的资源，请检查网络和分享码。"), ModMain.HintType.Red);
            return current;
        }
        if (resolved.Length < ids.Length && ModMain.MyMsgBox(
            LauncherText.Format("有 {0} 个项目未能读取。仅导入已找到的 {1} 个项目？", ids.Length - resolved.Length, resolved.Length),
            T("导入分享码"), T("导入"), T("取消")) != 1) return current;
        await Task.Run(() => store.ImportGroup(name, resolved));
        ModMain.Hint(LauncherText.Format("已合并到「{0}」，重复项目自动保留原有信息。", name), ModMain.HintType.Green);
        return name;
    }
}
