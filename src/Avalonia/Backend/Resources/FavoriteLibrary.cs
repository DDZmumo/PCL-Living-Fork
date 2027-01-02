// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorkspaceData
{
    // Folder remains the first membership for old readers. The default folder
    // contains only ungrouped projects, like ResourceFavoriteCatalog.
    public bool InFavoriteFolder(Favorite item, string folder) =>
        folder == "" || item.Folder == folder || item.AdditionalFolders?.Contains(folder) == true;

    private Favorite SetFolders(Favorite item, IEnumerable<string> names)
    {
        var groups = names.Where(name => name != Collections[0]).Distinct().ToArray();
        return item with { Folder = groups.FirstOrDefault() ?? Collections[0], AdditionalFolders = groups.Length > 1 ? groups[1..] : null };
    }

    private static IEnumerable<string> Memberships(Favorite item) =>
        (item.AdditionalFolders ?? []).Prepend(item.Folder);

    public string CreateFavoriteFolder(string value, string? rename = null)
    {
        var name = ResourceFavoriteStore.ValidateGroupName(value);
        if (Collections.Any(n => n != rename && StringComparer.OrdinalIgnoreCase.Equals(n, name)))
            throw new IOException("已有同名收藏夹。");
        if (rename == null)
        {
            if (Collections.Count > ResourceFavoriteStore.MaxGroups) throw new IOException("收藏夹数量已达上限。");
            Collections.Add(name);
        }
        else
        {
            var index = Collections.IndexOf(rename);
            if (index <= 0) throw new IOException("不能重命名此收藏夹。");
            Favorites = Favorites.Select(item => InFavoriteFolder(item, rename)
                ? SetFolders(item, Memberships(item).Select(n => n == rename ? name : n)) : item).ToList();
            Collections[index] = name;
        }
        return name;
    }

    public void ChangeMembership(string folder, IReadOnlySet<string> ids, bool add)
    {
        if (Collections.IndexOf(folder) <= 0) throw new IOException("请选择自建收藏夹。");
        Favorites = Favorites.Select(item => !ids.Contains(item.Id) ? item :
            SetFolders(item, add ? Memberships(item).Append(folder) : Memberships(item).Where(n => n != folder))).ToList();
    }

    public void DeleteFavoriteFolder(string folder)
    {
        ChangeMembership(folder, Favorites.Select(f => f.Id).ToHashSet(), false);
        Collections.Remove(folder);
    }

    public void RemoveFavorites(IReadOnlySet<string> ids)
    {
        foreach (var item in Favorites.Where(item => ids.Contains(item.Id)))
        {
            if (string.IsNullOrWhiteSpace(item.Note)) ProjectNotes.Remove(item.Id);
            else ProjectNotes[item.Id] = item.Note;
        }
        Favorites.RemoveAll(item => ids.Contains(item.Id));
    }

    public void ImportFavorites(IEnumerable<Favorite> incoming, string? destination = null)
    {
        if (destination != null && !Collections.Contains(destination)) throw new IOException("收藏夹已更改，请重试。");
        var groups = new List<string>(Collections);
        var additions = new List<Favorite>();
        var ids = Favorites.Select(item => item.Id).ToHashSet();
        var imported = new HashSet<string>();
        foreach (var item in incoming)
        {
            if (item == null || string.IsNullOrEmpty(item.Id) ||
                item.Type is not ("mod" or "shader" or "modpack" or "resourcepack" or "datapack" or "map") ||
                string.IsNullOrWhiteSpace(item.Title) || item.Description == null || item.Note == null ||
                item.Note.Length > ResourceNoteStore.MaxLength)
                throw new InvalidDataException("收藏内容无效，未导入。");
            _ = CatalogIdentity.Parse(item.Id);
            imported.Add(item.Id);
            if (!ids.Add(item.Id)) continue;
            if (ids.Count > ResourceFavoriteStore.MaxCount) throw new IOException("收藏数量已达上限。");
            string Canonical(string name)
            {
                if (string.IsNullOrWhiteSpace(name) || name == Collections[0]) return Collections[0];
                name = ResourceFavoriteStore.ValidateGroupName(name);
                if (groups.Find(n => StringComparer.OrdinalIgnoreCase.Equals(n, name)) is { } existing) return existing;
                if (groups.Count > ResourceFavoriteStore.MaxGroups) throw new IOException("收藏夹数量已达上限。");
                groups.Add(name);
                return name;
            }
            var entry = SetFolders(item, destination == null ? Memberships(item).Select(Canonical) : [destination]);
            var local = NoteFor(item.Id);
            additions.Add(entry with { Note = local.Length > 0 ? local : item.Note });
        }
        // Only mutate the workspace once the entire import has passed validation.
        Collections = groups;
        Favorites.InsertRange(0, additions);
        foreach (var item in additions) ProjectNotes.Remove(item.Id);
        if (destination != null && destination != Collections[0]) ChangeMembership(destination, imported, true);
    }
}

public static class FavoriteCodes
{
    public static string Export(IEnumerable<Favorite> items)
    {
        var ids = items.Select(item => CatalogIdentity.Parse(item.Id)).ToArray();
        if (ids.Length == 0) throw new IOException("没有可导出的收藏。");
        try { return FavoriteShare.Encode(ids); }
        catch (InvalidDataException) { throw new IOException("此项目的数字 ID 无法用分享码表示，请导出 JSON 文件。"); }
    }

    public static async Task<(Favorite[] Items, int Skipped)> Read(string code, IReadOnlyList<Favorite> local, CancellationToken ct)
    {
        ResourceFavoriteIdentity[] ids;
        try { ids = FavoriteShare.Parse(code); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { throw new IOException("无效的收藏分享码。"); }
        var projects = ids.Where(id => id.Platform == ResourcePlatforms.Modrinth).Select(id => id.ProjectId).ToArray();
        var known = local.ToDictionary(item => item.Id);
        foreach (var batch in projects.Where(id => !known.ContainsKey(id)).Chunk(50))
        {
            ct.ThrowIfCancellationRequested();
            var url = "https://api.modrinth.com/v2/projects?ids=" + Uri.EscapeDataString(JsonSerializer.Serialize(batch));
            foreach (var row in await Downloads.Json(url, ct))
            {
                var kind = (string?)row["project_type"];
                if (kind is not ("mod" or "shader" or "modpack" or "resourcepack" or "datapack")) continue;
                var entry = Catalog.ReadProject(row, kind);
                if (batch.Contains(entry.Id)) known.TryAdd(entry.Id, entry);
            }
        }
        if (Catalog.CurseForgeAvailable)
        {
            var missing = ids.Where(id => id.Platform == ResourcePlatforms.CurseForge &&
                !known.ContainsKey(CatalogIdentity.Key(id.Platform, id.ProjectId))).Select(id => id.ProjectId);
            foreach (var batch in missing.Chunk(50))
            {
                ct.ThrowIfCancellationRequested();
                var foundBatch = await Task.Run(() => CurseForgeCatalog.SharedProjects(batch, ct).ToArray(), ct);
                foreach (var item in foundBatch) known.TryAdd(item.Id, item);
            }
        }
        var found = ids.Select(id => CatalogIdentity.Key(id.Platform, id.ProjectId))
            .Where(known.ContainsKey).Select(id => known[id]).ToArray();
        return (found, ids.Length - found.Length);
    }
}
