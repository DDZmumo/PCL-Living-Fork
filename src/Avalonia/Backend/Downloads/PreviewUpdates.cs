// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Desktop.Backend;

public sealed record PreviewRelease(string Tag, string Notes, string Package)
{
    // Build the release link from the repository, never from an asset's URL.
    public string ReleasePage => "https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/" + Uri.EscapeDataString(Tag);
}

public sealed class PreviewUpdates
{
    public string? Package { get; }
    public string Hint { get; }
    public bool Development { get; private init; }

    private PreviewUpdates(string? package, string hint) => (Package, Hint) = (package, hint);

    public static PreviewUpdates Current() => DesktopBundle.Current != null
        ? new(null, "此程序随整合包提供，请向整合包作者获取对应的新版。")
        : ForInstall(AppContext.BaseDirectory, RuntimeInformation.RuntimeIdentifier,
        Environment.GetEnvironmentVariable("SNAP") != null || Environment.GetEnvironmentVariable("FLATPAK_ID") != null ||
        Environment.GetEnvironmentVariable("APPIMAGE") != null || File.Exists("/.flatpak-info"));

    internal static PreviewUpdates ForInstall(string folder, string rid, bool managed)
    {
        if (managed) return new(null, "请使用安装此程序的原渠道更新。");
        var file = new FileInfo(Path.Combine(folder, "preview.json"));
        try
        {
            if (!file.Exists) return new(null, "此开发构建请从原分支更新。检查更新可查看最新正式版说明。") { Development = true };
            if (file.Length > 4 * 1024 * 1024 || file.LinkTarget != null) throw new IOException();
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            var root = manifest.RootElement;
            if (root.GetProperty("product").GetString() != "org.pcllf.ModernPreview" ||
                root.GetProperty("rid").GetString() != rid || root.GetProperty("channel").GetString() != "preview")
                throw new IOException();
            string? name = (rid, root.GetProperty("mode").GetString()) switch
            {
                ("linux-x64", "standalone") => "PCLLF-linux-x64.tar.gz",
                ("win-x64", "standalone") => "PCLLF-win-x64-preview-standalone.zip",
                ("win-x64", "framework") => "PCLLF-win-x64-preview.zip",
                ("osx-arm64", "app") => "PCLLF-osx-arm64-preview-app.tar.gz",
                ("osx-arm64", "framework") => "PCLLF-osx-arm64-preview.tar.gz",
                _ => null
            };
            if (name != null) return new(name, "只查找与本机一致的预览包。确认来源与校验值后手动更新。");
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or
            UnauthorizedAccessException or KeyNotFoundException) { }
        return new(null, "无法确认安装包类型，请检查安装清单或从原渠道更新。");
    }

    public PreviewRelease? Select(JToken releases)
    {
        if (Package == null || releases is not JArray list) return null;
        foreach (var item in list.OfType<JObject>())
        {
            if ((bool?)item["draft"] != false || (string?)item["tag_name"] is not { Length: > 0 and <= 128 } tag ||
                tag.Any(char.IsControl) || tag is "." or ".." || item["assets"] is not JArray assets) continue;
            if (assets.OfType<JObject>().Any(asset => (string?)asset["state"] == "uploaded" &&
                (string?)asset["name"] == Package && (long?)asset["size"] > 0))
                return new(tag, (string?)item["body"] ?? "", Package);
        }
        return null;
    }
}
