using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class MinecraftInstallMenuController<TView, TVirtual, TClick, TOptiFine, TForgeLike, TForge, TNeo, TLite, TResource> {
    public void McUpdateLogShow(JToken json) {
        string id = json["id"]!.ToString();
        string? wiki = MinecraftVersionWiki.Page(id, (string?)json["type"]);
        if (wiki is null) { Logger.Error("未知的版本格式：" + id.Lower() + "。"); return; }
        host.OpenWebsite("https://zh.minecraft.wiki/w/" + wiki);
    }
}
