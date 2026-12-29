// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import Foundation

extension ManagedResources {
    func previewResources() {
        guard store.preview else {return}
        let art = ["Fabric","Grass","CommandBlock","GoldBlock"]
        let lists:[InstancePane:[String]] = [
            .mods:["Iris Shaders","Sodium","Fabric API","Fabric Language Kotlin"],
            .packs:["柔和光影材质","方块轮廓","简洁界面"],.shaders:["晨曦","林间光影"],
            .worlds:["松林","群山与河谷"],.schematics:["山谷车站","灯塔"],.screenshots:[]]
        let summaries = ["为游戏加入光影包支持","优化区块渲染与帧率","Fabric 模组的公共接口","为 Kotlin 模组提供运行环境"]
        let versions = ["1.8.8","0.6.9","0.119.0","1.13.1"]
        var entries:[LocalInventory.Entry] = []
        var records:[DependencyGraph.Mod] = []
        var saves:[Details.World] = []
        var updates:[String:ResourceMatches.Match] = [:]
        for (i,name) in (lists[pane] ?? []).enumerated() {
            let summary = pane == .mods ? summaries[i]:name
            let version = pane == .mods ? versions[i]:"1.\(i)"
            let filename = pane == .worlds ? name : pane == .mods ?
                name.lowercased().replacingOccurrences(of:" ",with:"-")+"-"+version+"-fabric+1.21.4.jar"+(i==3 ? ".disabled":""):
                name+(pane == .schematics ? ".litematic":".zip")
            let icon = try? Data(contentsOf:Package.resources.appendingPathComponent(art[i]+".png"))
            entries.append(.init(id:filename,detail:summary,date:"2025-03-25 17:00",stamp:"\(i)",directory:pane == .worlds,
                                 size:1742700,icon:icon,added:Int64(50-i),modified:Int64(40-i),locked:i==3))
            if pane == .mods {
                records.append(.init(id:filename,name:name,version:version,summary:summary,icon:icon,enabled:i != 3,
                                     loaderIDs:[name.lowercased()],requires:i==0 ? ["Sodium ≥ 0.6 · 满足"]:[],dependents:i==1 ? ["Iris Shaders"]:[],issues:[]))
            }
            if pane == .worlds {
                let metadata = Details.World.Metadata(day:i == 0 ? 83:24,mode:i == 0 ? "生存":"创造",
                                                      difficulty:i == 0 ? "普通":"和平",spawn:"-200, 67, 98",
                                                      spawnDimension:"主世界",player:"-13, 72",playerDimension:"下界")
                saves.append(.init(id:name,name:name,seed:"-12345678",played:"2025-03-25 17:00",version:"1.21.4",metadata:metadata))
            }
            if supportsUpdates && i < 3 {
                let project = Project(id:"local\(i)",title:name,author:"Sample",summary:summary,kind:source?.key ?? "",downloads:0)
                updates[filename] = .init(file:filename,stamp:"\(i)",current:version,project:project,latest:"1.\(i+1)",revision:"update\(i)")
            }
        }
        inventory = .init(folder:"",items:entries)
        matches = updates
        if pane == .shaders,let entry = entries.first {selected = [entry.id]}
        if pane == .mods {selected = Set(entries.prefix(store.previewSelectionCount).map(\.id))}
        if pane == .worlds {worlds = .init(worlds:saves,backups:[],mods:[])}
        if pane == .mods {
            graph = .init(count:3,errors:[],warnings:[],mods:records,indexHit:true,indexPersisted:true,archivesRead:0)
            mods = Dictionary(uniqueKeysWithValues:records.map{($0.id,$0)})
        }
    }
}

@MainActor enum ResourceManagerChecks {
    static func run(_ root:URL) async throws {
        let files = FileManager.default
        let folder = root.appendingPathComponent("资源管理联调 "+UUID().uuidString)
        let instance = folder.appendingPathComponent("versions/Game")
        try files.createDirectory(at:instance,withIntermediateDirectories:true)
        defer {try? files.removeItem(at:folder)}
        try Data(#"{"id":"Game","clientVersion":"1.21.4"}"#.utf8).write(to:instance.appendingPathComponent("Game.json"))
        let source = folder.appendingPathComponent("sample.jar")
        let info = folder.appendingPathComponent("fabric.mod.json")
        try Data(#"{"schemaVersion":1,"id":"sample","version":"1.0","name":"Sample"}"#.utf8).write(to:info)
        let zip = Process()
        zip.currentDirectoryURL = folder
        zip.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
        zip.arguments = ["-q","sample.jar","fabric.mod.json"]
        try zip.run();zip.waitUntilExit()
        try WorkbenchTests.require(zip.terminationStatus == 0,"生成模组夹具")
        let base:Parameters = ["root":folder.path,"id":"Game","kind":"mods"]
        func input(_ extra:Parameters)->Parameters {base.merging(extra){_,value in value}}
        func list() async throws -> [LocalInventory.Entry] {
            let data:LocalInventory = try await Core.call(.localResources,base)
            return data.items
        }
        func reject(_ command:Operation,_ extra:Parameters) async throws {
            var rejected = false
            do {let _:PublishedFile = try await Core.call(command,input(extra))} catch is WorkbenchError {rejected = true}
            try WorkbenchTests.require(rejected,"应拒绝覆盖或已变化的资源")
        }
        let _:PublishedFile = try await Core.call(.localImport,input(["source":source.path]))
        try await reject(.localImport,["source":source.path])
        guard let entry = try await list().first else {throw WorkbenchError("没有导入模组")}
        let pair = ["file":entry.id,"stamp":entry.stamp]
        let _:PublishedFile = try await Core.call(.setResourceLock,input(["files":[pair],"locked":true]))
        let _:PublishedFile = try await Core.call(.setEnabled,input(["files":[pair],"enabled":false]))
        guard let disabled = try await list().first else {throw WorkbenchError("禁用后文件丢失")}
        try WorkbenchTests.require(disabled.locked == true && disabled.id == "sample.jar.disabled","状态切换后保留更新锁")
        try await reject(.setEnabled,["files":[pair],"enabled":false])
        let toggle = ["file":disabled.id,"stamp":disabled.stamp]
        try await reject(.setEnabled,["files":[toggle,pair],"enabled":true])
        try WorkbenchTests.require(files.fileExists(atPath:instance.appendingPathComponent("mods/"+disabled.id).path),"整个批次先校验再修改")
        let _:PublishedFile = try await Core.call(.setResourceLock,input(["files":[toggle],"locked":false]))
        let _:PublishedFile = try await Core.call(.setEnabled,input(["files":[toggle],"enabled":true]))
        let result = try await list()
        try WorkbenchTests.require(result.first?.locked == false && result.first?.id == "sample.jar","解锁并重新启用")
        print("PASS resource import, stale batch refusal, update locks and disabled files")
    }
}
