// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor enum WorkspaceChecks {
    private static func check(_ value:Bool,_ name:String)throws {try WorkbenchTests.require(value,name)}

    static func removal(_ temp:URL) async throws {
        let storage = ProfileStorage(directory:temp.appendingPathComponent("removal"))
        let versions = storage.defaultRoot.appendingPathComponent("versions")
        let parent = versions.appendingPathComponent("Parent")
        let child = versions.appendingPathComponent("Child")
        let fm = FileManager.default
        try fm.createDirectory(at:parent,withIntermediateDirectories:true)
        try Data(#"{"id":"Parent","clientVersion":"1.21.11"}"#.utf8).write(to:parent.appendingPathComponent("Parent.json"))
        let store = WorkbenchStore(storage:storage,service:AccountService(clientID:""))
        let item = Instance(id:"Parent",version:"1.21.11",loader:"原版",java:21,ready:true,needsJava:false,reason:"")
        store.sample([item])
        let key = store.key(item.id)
        store.settings.favorites.insert(key)
        store.settings.overrides[key] = InstanceSettings(java:"/fixture/java")
        let location = try InstanceLocation(item,store:store)
        try await location.checkRemoval(in:store)
        // Simulate a child appearing while the user is reading the alert.
        try fm.createDirectory(at:child,withIntermediateDirectories:true)
        try Data(#"{"id":"Child","inheritsFrom":"Parent"}"#.utf8).write(to:child.appendingPathComponent("Child.json"))
        await location.recycle(in:store)
        try check(store.failure?.text.contains("Child") == true && fm.fileExists(atPath:parent.path) &&
            store.settings.favorites.contains(key) && store.settings.overrides[key]?.java == "/fixture/java",
            "确认后新增子实例应阻止删除，并保留父实例设置")
        print("PASS live removal preflight, stale confirmation refusal and retained parent preferences")
    }

    static func identities(_ temp:URL) async throws {
        let folder = temp.appendingPathComponent("游戏账号")
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
        let store = WorkbenchStore(storage:ProfileStorage(directory:folder),service:AccountService(clientID:""))
        store.nav.visit(.settings(.appearance))
        store.openAccounts()
        try check(store.accountMode == .offline && store.nav.accountsVisible && store.panel == nil,"账号在工作台内展开")
        store.skinLibraryOpen = true
        store.goBack()
        try check(!store.skinLibraryOpen && store.nav.accountsVisible,"从皮肤库回到账号页")
        store.goBack()
        try check(!store.nav.accountsVisible && store.nav.page == .settings(.appearance),"返回账号页来源")
        try await store.saveLocal("Meow_Player")
        let offline = store.player
        try check(offline.isDemo && offline.name == "Meow_Player" && offline.id.count == 32,"离线角色使用主线默认 UUID")
        let session = try await store.accounts.refresh(offline)
        try check(session.account == offline && !session.multiplayer && !session.chat,"离线资料保留试玩限制")
        let saved = try store.storage.load()
        try check(saved.playerID == offline.id && saved.offlineProfiles?.first?.name == offline.name,"保存离线账号")
        var rejected = false
        do {try await store.saveLocal("meow_player")} catch {rejected = true}
        try check(rejected,"重复角色名")
        rejected = false
        do {try await store.saveLocal("bad name")} catch {rejected = true}
        try check(rejected,"无效角色名")
        let newID = "abcdabcdabcdabcdabcdabcdabcdabcd"
        try await store.saveLocal(offline.name,editing:offline,uuid:newID)
        try check(store.player.id == newID,"自定义 UUID 后保留选择")
        store.deleteLocal(store.player)
        try check(store.player == .demo && store.localPlayers.isEmpty,"移除当前角色时回到默认试玩")
        func skins(_ op:String,_ args:Parameters = [:]) async throws -> Wardrobe {
            var input:Parameters = ["action":op,"root":folder.path,"player":"Meow_Player"]
            input.merge(args){_,v in v}
            return try await Core.call(.skins,input)
        }
        let png = Package.resources.appendingPathComponent("Steve.png")
        let imported = try await skins("import",["files":[png.path]])
        guard let id = imported.picked else {throw WorkbenchError("无法导入测试皮肤 "+imported.errors.joined())}
        let applied = try await skins("apply",["id":id])
        try check(applied.active == id && SkinPreview.head(applied.file(id)) != nil,"读取并应用本地皮肤")
        let duplicate = try await skins("import",["files":[png.path]])
        guard let other = duplicate.picked,let conflicting = duplicate.entries.first(where:{$0.id == other}) else {
            throw WorkbenchError("无法导入重命名冲突夹具")
        }
        var collision = false
        do {_ = try await skins("rename",["id":id,"name":conflicting.name])}
        catch let error as WorkbenchError {collision = error.localizedDescription.contains("同名")}
        let preserved = try await skins("list")
        try check(collision && preserved.active == id && Set(preserved.entries.map(\.id)) == [id,other],
                  "重命名冲突保留原有皮肤和账号关联")
        _ = try await skins("remove",["id":other])
        let model = try await skins("model",["id":id,"slim":true])
        try check(model.entries.first?.slim == true,"切换皮肤模型")
        let renamed = try await skins("rename",["id":id,"name":"自定义角色"])
        try check(renamed.active == "自定义角色.png","重命名同步角色映射")
        let deleted = try await skins("remove",["id":"自定义角色.png"])
        try check(deleted.entries.isEmpty && deleted.active == nil && FileManager.default.fileExists(atPath:png.path),"移除副本保留导入原件")
        let corrupted = folder.appendingPathComponent("invalid.png")
        try Data(contentsOf:png).prefix(33).write(to:corrupted)
        let failed = try await skins("import",["files":[corrupted.path]])
        try check(failed.entries.isEmpty && !failed.errors.isEmpty,"拒绝截断皮肤")
        print("PASS account workspace, local identities, trial permissions and skin library")
    }

    static func motion() throws {
        var nav = Navigation()
        nav.visit(.download(.mod))
        nav.navigate(.preferences)
        nav.replace(.settings(.java))
        nav.navigate(.download)
        try check(nav.page == .download(.mod),"资源中心保留分类")
        nav.navigate(.preferences)
        try check(nav.page == .settings(.java),"设置保留子页")
        let incoming = WorkbenchMotion.Pose.enter(0.34)
        let outgoing = WorkbenchMotion.Pose.leave(0.68)
        try check(incoming.opacity == 0 && incoming.scale == 0.97 && incoming.y == 22,"WPF 页面进入初始姿态")
        try check(outgoing.opacity == 0 && abs(outgoing.scale-0.94)<0.0001 && outgoing.y == -16,"WPF 页面退场")
        try check(WorkbenchMotion.Pose.account(0.3,side:true).y == 56,"WPF 账号侧栏延迟")
        try check(WorkbenchMotion.Pose.account(1,side:false).opacity == 1,"WPF 账号正文到位")
        let grid = DeckMetrics(.init(width:642,height:538))
        try check(abs(grid.width-212)<0.01 && grid.height == 388,"叠卡宽高")
        try check(abs(DeckMetrics.scale(1)-0.86)<0.0001 && grid.shift(1) < grid.shift(2) && grid.shift(4)==grid.shift(9),"账号卡深度与收束")
        try check(Page.settings(.launch).travel(from:.settings(.appearance)) == -1,"反向切页方向")
    }

    static func controls(_ window:WorkbenchWindow,_ root:NSView,store:WorkbenchStore) async throws {
        func find(_ view:NSView)->WindowControls.Bar? {
            if let bar = view as? WindowControls.Bar {return bar}
            for child in view.subviews {if let bar = find(child) {return bar}}
            return nil
        }
        guard let bar = find(root) else {throw WorkbenchError("未安装右上角窗口按钮")}
        try check(!window.styleMask.contains(.titled) && window.standardWindowButton(.closeButton) == nil,"无第二套系统标题栏")
        try check(bar.bounds.size == NSSize(width:128,height:48) && bar.buttons.count == 3,"标题栏尺寸与按钮数")
        for (i,button) in bar.buttons.enumerated() {
            let point = button.convert(NSPoint(x:18,y:18),to:root)
            let local = NSPoint(x:point.x,y:root.isFlipped ? point.y:root.bounds.height-point.y)
            try check(abs(local.x-(root.bounds.width-104+40*CGFloat(i))) < 1 && abs(local.y-24)<1,"窗口按钮位置 \(i)")
            try check(root.hitTest(root.convert(point,to:root.superview)) === button,"窗口按钮实际点击命中 \(i)")
        }
        bar.buttons[0].performClick(nil)
        try check(store.settings.theme == .light,"主题按钮切换")
        bar.buttons[0].performClick(nil)
        try check(store.settings.theme == .dark,"主题切换返回")
        let original = window.frame.origin
        window.setFrameOrigin(.init(x:(NSScreen.screens.map(\.frame.minX).min() ?? 0)-1400,y:40))
        window.orderBack(nil)
        defer {window.orderOut(nil);window.setFrameOrigin(original)}
        bar.buttons[1].performClick(nil)
        try await Task.sleep(for:.milliseconds(600))
        try check(window.isMiniaturized,"最小化进入 Dock")
        window.deminiaturize(nil)
        try await Task.sleep(for:.milliseconds(600))
        try check(!window.isMiniaturized && window.isVisible,"最小化恢复")
        bar.buttons[2].performClick(nil)
        try check(!window.isVisible,"关闭按钮关闭所属窗口")
        print("PASS WPF titlebar geometry, AppKit hit testing, theme, miniaturize, restore and close")
    }
}
