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
    let receive: (PackLease) -> Void
    @State private var query = ""
    @State private var submitted = ""
    @State private var offset = 0
    @State private var results: SearchResults?
    @State private var selected: Project?
    @State private var releases: [PackVersions.Version] = []
    @State private var request = UUID()
    @State private var fetch: PackVersions.Version?
    @State private var failure: String?
    @State private var loading = false

    var body: some View {
        Surface(title:"Modrinth") {
            if let selected {
                HStack(spacing:10) {
                    ProjectMark(project:selected)
                    Text(selected.title).fontWeight(.semibold).lineLimit(1)
                    Spacer()
                    Action(title:"返回搜索", symbol:"chevron.left") {
                        self.selected = nil
                        failure = nil
                        releases = []
                        loading = false
                        fetch = nil
                        request = UUID()
                    }
                }
            } else {
                HStack(spacing:10) {
                    TextField("搜索整合包", text:$query).textFieldStyle(.roundedBorder)
                        .controlSize(.large).onSubmit { search() }
                    Action(title:"搜索",symbol:"magnifyingglass") { search() }
                }.disabled(store.preview)
            }
            if let failure {
                Setting(title:"无法获取整合包", note:failure) {
                    Action(title:"重试") { request = UUID() }
                }
            } else if loading || fetch != nil {
                HStack {
                    ProgressView().controlSize(.small)
                    Text(fetch == nil ? "正在加载…" : "正在下载并校验整合包…")
                    Spacer()
                    if fetch != nil {Action(title:"取消") {fetch = nil}}
                }
            } else if selected != nil {
                versions
            } else if let results {
                rows(results)
            }
        }
        .task(id:request) {
            guard !store.preview else { return }
            failure = nil
            loading = true
            do {
                if let selected {
                    let response: PackVersions = try await Core.call(.packSearch,["project":selected.id])
                    try Task.checkCancellation()
                    releases = response.versions
                } else {
                    let response: SearchResults = try await Core.call(.packSearch,["query":submitted,"offset":offset])
                    try Task.checkCancellation()
                    results = response
                }
            } catch {
                guard !Task.isCancelled else { return }
                failure = error.localizedDescription
            }
            loading = false
        }
        .task(id:fetch?.id) {
            guard let fetch, let selected else { return }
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

    private func search() {
        offset = 0
        submitted = query
        request = UUID()
    }

    @ViewBuilder private func rows(_ page: SearchResults) -> some View {
        if page.projects.isEmpty {Text("没有匹配的整合包，请更换关键词。").opacity(0.75)}
        LazyVStack(spacing:3) {
            ForEach(page.projects) { project in
                HoverRow {
                    ProjectMark(project:project)
                    VStack(alignment:.leading, spacing:4) {
                        Text(project.title).fontWeight(.medium).lineLimit(1)
                        Text(project.author + "  ·  " + project.downloads.formatted() + " 次下载")
                            .font(.callout).opacity(0.74).lineLimit(1)
                        Text(project.summary).font(.caption).opacity(0.74).lineLimit(2)
                    }
                    Spacer()
                    Action(title:"选版本") {selected = project; request = UUID()}
                }
            }
        }
        if offset > 0 || offset + page.returned < page.total {
            HStack {
                Action(title:"上一页") {offset = max(0, offset - 40); request = UUID()}.disabled(offset == 0)
                Spacer()
                Text("第 \(offset / 40 + 1) 页").font(.callout)
                Spacer()
                Action(title:"下一页") {offset += page.returned; request = UUID()}
                    .disabled(page.returned == 0 || offset + page.returned >= page.total || offset + page.returned > 10000)
            }
        }
    }

    @ViewBuilder private var versions: some View {
        if releases.isEmpty { Text("这个项目还没有可用的 .mrpack 文件。").opacity(0.75) }
        LazyVStack(spacing:3) {
            ForEach(releases) { release in
                HStack {
                    VStack(alignment:.leading,spacing:4) {
                        Text(release.number + "  ·  " + release.channel).fontWeight(.medium).lineLimit(1)
                        Text("Minecraft " + release.minecraft + "  ·  " + release.loaders + "  ·  " +
                             ByteCountFormatter.string(fromByteCount:release.size,countStyle:.file))
                            .font(.caption).opacity(0.75).lineLimit(2)
                    }
                    Spacer()
                    Action(title:"下载并预览",symbol:"arrow.down.to.line") {fetch = release}
                        .disabled(store.locked || store.preview)
                }.padding(.vertical,6)
            }
        }
    }
}
