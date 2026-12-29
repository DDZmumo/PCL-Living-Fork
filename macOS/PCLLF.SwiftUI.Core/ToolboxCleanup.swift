// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import Darwin

struct CleanupScan:Decodable {
    struct Group:Decodable,Identifiable {
        let id,scope,kind:String
        let count:Int
        let size:Int64
        let examples:[String]
        var title:String {
            switch kind {
            case "crash":return "崩溃报告"
            case "debug":return "调试输出"
            case "natives":return "可重建的原生库"
            default:return "历史日志"
            }
        }
    }
    let skipped:Int
    let groups:[Group]
}

struct CleanupReceipt:Decodable {
    let path:String
    let device:UInt32
    let inode:UInt64
    let count:Int
    let size:Int64

    func target(in root:URL) throws -> URL {
        let url = URL(fileURLWithPath:path,isDirectory:true)
        var info = stat()
        let name = url.lastPathComponent
        guard LaunchCommand.absolutePath(url.deletingLastPathComponent()) == LaunchCommand.absolutePath(root)+"/.workbench/.cleanup",
              name.hasPrefix("PCL-"),name.count == 36,name.dropFirst(4).allSatisfy({$0.isASCII && $0.isHexDigit}),
              LaunchCommand.absolutePath(url.resolvingSymlinksInPath()) == path,
              lstat(path,&info) == 0,info.st_mode & S_IFMT == S_IFDIR,info.st_ino == inode,
              UInt32(bitPattern:info.st_dev) == device else {throw WorkbenchError("清理暂存目录已变化，未移到废纸篓。")}
        return url
    }
}

private struct CleanupLibrary:Identifiable {
    let root:URL
    let fields:Parameters
    let groups:[CleanupScan.Group]
    var id:String {root.path}
}

