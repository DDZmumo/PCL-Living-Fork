// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct PackageUpdateRelease:Identifiable {
    let id,number,channel,game,loaders:String
    let size:Int64
    private let modrinth:PackVersions.Version?
    private let curse:ResourceRelease?
    init(_ release:PackVersions.Version) {
        id = release.id;number = release.number;channel = release.channel
        game = release.minecraft;loaders = release.loaders;size = release.size
        modrinth = release;curse = nil
    }
    init(_ release:ResourceRelease) {
        id = release.id;number = release.number;channel = release.channel
        game = release.games.prefix(3).joined(separator:", ")
        loaders = release.loaders.joined(separator:" / ")
        size = release.size
        modrinth = nil;curse = release
    }

    func download(project:String,report:@escaping ProgressUpdate) async throws -> PackageSource {
        if let release = modrinth {
            let archive = try PackLease(title:number,project:project,revision:release.id)
            let result:PublishedFile = try await Core.call(.packFile,[
                "root":archive.folder.path,"project":project,"revision":release.id,"sha512":release.sha512
            ],report:report)
            guard result.id == archive.file.lastPathComponent else {throw WorkbenchError("下载的文件名不匹配。")}
            return PackageSource(archive:archive.file,modrinth:archive)
        }
        guard let release = curse,let sha1 = release.sha1 else {throw WorkbenchError("文件缺少校验值。")}
        let archive = try CurseLease(title:number,project:project,revision:release.id)
        let result:PublishedFile = try await Core.call(.saveResource,[
            "root":archive.folder.path,"project":project,"revision":release.id,"file":release.file,
            "size":release.size,"sha1":sha1,"kind":"modpack","name":archive.file.lastPathComponent
        ],report:report)
        guard result.id == archive.file.lastPathComponent else {throw WorkbenchError("下载的文件名不匹配。")}
        return PackageSource(archive:archive.file,curse:archive)
    }
}

struct PackageUpdateOnline:View {
    @EnvironmentObject private var store:WorkbenchStore
    let status:PackageStatus
    let ready:Bool
    let select:(String,PackageUpdateRelease)->Void
    @State private var query:String
    @State private var source = "modrinth"
    @State private var project:String?
    @State private var selected:Project?
    @State private var projects:[Project]?
    @State private var releases:[PackageUpdateRelease]?
    @State private var error:String?
    @State private var version = ""
    @State private var channel = "release"
    @State private var request = 0

    init(status:PackageStatus,ready:Bool,select:@escaping (String,PackageUpdateRelease)->Void) {
        self.status = status
        self.ready = ready
        self.select = select
        _project = State(initialValue:status.project)
        _query = State(initialValue:status.name)
    }
    private struct CurseReleases:Decodable {let versions:[ResourceRelease]}
    var body:some View {
        VStack(alignment:.leading,spacing:14) {
            if let project {
                HStack {
                    if status.project == nil {
                        IconAction(symbol:"chevron.left",help:"重新选择项目"){
                            self.project = nil;selected = nil;releases = nil;error = nil
                        }
                    }
                    DownloadCaption(title:selected?.title ?? status.name,
                                    info:(project.hasPrefix("cf:") ? "CurseForge":"Modrinth")+" · "+project)
                    IconAction(symbol:"arrow.clockwise",help:"刷新版本列表"){request += 1}
                }.padding(14).frosted()
                if let releases {releaseList(project,releases)}
                else {DownloadStatus(message:"正在检查可用版本",error:error){request += 1}.frosted()}
            } else {
                Surface(title:"选择整合包来源") {
                    WorkbenchSegments(title:"平台",selection:$source,entries:[
                        ("modrinth","Modrinth"),("curseforge","CurseForge")]).frame(width:246)
                        .onChange(of:source){_ in request += 1}
                    DownloadSearch(text:$query,placeholder:"搜索整合包",search:{request += 1})
                    Text("请核对项目名和作者。确认更新之前，当前实例的来源不会改变。").font(.callout).opacity(0.8)
                    if let projects {
                        if projects.isEmpty {Text("没有符合条件的整合包。")}
                        ForEach(projects) {item in
                            DownloadBand(select:{selected = item;project = item.id;request += 1}) {
                                DownloadCaption(title:item.title,info:item.author+" · "+item.id)
                                Image(systemName:"chevron.right")
                            }
                        }
                    } else {DownloadStatus(message:"正在搜索项目",error:error){request += 1}}
                }
            }
        }.task(id:request) {
            guard !store.preview else {return}
            error = nil
            do {
                if let project {
                    releases = nil
                    let list:[PackageUpdateRelease]
                    if project.hasPrefix("cf:") {
                        let reply:CurseReleases = try await Core.call(.resourceIndex,["project":project,"kind":"modpack"])
                        list = reply.versions.map(PackageUpdateRelease.init)
                    } else {
                        let reply:PackVersions = try await Core.call(.packSearch,["project":project])
                        list = reply.versions.map(PackageUpdateRelease.init)
                    }
                    try Task.checkCancellation()
                    var seen = Set<String>()
                    releases = list.filter{seen.insert($0.id).inserted}
                    channel = list.contains{$0.channel == "release"} ? "release":""
                } else {
                    projects = nil
                    let reply:SearchResults = try await Core.call(.packSearch,["source":source,"query":query,"limit":15])
                    try Task.checkCancellation()
                    projects = reply.projects
                }
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }

    private func releaseList(_ project:String,_ list:[PackageUpdateRelease])->some View {
        let visible = list.filter{(channel.isEmpty || $0.channel == channel) &&
            (version.isEmpty || $0.number.localizedCaseInsensitiveContains(version) || $0.game.localizedCaseInsensitiveContains(version))}
        let labels = ["release":"正式版","beta":"测试版","alpha":"早期测试版","":"全部"]
        return Surface(title:"版本列表") {
            DownloadSearch(text:$version,placeholder:"搜索版本号或 Minecraft 版本",live:true,search:{})
            ScrollView(.horizontal,showsIndicators:false) {
                HStack(spacing:6) {
                    ForEach(["release","beta","alpha",""],id:\.self) {key in
                        let count = key.isEmpty ? list.count:list.filter{$0.channel == key}.count
                        ResourceFilter(title:(labels[key] ?? key)+"（"+String(count)+"）",symbol:"tag",
                                       selected:channel == key){channel = key}
                    }
                }
            }
            if visible.isEmpty {Text("没有符合条件的版本。").opacity(0.76)}
            else {
                Text("选择版本后将下载、校验并预览差异。").font(.callout).opacity(0.78)
                ScrollView {
                    LazyVStack(spacing:0) {
                        ForEach(visible) {release in
                            let current = status.revision == release.id
                            DownloadBand(selected:current,select:{select(project,release)}) {
                                BlockIcon(asset:release.channel == "release" ? "Grass":"CommandBlock",size:32)
                                DownloadCaption(title:release.number,info:[release.game,release.loaders,
                                    ByteCountFormatter.string(fromByteCount:release.size,countStyle:.file)]
                                    .filter{!$0.isEmpty}.joined(separator:" · "))
                                if current {Text("当前版本").font(.callout)}
                                else {Image(systemName:"arrow.down.to.line")}
                            }.disabled(!ready || current)
                        }
                    }
                }.frame(height:min(440,CGFloat(visible.count)*52))
            }
        }
    }
}
