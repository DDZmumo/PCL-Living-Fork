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

    init(title:String) throws {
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

private struct PackVersions: Decodable {
    struct Version: Decodable, Identifiable {
        let id, number, channel, loaders, minecraft, sha512: String
        let size: Int64
    }
    let versions: [Version]
}

struct ModpackOnline: View {
    @EnvironmentObject private var store: WorkbenchStore
    let selected:Project
    let receive:(PackLease)->Void
    @State private var releases:[PackVersions.Version]?
    @State private var request = UUID()
    @State private var fetch:PackVersions.Version?
    @State private var failure:String?

    var body:some View {
        Group {
            if let failure {
                DownloadStatus(message:"",error:failure){request = UUID()}.frosted()
            } else if fetch != nil {
                HStack {
                    ProgressView().controlSize(.small)
                    Text("正在下载并校验整合包…")
                    Spacer()
                    Action(title:"取消"){fetch = nil}
                }.padding(16).frosted()
            } else if let releases {
                if releases.isEmpty {
                    EmptyViewHint(symbol:"shippingbox",title:"没有符合条件的版本",note:"这个项目还没有可用的 .mrpack 文件。")
                } else {
                    PackVersionList(releases:releases) {fetch = $0}
                }
            } else {
                DownloadStatus(message:"正在获取版本列表"){request = UUID()}.frosted()
            }
        }
        .task(id:request) {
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
        .task(id:fetch?.id) {
            guard let fetch else { return }
            do {
                let lease = try PackLease(title:selected.title + " · " + fetch.number)
                let file: PublishedFile = try await Core.call(.packFile,[
                    "root":lease.folder.path,"project":selected.id,"revision":fetch.id,"sha512":fetch.sha512
                ])
                try Task.checkCancellation()
                guard file.id == lease.file.lastPathComponent else { throw WorkbenchError("临时文件名不匹配。") }
                receive(lease)
            } catch {
                guard !Task.isCancelled else { return }
                failure = error.localizedDescription
                self.fetch = nil
            }
        }
    }
}

private struct PackVersionList:View {
    @EnvironmentObject private var store:WorkbenchStore
    let releases:[PackVersions.Version]
    let select:(PackVersions.Version)->Void
    @State private var open = true

    var body:some View {
        DownloadGroup(title:"可用版本",expanded:$open,badge:String(releases.count)) {
            LazyVStack(spacing:0) {
                ForEach(releases) {release in
                    DownloadBand(select:{select(release)}) {
                        BlockIcon(asset:release.channel == "release" ? "Grass":"CommandBlock",size:32)
                        DownloadCaption(title:release.number,
                            info:"Minecraft " + release.minecraft + "  ·  " + release.loaders + "  ·  " +
                                ByteCountFormatter.string(fromByteCount:release.size,countStyle:.file))
                        Image(systemName:"arrow.down.to.line")
                    }.help("下载并预览").disabled(store.locked || store.preview)
                }
            }
        }
    }
}
