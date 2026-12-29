// SPDX-License-Identifier: MPL-2.0
import Foundation
import AppKit
import UniformTypeIdentifiers

@MainActor extension Desk {
    func validateAndAdd(_ raw:String) {
        guard !loadingUser else {return}
        loadingUser = true
        offlineError = ""
        Task {
            defer {loadingUser = false}
            do {
                let result = try await CoreBridge.call(.name,["name":raw,"version":current?.base ?? "1.21.11"])
                if let problem = result.str("message").word {offlineError = problem;return}
                guard addingOffline || (screen == .account && areaAccount == "Offline") else {return}
                useOffline(raw)
                addingOffline = false
            } catch {offlineError = localError(error)}
        }
    }
    func showDependencies() {
        guard let item = current else {return}
        perform("检查模组依赖") { [self] _ in
            dependencyReport = try await CoreBridge.dependencies(item)
            return nil
        }
    }
    func checkModsBeforeLaunch(_ item:Instance,report:@escaping Report) async throws {
        report("检查模组依赖",0.01)
        var check = try await CoreBridge.dependencies(item)
        try Task.checkCancellation()
        if prefs.forInstance(item.id).launchModDependencyAutoFill && !check.missing.isEmpty {
            // Only consider exact, declared "required" relationships attached to a matching
            // SHA-512 on Modrinth. Never choose arbitrary search hits or run downloaded code here.
            if confirm("自动补全模组依赖","缺少必需前置\n\(check.missing.joined(separator:"、"))\n\n是否查找与当前游戏版本和加载器匹配的前置？",ok:"查找") {
                do {
                    let plan = try await Modrinth.missingPlan(check,entry:item,report:report)
                    let names = plan.changes.map(\.package.name).joined(separator:"\n")
                    guard confirm("自动补全模组依赖","\(names)\n\n下载后将重新检查依赖。安装的模组会在游戏中执行。",ok:"安装并复查") else {throw CancellationError()}
                    try await plan.apply(layout:layout,report:report)
                    check = try await CoreBridge.dependencies(item)
                } catch is CancellationError {throw CancellationError()}
                catch {notify(localError(error),error:true)}
            }
        }
        try Task.checkCancellation()
        if check.hasErrors || check.metadataIncomplete {
            guard confirm("检查模组依赖",check.summary,ok:"仍然启动") else {throw CancellationError()}
        }
    }
    func skinAction(cape:Bool,operation:String = "list",extra:Object = [:]) {
        guard !skinBusy else {return}
        skinBusy = true
        let person = prefs.loginLegacyName.first ?? ""
        Task {
            defer {skinBusy = false}
            do {
                let entries = try await CoreBridge.skins(layout,player:person,cape:cape,operation:operation,extra:extra)
                skinKind = cape
                skinBank = entries
                if !cape && person == prefs.loginLegacyName.first {
                    prefs.offlineHeadFile = entries.appearance?.skinId ?? ""
                }
            } catch { notify(localError(error),error:true) }
        }
    }
    func refreshFace(){
        prefs.offlineHeadFile = ""
        guard let person = prefs.loginLegacyName.first else {return}
        Task {
            let bank = try? await CoreBridge.skins(layout,player:person)
            if prefs.loginLegacyName.first == person {prefs.offlineHeadFile = bank?.appearance?.skinId ?? ""}
        }
    }
    func importTexture(cape:Bool) {
        let panel = NSOpenPanel()
        panel.title = cape ? "添加披风":"添加皮肤"
        panel.allowedContentTypes = [.png]
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK,let file = panel.url else {return}
        orReport {
            guard !file.isLink,(1...4_194_304).contains(file.bytes) else {throw Issue("无法读取 PNG 文件。")}
            let data = try Data(contentsOf:file)
            guard let bitmap = NSBitmapImageRep(data:data),bitmap.pixelsWide>0,bitmap.pixelsHigh>0,
                  bitmap.pixelsWide<=4096,bitmap.pixelsHigh<=4096,bitmap.pixelsWide * bitmap.pixelsHigh<=4_194_304 else {throw Issue("请选择有效的 PNG 纹理。")}
            skinAction(cape:cape,operation:"add",extra:["name":file.deletingPathExtension().leaf,"png":data.base64EncodedString()])
        }
    }
    func assignTexture(_ item:LFSkin?,cape:Bool) {
        guard !prefs.loginLegacyName.isEmpty else {addingOffline = true;return}
        skinAction(cape:cape,operation:"assign",extra:["id":item?.id ?? ""])
    }
    func worldDescription(_ world:World) {
        perform("正在读取存档详情") { [self] _ in
            let data = try await CoreBridge.call(.world,["folder":world.folder.path])
            worldDetails = data.str("description")
            if worldDetails.isEmpty {throw Issue("无法读取存档详情。")}
            return nil
        }
    }
}
extension Modrinth {
    static func missingPlan(_ issues:DependencyResult,entry:Instance,report:@escaping Report) async throws -> ContentPlan {
        let sources = Set(issues.issues.filter{$0.isError && $0.kind == "MissingRequired"}.compactMap(\.source))
        let local = try Resources.scan(entry.game,kind:.mod)
        let enabled = local.filter{!$0.disabled && sources.contains($0.file.leaf)}
        guard enabled.count <= 80 else {throw Issue("缺少前置的文件过多，请在模组页逐一检查。")}
        var targets = [String:ContentChange](),projects = Set<String>()
        for item in enabled {
            try Task.checkCancellation()
            let digest = try Digest.file(item.file,count:128)
            let mapped = try await HTTP.json(api+"/version_file/"+digest,params:["algorithm":"sha512"])
            guard identifier(mapped.str("project_id")),mapped.list("files").contains(where:{$0.obj("hashes").str("sha512").lowercased() == digest}) else {continue}
            for row in mapped.list("dependencies") where row.str("dependency_type") == "required" {
                let key = row.str("project_id")
                guard identifier(key),projects.insert(key).inserted else {continue}
                let dep = Dependency(project:key,version:row.str("version_id"))
                let file = try await resolve(dep,entry:entry,kind:.mod)
                if local.contains(where:{$0.original.caseInsensitiveCompare(file.name) == .orderedSame}) {continue}
                guard targets[key] == nil,targets.count < 40 else {throw Issue("补全前置的数量超出限制。")}
                targets[key] = ContentChange(package:file,previous:nil,oldHash:"")
                report("正在匹配模组依赖",0.06)
            }
        }
        guard !targets.isEmpty else {throw Issue("未找到可确认的必需前置，请在模组页手动检查。")}
        return ContentPlan(target:entry,kind:.mod,changes:targets.values.sorted{$0.package.name < $1.package.name},warnings:[])
    }
}
