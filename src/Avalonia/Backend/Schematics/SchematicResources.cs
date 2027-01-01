// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// Capture the selected instance before crossing the worker boundary. Never
// search unrelated instances or load a disabled resource pack just because
// its archive happens to be in resourcepacks/.
public static class SchematicResources
{
    public static WorldPreviewSession Open(string file, Instance? game, CancellationToken token)
    {
        if (game is not { HasDataDirectory: true }) return WorldPreviewSession.OpenSchematic(file, token);
        token.ThrowIfCancellationRequested();
        var client = Leaf(game.ClientVersion ?? game.Id);
        var jar = Existing(game.Root, "versions/" + client + "/" + client + ".jar");
        if (jar == null && game.Version != game.Id && game.Version is { Length: > 0 })
        {
            try { jar = Existing(game.Root, "versions/" + Leaf(game.Version) + "/" + game.Version + ".jar"); }
            catch (IOException) { /* Display names and unsupported versions need no fallback jar. */ }
        }
        string? mods;
        try { mods = Child(game.Data, "mods"); }
        catch (IOException) { mods = null; }
        return WorldPreviewSession.OpenSchematic(file, token, jar, mods, ActivePacks(game.Data, token));
    }

    private static string? Existing(string root, string name)
    {
        try
        {
            var path = Child(root, name);
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static IReadOnlyList<string> ActivePacks(string data, CancellationToken token)
    {
        if (Existing(data, "options.txt") is not { } path) return [];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 2 << 20) return [];
            using var reader = new StreamReader(stream);
            const string key = "resourcePacks:";
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (!line.StartsWith(key, StringComparison.Ordinal)) continue;
                using var list = JsonDocument.Parse(line.AsMemory(key.Length), new JsonDocumentOptions { MaxDepth = 2 });
                if (list.RootElement.ValueKind != JsonValueKind.Array || list.RootElement.GetArrayLength() > 1024) break;
                List<string> packs = [];
                foreach (var entry in list.RootElement.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String || entry.GetString() is not { } id ||
                        !id.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var leaf = Leaf(id.StartsWith("file/", StringComparison.Ordinal) ? id[5..] : id);
                        if (Existing(data, "resourcepacks/" + leaf) is { } pack) packs.Add(pack);
                    }
                    catch (IOException) { /* Ignore unsafe paths without suppressing other enabled packs. */ }
                }
                return packs.TakeLast(64).ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }
}
