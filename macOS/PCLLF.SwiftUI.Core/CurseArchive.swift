// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import Darwin

struct CurseMaps: View {
    var favorites = false
    @State private var online = false
    var body:some View {
        VStack(spacing:10) {
            WorkbenchSegments(title:"地图来源",selection:$online,entries:[
                (false,"本地地图"),(true,"CurseForge")]).frame(width:240)
            if online {ProjectBrowser(kind:.map,favorites:favorites)}
            else { MapContent(favorites:favorites) }
        }
    }
}

// Only files downloaded by this app are leased. References are carried into
// queued operations to keep archives alive across navigation and cancellation.
final class CurseLease {
    let folder:URL
    let title:String
    var file:URL {folder.appendingPathComponent("archive.zip")}
    private let handle:Int32
    let project,revision:String?
    init(title:String,project:String? = nil,revision:String? = nil) throws {
        self.project = project
        self.revision = revision
        self.title = title
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("PCLLF-Curse-"+UUID().uuidString,isDirectory:true)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        handle = open(folder.path,O_RDONLY|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC)
        guard handle>=0 else {_ = rmdir(folder.path);throw WorkbenchError("无法打开下载目录。")}
    }
    deinit {
        _ = unlinkat(handle,"archive.zip",0)
        var saved=stat(),live=stat()
        if fstat(handle,&saved)==0,lstat(folder.path,&live)==0,saved.st_dev==live.st_dev,saved.st_ino==live.st_ino {
            _ = rmdir(folder.path)
        }
        close(handle)
    }
}

struct CurseArchiveView:View {
    @EnvironmentObject private var store:WorkbenchStore
    let project:Project
    @State private var lease:CurseLease?
    private var pending:CurseLease? {store.downloadHistory.pendingCurse[project.id]}
    @State private var name = ""
    @State private var filter:PackFilter
    private let showLoader:Bool
    @State private var trusted = false
    @State private var options:[ResourceRelease]?
    private var locked:Bool {store.preview || store.exclusiveBusy || store.isDownloading(project.archiveKey)}
    init(project:Project,filter:PackFilter = .init()) {
        self.project = project
        let applied = project.kind == "modpack" ? filter : PackFilter()
        _filter = State(initialValue:applied)
        showLoader = !applied.loader.isEmpty
    }
    var body:some View {
        Group {
            if let lease {
                if project.kind == "modpack" {
                    ModpackContent(project:project,curseLease:lease,closeCurse:close)
                } else {map(lease)}
            } else if let job = store.jobs.first(where:{$0.key == project.archiveKey}) {
                ArchiveProgress(job:job)
            } else {
                ReleaseFeed(project:project,game:filter.version,versions:$options) {options in
                    let versions = Set(options.flatMap(\.games)).union(project.gameVersions ?? []).union([filter.version])
                        .subtracting([""]).sorted{$0.localizedStandardCompare($1) == .orderedDescending}
                    let visible = options.filter{filter.matches(games:$0.games,loaders:$0.loaders)}
                    HStack {
                        Text("游戏版本")
                        DownloadChoice(label:"游戏版本",value:$filter.version,options:[""]+versions,title:{$0.isEmpty ? "全部版本":$0})
                        if showLoader {
                            let loaders = Set(options.flatMap(\.loaders)).union([filter.loader]).subtracting([""]).sorted()
                            DownloadChoice(label:"加载器",value:$filter.loader,options:[""]+loaders,title:{$0.isEmpty ? "全部加载器":$0.capitalized})
                        }
                    }.padding(14).frosted()
                    Surface(title:"CurseForge 版本") {
                        if visible.isEmpty {Text("没有符合条件的版本。").padding(12)}
                        ForEach(visible) {release in
                            HStack(spacing:0) {
                                DownloadBand(select:{fetch(release)}) {
                                    BlockIcon(asset:"Grass",size:32)
                                    DownloadCaption(title:release.number,info:[release.games.prefix(3).joined(separator:", "),release.label,
                                        release.loaders.joined(separator:" / "),String(release.date.prefix(10))].filter{!$0.isEmpty}.joined(separator:" · "))
                                    Image(systemName:"arrow.down.to.line")
                                }.disabled(locked).help("下载并预览")
                                ResourceNotesButton(project:project,revision:release.id,compact:true)
                            }
                        }
                    }
                }
            }
        }
        .task(id:pending?.folder) {
            guard !Task.isCancelled,let pending else {return}
            lease = pending
            name = project.title
        }
    }
    private func close() {
        if pending === lease {store.downloadHistory.pendingCurse[project.id] = nil}
        lease=nil
        trusted=false
    }
    private func fetch(_ release:ResourceRelease) {
        guard !locked,pending == nil,let hash = release.sha1 else {return}
        let history = store.downloadHistory
        store.perform("下载 "+project.title,kind:.transfer,key:project.archiveKey) { [project] update in
            let downloaded = try CurseLease(title:project.title+" · "+release.number,project:project.id,revision:release.id)
            let _:PublishedFile = try await Core.call(.saveResource,[
                "root":downloaded.folder.path,"project":project.id,"revision":release.id,
                "file":release.file,"size":release.size,"sha1":hash,"kind":project.kind,
                "name":downloaded.file.lastPathComponent],report:update)
            try Task.checkCancellation()
            history.pendingCurse[project.id] = downloaded
            return "下载完成，请在资源详情中确认安装。"
        }
    }
    private func map(_ archive:CurseLease)->some View {
        Surface(title:"导入地图") {
            if let instance = store.current {
                Setting(title:archive.title,note:NativeText.format("目标实例 · {0}",instance.title),verbatimTitle:true) {
                    Action(title:"返回"){close()}
                }
                TextField("世界文件夹名称",text:$name).glassInput()
                HStack {
                    Toggle("我信任地图中的数据包和命令",isOn:$trusted).toggleStyle(WorkbenchCheckBox())
                    Spacer()
                    Action(title:"导入",prominent:true) {
                        let params:Parameters = ["id":instance.id,"root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","shared":store.isShared(instance.id),
                            "archive":archive.file.path,"name":name.trimmingCharacters(in:.whitespacesAndNewlines)]
                        let queued = store.perform("导入地图"){report in
                            defer {withExtendedLifetime(archive){}}
                            let result:PublishedFile = try await Core.call(.worldResource,params,report:report)
                            store.resourcesChanged()
                            return "已导入地图 "+result.id
                        }
                        if queued != nil {close()}
                    }.disabled(!trusted || name.isEmpty || store.locked || store.scanning || store.preview)
                }
            } else {
                Setting(title:"尚未选择实例",note:"请选择实例后再导入。"){Action(title:"返回"){close()}}
            }
        }
    }
}
