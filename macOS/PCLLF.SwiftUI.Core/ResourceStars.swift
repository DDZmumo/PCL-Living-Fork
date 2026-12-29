// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

extension Project {
    var wikiURL:URL? {
        guard let wikiID,wikiID > 0,category == .mod || category == .datapack else {return nil}
        return URL(string:"https://www.mcmod.cn/class/"+String(wikiID)+".html")
    }
    var otherKind:ContentType? {
        guard let kinds,kinds.contains("mod"),kinds.contains("datapack") else {return nil}
        return category == .mod ? .datapack:category == .datapack ? .mod:nil
    }
    func asType(_ type:ContentType)->Project {
        .init(id:id,title:title,author:author,summary:summary,kind:type.key,downloads:downloads,icon:icon,
              gameVersions:gameVersions,loaders:loaders,tags:tags,updated:updated,website:website,slug:slug,wikiID:wikiID,
              kinds:kinds,alternateID:alternateID,verifiedPairs:verifiedPairs)
    }
}

extension WorkbenchStore {
    func openCatalogProject(_ id:String) {
        guard !preview else {return}
        let page = nav.page
        Task {
            do {
                let item:Project = try await Core.call(.resourceIndex,["action":"card","project":id])
                guard nav.page == page,item.id == id else {return}
                nav.push(.project(item))
            } catch where Task.isCancelled {}
            catch {if nav.page == page {failure = Message(text:error.localizedDescription)}}
        }
    }
}

private struct StarSheetFrame<Content:View>:View {
    @Environment(\.workbench) private var style
    @Environment(\.dismiss) private var dismiss
    let title:String
    @ViewBuilder let content:Content
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Text(title).font(.system(size:19,weight:.semibold)).lineLimit(1)
                Spacer()
                IconAction(symbol:"xmark",help:"关闭星图"){dismiss()}.keyboardShortcut(.cancelAction)
            }
            content
        }.padding(20).frame(width:840,height:578)
            .background(style.paper).foregroundStyle(style.ink)
            .environment(\.colorScheme,style.dark ? .dark:.light)
    }
}

struct InstalledStarSheet:View {
    let network:ModNetwork
    let reveal:(String)->Void
    @State private var limit = 50
    var body:some View {
        StarSheetFrame(title:"模组依赖图") {
            Text(network.incomplete ? "关系较多，部分连线未显示。":"本地文件的依赖关系。选择节点切换中心，拖动或双指缩放。")
                .font(.system(size:12.5)).opacity(0.8)
            ModStarView(network:network,limit:$limit,open:{node in reveal(node.id)},local:true)
        }
    }
}

struct ResourceStarSheet:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.dismiss) private var dismiss
    let project:Project
    let versions:[ResourceRelease]
    let initial:String?
    @State private var chosen = ""
    @State private var network:ModNetwork?
    @State private var reading = false
    @State private var limit = 50
    @State private var retry = 0
    @State private var failure:String?
    @State private var offset = 0
    private var current:ResourceRelease? {versions.first{$0.id == (chosen.isEmpty ? initial ?? "":chosen)} ?? versions.first}
    private var status:String {
        if let failure {return failure}
        if reading {return "正在查找关联模组…"}
        if network?.incomplete == true {return "部分查询未完成，已保留查到的关系。"}
        return "前置来自所选文件的声明。关联项目按平台文件抽样，可能来自其他版本。"
    }
    var body:some View {
        StarSheetFrame(title:"模组星图 · "+project.title) {
            if let selected = current {
                HStack(spacing:10) {
                    DownloadChoice(label:"选择模组文件",value:Binding(get:{selected.id},set:{chosen = $0}),
                        options:versions.map(\.id),title:{id in
                            guard let value = versions.first(where:{$0.id == id}) else {return id}
                            return value.number+" · "+value.loaders.joined(separator:"/")+" · "+value.id
                        }).frame(width:300)
                    Text(status).font(.system(size:12)).lineLimit(2).opacity(0.85).help(status)
                    Spacer(minLength:0)
                    if reading {ProgressView().controlSize(.small)}
                    else if failure != nil || network?.incomplete == true {
                        Action(title:"重试"){retry += 1}
                    } else if offset > 0 {Action(title:"继续查找"){retry += 1}}
                }
                ModStarView(network:network ?? .declared(project:project,release:selected),limit:$limit,open:{node in
                    guard let id = node.project,id != project.id else {dismiss();return}
                    dismiss()
                    store.openCatalogProject(id)
                }).id(selected.id)
            } else {Text("未找到可用的模组文件。")}
        }
        .task(id:(current?.id ?? "")+"#"+String(retry)) {
            guard let release = current,!store.preview else {return}
            await load(release)
        }
        .onChange(of:current?.id) {_ in network = nil;offset = 0;failure = nil}
    }

    private func load(_ release:ResourceRelease) async {
        reading = true
        failure = nil
        var empty = 0
        defer {if !Task.isCancelled {reading = false}}
        do {
            repeat {
                let start = max(0,offset)
                var args:Parameters = ["action":"stars","project":project.id,"revision":release.id,"offset":start]
                args["sha1"] = release.sha1
                args["sha512"] = release.sha512
                let batch:ModNetwork = try await Core.call(.resourceIndex,args)
                guard !Task.isCancelled,release.id == current?.id else {return}
                let previous = network?.nodes.count ?? 0
                let value = network?.merging(batch) ?? batch
                network = value
                empty = value.nodes.count <= previous ? empty+1:0
                if batch.incomplete {offset = start;return}
                offset = batch.next > start ? batch.next:-1
            } while offset >= 0 && (network?.nodes.count ?? 0)<limit && empty<3
        } catch where Task.isCancelled {}
        catch {failure = error.localizedDescription}
    }
}
