// SPDX-License-Identifier: MPL-2.0
import Foundation
import SwiftUI
import UniformTypeIdentifiers

extension ProjectHit {
    static func parse(_ hit:Object,section:String,stored:Bool = false) -> ProjectHit? {
        let id = hit.str(stored ? "id":"project_id")
        guard identifier(id) else {return nil}
        let kind:ResourceKind = section == "ItemShader" ? .shader:section == "ItemResourcePack" ? .pack:.mod
        return ProjectHit(id:id,title:hit.str("title"),author:hit.str("author"),summary:hit.str(stored ? "summary":"description"),
                          downloads:hit.num("downloads"),kind:kind,icon:hit.str(stored ? "icon":"icon_url"),
                          section:section,versions:hit.strings("versions"),tags:hit.strings("categories"),
                          platform:hit.str("platform").word ?? "Modrinth",slug:hit.str("slug"),updated:hit.str("date_modified"))
    }
    var metadata:Object {
        var obj:Object = ["title":title,"author":author,"id":id,"downloads":downloads,"summary":summary,"section":group,"versions":versions,
                          "tags":tags,"icon":icon,"link":link,"slug":slug.word ?? id]
        if !updated.isEmpty {obj["updated"] = updated}
        return obj
    }
}
extension Modrinth {
    static func browse(_ section:String,query:String,version:String,loader:String,tag:String,offset:Int) async throws -> [ProjectHit] {
        guard version.isEmpty || identifier(version) else {throw Issue("请先填写有效的游戏版本。")}
        let raw = try await CoreBridge.call(.search,["section":section,"query":query.trimmed,"version":version,"loader":loader,"tag":tag,"offset":offset])
        let pieces = raw.str("url").components(separatedBy:"?")
        guard pieces.count == 2,pieces[0] == api + "/search" else {throw Issue("无法生成资源搜索条件。")}
        var params = [String:String]()
        for field in pieces[1].split(separator:"&"){
            let pair = field.split(separator:"=",maxSplits:1)
            if pair.count == 2 { params[String(pair[0])] = String(pair[1]).removingPercentEncoding ?? String(pair[1]) }
        }
        let response = try await HTTP.json(api+"/search",params:params)
        return response.list("hits").compactMap{ProjectHit.parse($0,section:section)}
    }
    static func archive(_ hit:ProjectHit,version:String,layout:Layout) async throws -> URL {
        guard identifier(hit.id),hit.platform == "Modrinth",["ItemPack","ItemDataPack"].contains(hit.group) else {throw Issue("当前资源来源不支持直接下载。")}
        let ext = hit.group == "ItemPack" ? ".mrpack":".zip"
        let params = version.isEmpty ? [:]:["game_versions":try HTTP.literal([version])]
        let list = try await HTTP.list(api+"/project/\(hit.id)/version",params:params)
        for release in list where release.str("project_id") == hit.id {
            let files = release.list("files").filter{$0.str("filename").lowercased().hasSuffix(ext)}
            guard let file = files.first(where:{$0.flag("primary")}) ?? files.first,
                  let url = URL(string:file.str("url")),OriginPolicy.valid(url,hosts:["cdn.modrinth.com","cdn-raw.modrinth.com"]),
                  safeName(file.str("filename")),file.num("size")>0,file.num("size")<=536870912,
                  file.obj("hashes").str("sha512").count == 128 else {continue}
            let dest = try layout.cache.confined("Downloads/\(hit.id)/"+file.str("filename"))
            let job = RemoteFile(file.str("url"),dest,file.obj("hashes").str("sha512"),file.num("size"))
            try await job.load(true)
            return dest
        }
        throw Issue("该项目暂无匹配的文件。")
    }
}
enum ProjectNotes {
    static func read(_ layout:Layout) throws -> [String:String] {
        let file = try layout.home.confined("PCL/ResourceNotes.json")
        if !file.exists {return [:]}
        let doc = try file.json(4*1024*1024)
        guard doc.num("Schema")==1,let map = doc["Notes"] as? [String:String] else {throw Issue("无法识别备注文件格式。")}
        return map
    }
    static func set(_ layout:Layout,key:String,value:String) throws -> [String:String] {
        var map = try read(layout)
        map[key] = String(value.trimmed.prefix(2000)).word
        let file = try layout.home.confined("PCL/ResourceNotes.json")
        let doc:Object = ["Schema":1,"Notes":map]
        guard map.count <= 5000,try JSONSerialization.data(withJSONObject:doc).count < 4*1024*1024 else {throw Issue("备注数据已达上限。")}
        try file.writeJSON(doc)
        return map
    }
}
@MainActor extension Desk {
    func reloadProjects(_ hit:ProjectHit? = nil) {
        guard !savingFavorites,!preview else {return}
        savingFavorites = true
        Task {
            defer {savingFavorites = false}
            do {
                let file = try layout.home.confined("PCL/ResourceFavorites.json")
                var request:Object = ["file":file.path]
                if let hit = hit {request["toggle"] = hit.metadata}
                let json = try await CoreBridge.call(.favorites,request)
                savedProjects = json.list("items").compactMap{ProjectHit.parse($0,section:$0.str("section"),stored:true)}
                notes = try ProjectNotes.read(layout)
            } catch {notify(localError(error),error:true)}
        }
    }
    func selectProject(_ hit:ProjectHit) {reloadProjects(hit)}
    func downloadResource(_ hit:ProjectHit,version:String) {
        guard canChange else {return}
        if hit.platform != "Modrinth" || hit.group=="ItemMap" {openLink(hit.link);return}
        if ["ItemPack","ItemDataPack"].contains(hit.group) {
            perform("下载"+hit.title) { [self] _ in
                let file = try await Modrinth.archive(hit,version:version,layout:layout)
                if hit.group == "ItemPack" {
                    let pack = try await Task.detached{try PackPreview.inspect(file)}.value
                    dialog = .pack(pack)
                } else {
                    let panel = NSSavePanel()
                    panel.nameFieldStringValue = file.leaf
                    panel.allowedContentTypes = [.zip]
                    if panel.runModal() == .OK,let target = panel.url {
                        guard !target.isLink else {throw Issue("无法写入符号链接。")}
                        try Data(contentsOf:file,options:.mappedIfSafe).write(to:target,options:.atomic)
                        reveal(target)
                    }
                }
                return nil
            }
        } else if current == nil {change(.library)}
        else {requestInstall(hit)}
    }
}
