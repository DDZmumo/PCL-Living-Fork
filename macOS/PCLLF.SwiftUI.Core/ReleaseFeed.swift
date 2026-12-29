// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct ReleasePage:Decodable {
    let versions:[ResourceRelease]
    let next:Int?
    let kinds:[String]?

    static func request(_ project:Project,game:String,cursor:Int)->Parameters {
        var args:Parameters=["project":project.id,"kind":project.kind]
        if project.isCurseForge {
            args["filePage"]=cursor
            args["version"]=game
        }
        return args
    }
    func append(to previous:[ResourceRelease],at offset:Int)throws -> [ResourceRelease] {
        guard next.map({$0>offset && $0<10000}) != false else {throw WorkbenchError("资源版本页码无效。")}
        var ids=Set(previous.map(\.id))
        return previous + versions.filter{ids.insert($0.id).inserted}
    }
}

// Fetch one CurseForge page at a time. A large project can have thousands of
// files. Show useful results while the user chooses a version filter, without
// waiting for every older release or assuming the first page is exhaustive.
struct ReleaseFeed<Content:View>:View {
    @EnvironmentObject private var store:WorkbenchStore
    let project:Project
    let game:String
    @Binding var versions:[ResourceRelease]?
    var types:Binding<[String]?>?
    @ViewBuilder let content:([ResourceRelease])->Content
    @State private var failure:String?
    @State private var retry=0
    @State private var selectedGame=""
    @State private var page=0
    @State private var next:Int?
    @State private var busy=false
    @State private var generation=UUID()
    private var filter:String {project.isCurseForge ? game:""}
    private var offset:Int {filter==selectedGame ? page:0}
    private var key:String {project.id+"#"+project.kind+"#"+filter+"#"+String(offset)+"#"+String(retry)}
    var body:some View {
        Group {
            if let versions {
                content(versions)
                if busy || failure != nil {
                    DownloadStatus(message:"正在读取更多版本…",error:failure){retry+=1}.frosted()
                } else if let next {
                    Action(title:"加载更多版本",symbol:"chevron.down") {
                        selectedGame=filter
                        page=next
                    }.frame(maxWidth:.infinity)
                }
            } else {
                DownloadStatus(message:"正在获取版本列表",error:failure){retry+=1}.frosted()
            }
        }
        .task(id:key) {
            let id=UUID()
            generation=id
            let cursor=offset,requested=filter
            selectedGame=requested;page=cursor
            if cursor==0 {versions=nil}
            next=nil;failure=nil;busy=true
            defer {if generation==id {busy=false}}
            guard !store.preview else {versions=store.downloadHistory.previewVersions[project.id] ?? [];return}
            do {
                let result:ReleasePage=try await Core.call(.resourceIndex,
                    ReleasePage.request(project,game:requested,cursor:cursor))
                try Task.checkCancellation()
                guard generation==id,filter==requested else {return}
                let displayed=try result.append(to:cursor==0 ? []:versions ?? [],at:cursor)
                versions=displayed
                next=result.next
                if result.kinds?.count==2 {types?.wrappedValue=result.kinds}
                store.recordCompatibility(displayed,for:project,partial:result.next != nil || !requested.isEmpty)
            } catch where Task.isCancelled {return}
            catch {if generation==id {failure=error.localizedDescription}}
        }
    }
}