struct ToolboxCleanup:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.dismiss) private var dismiss
    @State private var area = "instance"
    @State private var days = 7
    @State private var libraries:[CleanupLibrary] = []
    @State private var selection = Set<String>()
    @State private var skipped = 0
    @State private var busy = false
    @State private var failures:[String] = []
    @State private var confirming = false
    @State private var retry = 0

    private var all:[CleanupScan.Group] {libraries.flatMap(\.groups)}
    private var chosen:[CleanupScan.Group] {all.filter{selection.contains($0.id)}}
    private var count:Int {chosen.reduce(0){$0+$1.count}}
    private var size:String {ByteCountFormatter.string(fromByteCount:chosen.reduce(0){$0+$1.size},countStyle:.file)}
    private var identity:String {"\(area)-\(days)-\(retry)-\(store.revision)-\(store.current?.id ?? "")"}

    private func scan() async {
        guard !store.preview else {return}
        let scope = identity
        selection.removeAll()
        libraries = []
        failures = []
        skipped = 0
        busy = true
        defer {if scope == identity {busy = false}}
        let roots = area == "all" ? store.libraryFolders:[store.selectedLibraryFolder]
        let protected = store.libraryFolders.map {folder in
            LaunchCommand.absolutePath(folder.path.isEmpty ? store.storage.defaultRoot:URL(fileURLWithPath:folder.path))
        }
        var checked = Set<String>()
        for folder in roots {
            do {
                let root = try folder.url(in:store.storage)
                let physical = LaunchCommand.absolutePath(root)
                guard checked.insert(physical).inserted else {continue}
                var fields:Parameters = ["root":root.path,"gameVolume":folder.volume ?? "","days":days,"protected":protected]
                if area == "instance",let current = store.current {
                    fields["id"] = current.id
                    fields["shared"] = store.isShared(current.id)
                }
                let result:CleanupScan = try await Core.call(.gameCleanup,fields)
                guard !Task.isCancelled,identity == scope else {return}
                skipped += result.skipped
                if !result.groups.isEmpty {libraries.append(CleanupLibrary(root:root,fields:fields,groups:result.groups))}
            } catch {
                guard !Task.isCancelled,identity == scope else {return}
                failures.append(folder.title+" · "+error.localizedDescription)
            }
        }
        selection = Set(all.filter{$0.kind == "logs"}.map(\.id))
    }
    private func clean() {
        guard !store.locked,!busy,!store.preview,!selection.isEmpty else {return}
        let approved = selection
        let work = libraries.filter{$0.groups.contains{approved.contains($0.id)}}
        dismiss()
        store.perform("清理游戏垃圾") {progress in
            var bytes:Int64 = 0
            var files = 0
            defer {if files > 0 {store.resourcesChanged()}}
            for (index,library) in work.enumerated() {
                try Task.checkCancellation()
                let groups = library.groups.filter{approved.contains($0.id)}
                var input = library.fields
                input["action"] = "stage"
                input["approved"] = true
                input["groups"] = groups.map(\.id)
                let result:CleanupReceipt = try await Core.call(.gameCleanup,input){stage,p in
                    progress(stage,(Double(index)+p)/Double(work.count))
                }
                let folder = try result.target(in:library.root)
                guard result.count == groups.reduce(0,{$0+$1.count}),result.size == groups.reduce(0,{$0+$1.size}) else {
                    throw WorkbenchError("清理范围发生变化，文件已暂存在 "+folder.path)
                }
                do {try FileManager.default.trashItem(at:folder,resultingItemURL:nil)}
                catch {
                    NSWorkspace.shared.activateFileViewerSelecting([folder])
                    throw WorkbenchError("无法移入废纸篓，文件已保留在 "+folder.path)
                }
                bytes += result.size
                files += result.count
            }
            return "已移入废纸篓 \(files) 个文件，共 "+ByteCountFormatter.string(fromByteCount:bytes,countStyle:.file)
        }
    }
    private var header:some View {
        VStack(alignment:.leading,spacing:10) {
            HStack {
                Text("清理游戏垃圾").font(.title2.bold())
                Spacer()
                IconAction(symbol:"arrow.clockwise",help:"重新扫描"){retry += 1}.disabled(busy)
            }
            Text("只移动已核对的历史日志、崩溃报告与生成文件。保留存档、Mod、设置、当前日志及正在运行的版本。")
                .font(.callout).fixedSize(horizontal:false,vertical:true)
            HStack {
                Picker("范围",selection:$area) {
                    if store.current != nil {Text("当前实例").tag("instance")}
                    Text("当前游戏目录").tag("library")
                    Text("所有已添加目录").tag("all")
                }
                Picker("文件时间",selection:$days) {
                    Text("全部时间").tag(0)
                    ForEach([7,30,90],id:\.self){day in Text("\(day) 天前").tag(day)}
                }
            }
            if area == "instance",let item = store.current,store.isShared(item.id) {
                Label("此实例与其他版本共用游戏目录。",systemImage:"info.circle").font(.callout)
            }
        }
    }
    private func row(_ group:CleanupScan.Group)->some View {
        HStack(spacing:12) {
            Toggle(group.title,isOn:Binding(get:{selection.contains(group.id)},set:{on in
                if on {selection.insert(group.id)} else {selection.remove(group.id)}
            })).labelsHidden().toggleStyle(WorkbenchCheckBox())
            VStack(alignment:.leading,spacing:4) {
                Text((group.scope == ".shared" ? NativeText.localized("共享目录"):group.scope)+" · "+NativeText.localized(group.title))
                    .font(.system(size:14,weight:.medium)).lineLimit(1).truncationMode(.middle)
                Text(group.examples.first ?? "").font(.caption).opacity(0.8).lineLimit(1).truncationMode(.middle)
            }.frame(maxWidth:.infinity,alignment:.leading).help(group.examples.joined(separator:"\n"))
            Text(NativeText.format("{0} 项 · ",group.count)+ByteCountFormatter.string(fromByteCount:group.size,countStyle:.file))
                .font(.callout).monospacedDigit()
        }.padding(.vertical,6)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:15) {
            header
            Divider()
            ScrollView {
                LazyVStack(alignment:.leading,spacing:8) {
                    if busy {ProgressView("正在检查游戏文件…").controlSize(.small)}
                    if !busy,libraries.isEmpty,failures.isEmpty {Text("没有符合条件的文件。").padding(.vertical,20)}
                    ForEach(libraries) {library in
                        Text(library.root.path).font(.caption).opacity(0.8).lineLimit(1).truncationMode(.middle)
                        ForEach(library.groups) {row($0)}
                        Divider()
                    }
                    if skipped > 0 {Text("已跳过 \(skipped) 个链接、不可访问项或正在使用的目录。").font(.caption)}
                    ForEach(failures.indices,id:\.self){i in Text(failures[i]).font(.caption).foregroundStyle(.orange)}
                }.padding(.trailing,8)
            }.frame(height:290)
            HStack(spacing:12) {
                Action(title:selection.count == all.count ? "取消全选":"全选"){
                    selection = selection.count == all.count ? []:Set(all.map(\.id))
                }.disabled(busy || all.isEmpty)
                Text(NativeText.format("已选 {0} 个文件 · ",count)+size).font(.callout)
                Spacer()
                Button("取消"){dismiss()}.keyboardShortcut(.cancelAction)
                Action(title:"移到废纸篓",tone:.danger){confirming = true}
                    .disabled(selection.isEmpty || busy || store.locked)
            }
        }.padding(22).frame(width:610)
            .onAppear{if store.current == nil {area = "library"}}
            .task(id:identity){await scan()}
            .alert("将 \(count) 个文件移到废纸篓？",isPresented:$confirming) {
                Button("取消",role:.cancel){}
                Button("移到废纸篓",role:.destructive,action:clean)
            } message:{Text("共 \(size)。废纸篓中的 PCL 文件夹会保留原目录结构。清空废纸篓前仍可取回这些文件。")}
    }
}
