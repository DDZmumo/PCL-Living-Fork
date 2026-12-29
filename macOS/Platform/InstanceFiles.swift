// SPDX-License-Identifier: MPL-2.0
import Foundation

struct EnvironmentRecord:Identifiable,Decodable,Sendable {
    let id:String,label:String,description:String,created:String,count:Int,manual:Bool
}
struct EnvironmentList:Decodable,Sendable {
    let store:String
    let points:[EnvironmentRecord]
    static func request(_ item:Instance,layout:Layout,action:String = "list",id:String = "",description:String = "",limit:Int = 0) async throws -> EnvironmentList {
        guard item.origin != .prism else {throw Issue("请从实例所属的启动器管理还原点。")}
        guard action == "list" || item.origin == .owned else {throw Issue("只能修改 PCLLF 管理的实例。")}
        let version = try item.root.confined("versions/"+item.name)
        guard version.folder,!item.game.isLink else {throw Issue("实例文件夹不可用。")}
        let query:Object = ["action":action,"id":id,"base":item.base,"description":description,"limit":limit,
                            "folder":version.path,"game":item.game.path,"backup":try layout.home.confined("backups").path]
        return try JSONDecoder().decode(Self.self,from:await CoreBridge.response(.history,query))
    }
}
struct CopySelection:Sendable {
    var saves = false
    var screenshots = false
    var servers = false
    func includes(_ name:String)->Bool {
        switch name.lowercased() {
        case "mods","coremods","config","resources","defaultconfigs","configureddefaults","kubejs","scripts","global_packs","openloader","resourcepacks","shaderpacks","schematics":return true
        case "saves":return saves
        case "screenshots":return screenshots
        case "servers.dat":return servers
        default:return name == "options.txt" || name.hasPrefix("optionsof") || name.hasPrefix("optionsshaders") || ["cfg","properties","toml"].contains((name as NSString).pathExtension)
        }
    }
}
extension Instance {
    func targetName(_ raw:String) throws -> URL {
        let value = raw.trimmed
        guard safeName(value),!value.hasPrefix("."),!value.hasSuffix("."),value.utf16.count<=70,value.utf8.count<=170,
              !value.unicodeScalars.contains(where:CharacterSet.controlCharacters.contains) else {throw Issue("版本名称无效。")}
        let dest = try root.confined("versions/"+value)
        guard !dest.exists else {throw Issue("已存在同名版本。")}
        return dest
    }
    func duplicate(name raw:String,selection:CopySelection,preferences:Preferences,report:@escaping Report) throws -> String {
        guard origin == .owned,versionFolder.standardizedFileURL.path == game.standardizedFileURL.path else {throw Issue("请先为此版本启用版本隔离。")}
        let dest = try targetName(raw),folder = try root.confined("versions/"+name)
        guard folder.folder,folder.standardizedFileURL == game.standardizedFileURL || folder.path == game.path,
              !folder.plus("mmc-pack.json").exists,!folder.plus("instance.cfg").exists else {throw Issue("创建副本需要普通的独立版本。")}
        let json = try folder.confined(name+".json")
        var doc = try json.json()
        let title = dest.leaf
        let stage = try root.confined("versions/.clone-"+UUID().uuidString)
        try stage.makeDir()
        defer {if stage.exists {try? fs.removeItem(at:stage)}}
        doc["id"] = title;doc["pcllfBase"] = base
        if doc.str("jar").isEmpty || doc.str("jar") == name {doc["jar"] = title}
        try stage.confined(title+".json").writeJSON(doc)
        var work = [(URL,URL,Int64,Date)]()
        var total:Int64 = 0
        func gather(_ from:URL,_ to:URL,_ depth:Int) throws {
            try Task.checkCancellation()
            guard depth < 64,!from.isLink,from.inside(folder) else {throw Issue("不能复制链接或层级过深的目录。")}
            if from.folder {
                try to.makeDir()
                let files = try fs.contentsOfDirectory(at:from,includingPropertiesForKeys:nil)
                for child in files where child.leaf != "session.lock" && child.leaf != ".DS_Store" {
                    try gather(child,to.confined(child.leaf),depth+1)
                }
            } else {
                guard work.count<500_000,from.bytes>=0,try from.resourceValues(forKeys:[.isRegularFileKey]).isRegularFile == true else {throw Issue("无法复制文件 \(from.leaf)")}
                work.append((from,to,from.bytes,from.modified));total += from.bytes
            }
        }
        let jar = try folder.confined(name+".jar")
        if jar.exists {try gather(jar,stage.confined(title+".jar"),0)}
        else if doc.str("inheritsFrom").isEmpty && doc.str("jar") == title {throw Issue("请先补全游戏文件。")}
        for source in try fs.contentsOfDirectory(at:folder,includingPropertiesForKeys:nil) where selection.includes(source.leaf) {
            try gather(source,stage.confined(source.leaf),0)
        }
        var done:Int64 = 0
        for (i,(src,dst,size,date)) in work.enumerated() {
            try Task.checkCancellation()
            guard !src.isLink,src.inside(folder),src.bytes == size,src.modified == date else {throw Issue("源版本的文件发生变化。")}
            try fs.copyItem(at:src,to:dst)
            guard !dst.isLink,dst.bytes == size else {throw Issue("副本文件不完整。")}
            done += size
            if i % max(1,work.count/100) == 0 {report("创建测试副本 · \(formatBytes(done))",Double(done)/Double(max(1,total)))}
        }
        try Task.checkCancellation()
        try stage.commit(to:dest)
        return root.path+"/"+title
    }
    func rename(to raw:String) throws -> String {
        guard origin == .owned else {throw Issue("只能重命名启动器管理的版本。")}
        let dest = try targetName(raw),folder = try root.confined("versions/"+name)
        let title = dest.leaf
        guard !folder.plus("mmc-pack.json").exists,!folder.plus("instance.cfg").exists else {throw Issue("该实例由 MMC 管理。")}
        for sibling in folder.up.children() where sibling.leaf != name && sibling.folder && !sibling.isLink {
            if let doc = try? sibling.confined(sibling.leaf+".json").json(),
               [doc.str("inheritsFrom"),doc.str("jar")].contains(name) {throw Issue("\(sibling.leaf) 依赖此版本，无法重命名。")}
        }
        let json = try folder.confined(name+".json"),jar = try folder.confined(name+".jar")
        let newJSON = try folder.confined(title+".json"),newJAR = try folder.confined(title+".jar")
        guard !newJSON.exists,!newJAR.exists else {throw Issue("新名称与实例内文件冲突。")}
        var doc = try json.json()
        doc["id"] = title;doc["pcllfBase"] = base
        if doc.str("jar") == name {doc["jar"] = title}
        let saved = try folder.confined(".pcl-rename-"+UUID().uuidString)
        var moved = false,created = false,preserved = false
        do {
            try json.commit(to:saved);preserved = true
            try newJSON.writeJSON(doc);created = true
            if jar.exists {try jar.commit(to:newJAR);moved = true}
            try folder.commit(to:dest)
            try? fs.removeItem(at:dest.plus(saved.leaf))
        } catch {
            if moved {try? newJAR.commit(to:jar)}
            if created {try? fs.removeItem(at:newJSON)}
            if preserved {try? saved.commit(to:json)}
            throw error
        }
        return root.path+"/"+title
    }
}
extension Preferences {
    mutating func inheritInstance(_ old:String,_ new:String,move:Bool){
        installedInstances.insert(new)
        instanceIsolation[new] = instanceIsolation[old]
        perInstance[new] = perInstance[old];instanceJava[new] = instanceJava[old]
        descriptions[new] = descriptions[old];instanceLogos[new] = instanceLogos[old];instanceCategories[new] = instanceCategories[old]
        if dontSync.contains(old) {dontSync.insert(new)}
        if move {
            installedInstances.remove(old)
            instanceIsolation[old] = nil
            lastPlayed[new] = lastPlayed.removeValue(forKey:old)
            if favorites.remove(old) != nil {favorites.insert(new)}
            dontSync.remove(old);perInstance[old] = nil;instanceJava[old] = nil
            descriptions[old] = nil;instanceLogos[old] = nil;instanceCategories[old] = nil
        }
        selected = new
    }
}
@MainActor extension Desk {
    func renameInstance(_ item:Instance) {
        guard canChange,let name = input("修改版本名",item.name),name != item.name else {return}
        guard confirm("修改版本名","将重命名版本文件夹与对应的启动文件。旧名称下的还原点和世界备份会保留在原目录。",ok:"确定") else {return}
        perform("修改版本名"){ [self] _ in
            let id = try await Task.detached{try item.rename(to:name)}.value
            prefs.inheritInstance(item.id,id,move:true)
            rescan(prefer:id)
            return "已修改版本名"
        }
    }
    func clone(_ item:Instance,name:String,selection:CopySelection){
        let p = prefs
        perform("创建测试副本") { [self] report in
            let work = Task.detached{try item.duplicate(name:name,selection:selection,preferences:p,report:report)}
            let id = try await withTaskCancellationHandler(operation:{try await work.value},onCancel:{work.cancel()})
            prefs.inheritInstance(item.id,id,move:false)
            rescan(prefer:id);change(.library)
            return "已创建测试副本"
        }
    }
    func backupWorldsAfterExit(_ item:Instance,started:Date) {
        guard item.origin == .owned,prefs.autoWorldBackup,!busy else {return}
        let l = layout
        perform("自动备份世界") {report in
            let work = Task.detached {
                let changed = World.list(item,layout:l,backup:false).filter{$0.folder.plus("level.dat").modified >= started}
                for world in changed {_ = try world.copy(item,layout:l,report:report)}
                return changed.count
            }
            let count = try await withTaskCancellationHandler(operation:{try await work.value},onCancel:{work.cancel()})
            return count>0 ? "已备份 \(count) 个存档":nil
        }
    }
}
