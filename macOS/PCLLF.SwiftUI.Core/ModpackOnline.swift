// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import Darwin

// The search task hands this lease to the preview, which in turn retains it
// in the installation task. It never owns a user's locally selected archive.
final class PackLease {
    let folder: URL
    let title: String
    private let descriptor: Int32
    var file: URL { folder.appendingPathComponent("download.mrpack") }

    let project,revision:String?
    init(title:String,project:String? = nil,revision:String? = nil) throws {
        self.project = project
        self.revision = revision
        self.title = title
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("PCLLF-pack-" + UUID().uuidString, isDirectory:true)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        descriptor = open(folder.path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        guard descriptor >= 0 else {
            _ = rmdir(folder.path)
            throw WorkbenchError("无法打开整合包临时目录。")
        }
    }
    deinit {
        for name in ["download.mrpack",".download.part"] {
            _ = unlinkat(descriptor, name, 0)
        }
        var opened = stat(), current = stat()
        if fstat(descriptor, &opened) == 0, lstat(folder.path, &current) == 0,
           opened.st_dev == current.st_dev, opened.st_ino == current.st_ino {
            _ = rmdir(folder.path)
        }
        close(descriptor)
    }
}

struct PackFilter:Hashable {
    var version:String
    var loader:String

    init(version:String = "",loader:String = "") {
        self.version = version
        self.loader = loader.lowercased()
    }

    func matches(games:[String],loaders:[String]) -> Bool {
        (version.isEmpty || games.contains(version)) &&
        (loader.isEmpty || loaders.contains{ $0.lowercased() == loader })
    }
}

struct PackVersions: Decodable {
    struct Version: Decodable, Identifiable {
        let id, number, channel, loaders, minecraft, sha512: String
        let size: Int64
        var games:[String] {minecraft.components(separatedBy:", ")}
        var loaderNames:[String] {loaders.lowercased().components(separatedBy:", ")}
        func matches(_ filter:PackFilter,channel selected:String) -> Bool {
            (selected.isEmpty || channel == selected) && filter.matches(games:games,loaders:loaderNames)
        }
    }
    let versions: [Version]
}

extension Project {
    var archiveKey:String {(isCurseForge ? "curse-zip:":"pack:")+id}
}

// Read the current queue entry even when a project is reopened mid-transfer.
// An old page must never cancel another project's job or own its completion.
struct ArchiveProgress:View {
    @EnvironmentObject private var store:WorkbenchStore
    let job:WorkItem
    var body:some View {
        HStack {
            ProgressView().controlSize(.small)
            Text(job.stopping ? "正在取消…" : job.queued ? "正在排队…" : "正在下载并校验文件…")
            Spacer()
            Action(title:"任务管理"){store.openTaskManager()}
            Action(title:"取消"){store.cancel(job.id)}.disabled(job.stopping || !job.canCancel)
        }.padding(16).frosted()
    }
}

struct ModpackOnline: View {
    @EnvironmentObject private var store: WorkbenchStore
    let selected:Project
    @State var filter = PackFilter()
    let receive:(PackLease)->Void
    @State private var releases:[PackVersions.Version]?
    @State private var request = UUID()
    private var pending:PackLease? {store.downloadHistory.pendingPacks[selected.id]}
    @State private var failure:String?

    var body:some View {
        Group {
            if let job = store.jobs.first(where:{$0.key == selected.archiveKey}) {
                ArchiveProgress(job:job)
            } else if let failure {
                DownloadStatus(message:"",error:failure){request = UUID()}.frosted()
            } else if let releases {
                if releases.isEmpty {
                    EmptyViewHint(symbol:"shippingbox",title:"没有符合条件的版本",note:"这个项目还没有可用的 .mrpack 文件。")
                } else {
                    PackVersionList(project:selected,releases:releases,filter:$filter,select:download)
                }
            } else {
                DownloadStatus(message:"正在获取版本列表"){request = UUID()}.frosted()
            }
        }
        .task(id:pending?.folder) {
            if !Task.isCancelled,let pending {receive(pending)}
        }
        .task(id:request) {
            guard pending == nil else {return}
            failure = nil
            releases = nil
            guard !store.preview else {releases = [];return}
            do {
                let response:PackVersions = try await Core.call(.packSearch,["project":selected.id])
                try Task.checkCancellation()
                releases = response.versions
            } catch {
                guard !Task.isCancelled else {return}
                failure = error.localizedDescription
            }
        }
    }
    private func download(_ release:PackVersions.Version) {
        guard !store.preview,!store.exclusiveBusy,pending == nil else {return}
        let history = store.downloadHistory
        store.perform("下载整合包 "+selected.title,kind:.transfer,key:selected.archiveKey) { [selected] update in
            let lease = try PackLease(title:selected.title + " · " + release.number,project:selected.id,revision:release.id)
            let file:PublishedFile = try await Core.call(.packFile,[
                "root":lease.folder.path,"project":selected.id,"revision":release.id,"sha512":release.sha512
            ],report:update)
            try Task.checkCancellation()
            guard file.id == lease.file.lastPathComponent else {throw WorkbenchError("临时文件名不匹配。")}
            history.pendingPacks[selected.id] = lease
            return "整合包已校验 · 请在项目详情确认安装"
        }
    }
}

private struct PackVersionList:View {
    @EnvironmentObject private var store:WorkbenchStore
    let project:Project
    let releases:[PackVersions.Version]
    @Binding var filter:PackFilter
    let select:(PackVersions.Version)->Void
    @State private var open = true
    @State private var channel = ""
    var body:some View {
        let visible = releases.filter{$0.matches(filter,channel:channel)}
        let games = Set(releases.flatMap(\.games)).union([filter.version]).subtracting([""])
            .sorted{$0.localizedStandardCompare($1) == .orderedDescending}
        let loaders = Set(releases.flatMap(\.loaderNames)).union([filter.loader]).subtracting([""]).sorted()
        HStack(spacing:8) {
            DownloadChoice(label:"游戏版本",value:$filter.version,options:[""]+games,title:{$0.isEmpty ? "全部版本":$0})
            DownloadChoice(label:"加载器",value:$filter.loader,options:[""]+loaders,title:{$0.isEmpty ? "全部加载器":$0.capitalized})
            DownloadChoice(label:"发布类型",value:$channel,options:["","release","beta","alpha"],title:{["":"全部类型","release":"正式版","beta":"测试版","alpha":"预览版"][$0] ?? $0})
        }.padding(16).frosted(radius:14)
        DownloadGroup(title:"可用版本",expanded:$open,badge:String(visible.count)) {
            LazyVStack(spacing:0) {
                if visible.isEmpty {Text("没有符合条件的版本。").padding(12)}
                ForEach(visible) {release in
                    HStack(spacing:0) {
                        DownloadBand(select:{select(release)}) {
                            BlockIcon(asset:release.channel == "release" ? "Grass":"CommandBlock",size:32)
                            DownloadCaption(title:release.number,
                                info:"Minecraft " + release.minecraft + "  ·  " + release.loaders + "  ·  " +
                                    ByteCountFormatter.string(fromByteCount:release.size,countStyle:.file))
                            Image(systemName:"arrow.down.to.line")
                        }.help("下载并预览").disabled(store.exclusiveBusy || store.preview)
                        ResourceNotesButton(project:project,revision:release.id,compact:true)
                    }
                }
            }
        }
    }
}
