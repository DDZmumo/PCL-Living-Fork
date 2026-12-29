// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Mac;

internal static partial class Host {
    // Account cards and the wardrobe can read concurrently in separate core
    // processes. Wait briefly for an owner publishing the assignments file.
    private static FileStream SkinLease(string root,CancellationToken token) {
        string file = Under(root,".skins.lock");
        for (int attempt=0;;attempt++) {
            token.ThrowIfCancellationRequested();
            try {return new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch (IOException) when (attempt < 80) {token.WaitHandle.WaitOne(20);}
        }
    }

    static object PlayerIdentity(JObject input) {
        if (input.Value<string>("server") is string address) {
            var uri = AccountOperations.EnteredSite(address);
            return new { address = uri.AbsoluteUri.TrimEnd('/'), host = uri.IdnHost };
        }
        string name = input.Value<string>("name")?.Trim() ?? "";
        string error = OfflineLoginPolicy.ValidateName(name, () => new Version(20,0,3));
        if (!string.IsNullOrEmpty(error)) throw new IOException(error);
        if (name.Length > 16 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new IOException("游戏用户名限 1 至 16 位英文字母、数字或下划线。");
        string uuid = OfflinePlayerUuid.GetDefault(name).ToLowerInvariant();
        if (input.Value<string>("uuid") is {Length:>0} custom && !OfflinePlayerUuid.TryNormalize(custom,out uuid))
            throw new IOException("请输入有效的非空 UUID。");
        return new {id = uuid, name};
    }

    // SkinLibraryStore checks PNG type, sizes and paths. Use macOS ImageIO as its
    // decoder so an incomplete file with a valid header cannot enter the library.
    private static class Png {
        private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string ImageIO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
        [DllImport(Foundation)] private static extern nint CFDataCreate(nint allocator, byte[] bytes, nint count);
        [DllImport(Foundation)] private static extern void CFRelease(nint value);
        [DllImport(ImageIO)] private static extern nint CGImageSourceCreateWithData(nint data,nint options);
        [DllImport(ImageIO)] private static extern nint CGImageSourceCreateImageAtIndex(nint source,nuint index,nint options);
        [DllImport(ImageIO)] private static extern int CGImageSourceGetStatusAtIndex(nint source,nuint index);
        internal static void Decode(byte[] png) {
            nint data = CFDataCreate(0,png,png.Length), source = 0, image = 0;
            try {
                if (data != 0) source = CGImageSourceCreateWithData(data,0);
                if (source != 0) image = CGImageSourceCreateImageAtIndex(source,0,0);
                if (image == 0 || CGImageSourceGetStatusAtIndex(source,0) != 0)
                    throw new IOException("无法解码 PNG 纹理。");
            } finally {
                if (image != 0) CFRelease(image);
                if (source != 0) CFRelease(source);
                if (data != 0) CFRelease(data);
            }
        }
    }

    static object Skins(JObject input, CancellationToken token) {
        string root = Root(input);
        var library = new SkinLibraryStore(Under(root,"SkinLibrary"),Png.Decode);
        var kind = input.Value<bool>("cape") ? SkinTextureKind.Cape : SkinTextureKind.Skin;
        string folder = library.DirectoryFor(kind);
        string player = input.Value<string>("player") ?? "";
        string id = input.Value<string>("id") ?? "";
        string? picked = null;
        var errors = new List<string>();
        token.ThrowIfCancellationRequested();
        using var lease = SkinLease(root,token);
        switch (input.Value<string>("action") ?? "list") {
            case "list": break;
            case "folder":
                _ = library.List(kind);
                Directory.CreateDirectory(folder);
                break;
            case "import":
                if (input["files"] is not JArray { Count: > 0 and <= 128 } files) throw new IOException("请选择 1 到 128 个 PNG。");
                foreach (string? path in files.Values<string>()) {
                    token.ThrowIfCancellationRequested();
                    if (path == null || !Path.IsPathFullyQualified(path) ||
                        !path.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || new FileInfo(path).LinkTarget != null)
                        throw new IOException("请选择普通的 PNG 文件。");
                    var result = library.Import([path],kind);
                    errors.AddRange(result.Errors.Select(e => e.File+" · "+e.Message));
                    picked = result.Entries.FirstOrDefault()?.Id ?? picked;
                }
                break;
            case "rename": picked = library.Rename(id,input.Value<string>("name") ?? "",kind).Id; break;
            case "duplicate":
                var texture = library.ReadTexture(id,kind);
                picked = library.ImportTexture(input.Value<string>("name") ?? player,texture.Png,kind,texture.Model).Id;
                break;
            case "remove": library.Remove(id,kind); break;
            case "model":
                if (kind != SkinTextureKind.Skin) throw new IOException("披风没有手臂模型。");
                picked = library.SetModel(id,input.Value<bool>("slim") ? SkinModel.Slim:SkinModel.Classic).Id;
                break;
            case "apply":
                if (string.IsNullOrWhiteSpace(player)) throw new IOException("请先选择离线账号。");
                library.SetOfflineTexture(player,kind,id.Length == 0 ? null:id);
                picked = id; break;
            default: throw new IOException("不支持的皮肤库操作。");
        }
        var assigned = library.GetOfflineAppearance(player);
        var entries = library.List(kind).Select(e => new {
            id=e.Id,name=e.Name,width=e.Width,height=e.Height,slim=e.Model==SkinModel.Slim
        });
        return new { entries,folder,picked,errors,active=kind==SkinTextureKind.Cape ? assigned.CapeId:assigned.SkinId };
    }
}
