// Classic 1.8.3 launcher checks. See PCLCS/Launch/LegacyLaunchLifecycle.cs.
import AppKit
import UniformTypeIdentifiers
import Foundation

@MainActor extension Desk {
    func checkEntitlement() -> Bool {
        let count = prefs.launchCount
        if [10,20,40,60,80,100,120,150,200,250,300,350,400,500,600,700,800,900,1000,1200,1400,1600,1800,2000].contains(count) {
            let dialog = NSAlert()
            dialog.messageText = "\(count) 次启动！"
            dialog.informativeText = "PCL 已经为你启动了 \(count) 次游戏啦！\n如果 PCL 还算好用的话，能不能考虑赞助一下 PCL……\n如果没有大家的支持，PCL 很难在免费、无任何广告的情况下维持数年的更新（磕头）……！"
            dialog.addButton(withTitle:"支持 PCL！")
            dialog.addButton(withTitle:"但是我拒绝")
            if dialog.runModal() == .alertFirstButtonReturn {openLink("https://meloong.com/afd/a/LTCat")}
        }
        if account != nil {return true}
        let dialog = NSAlert()
        dialog.messageText = "正版验证"
        dialog.informativeText = "你必须先登录正版账号，才能进行离线登录！\n游戏将以试玩模式启动。"
        dialog.addButton(withTitle:"购买正版")
        dialog.addButton(withTitle:"试玩")
        dialog.addButton(withTitle:"返回").keyEquivalent = "\u{1b}"
        switch dialog.runModal() {
        case .alertFirstButtonReturn:openLink(Product.website);return false
        case .alertSecondButtonReturn:return true
        default:return false
        }
    }
    func goToAccount(_ key:String = "") {
        areaAccount = key.word ?? (prefs.loginType == 5 ? "Microsoft":prefs.loginType == 3 ? "External":"Offline")
        change(.account)
    }
    func chooseSkin() {
        let panel = NSOpenPanel()
        panel.title = "添加皮肤"
        panel.allowedContentTypes = [.png]
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK, let file = panel.url else { return }
        orReport {
            guard !file.isLink,(1...2_097_152).contains(file.bytes) else {throw Issue("无法读取皮肤文件。")}
            let bytes = try Data(contentsOf:file)
            guard let rep = NSBitmapImageRep(data:bytes), rep.pixelsWide == 64,
                  [32,64].contains(rep.pixelsHigh) else {throw Issue("请选择 64 × 64 或 64 × 32 的 PNG 皮肤。")}
            let subfolder = try layout.home.confined("PCL/Skins")
            try subfolder.makeDir()
            let name = String(file.deletingPathExtension().leaf.prefix(45))
            let target = try subfolder.confined(name + "-" + String(try Digest.calculate(bytes,count:64).prefix(10)) + ".png")
            try bytes.write(to:target,options:.atomic)
            prefs.skinFiles[target.leaf] = name
        }
    }
    func openInstance(_ tab:String = "ItemOverall") {
        guard current != nil else {change(.library);return}
        change(.instance)
        switchInstance(tab)
    }
    func switchInstance(_ tab:String) {
        areaInstance = tab
        switch tab {
        case "ItemSaves": screen = .worlds;backups = false;refreshWorlds()
        case "ItemMod","ItemModDisabled","ItemResourcePacks","ItemShaderPacks":
            contentKind = tab == "ItemResourcePacks" ? .pack:tab == "ItemShaderPacks" ? .shader:.mod
            online = false
            screen = .content
            refreshContent()
        default:screen = .instance
        }
    }
    func downloads(_ tab:String = "ItemInstall") {
        areaDownload = tab
        selectedDownload = nil
        switch tab {
        case "ItemMod":contentKind = .mod
        case "ItemResourcePack":contentKind = .pack
        case "ItemShader":contentKind = .shader
        default:break
        }
        change(.download)
    }
}

