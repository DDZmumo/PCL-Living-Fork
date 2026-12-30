// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct LibraryFolder:Codable, Equatable, Identifiable {
    let path:String
    let volume:String?
    var label:String?
    var id:String {(volume ?? "") + path}
    var title:String {label ?? (path.isEmpty ? "默认文件夹":URL(fileURLWithPath:path).lastPathComponent)}

    func url(in storage:ProfileStorage) throws -> URL {
        guard path.isEmpty || (path.hasPrefix("/") && path != "/" && !path.utf8.contains(0)) else {
            throw WorkbenchError("游戏目录不是有效的本机路径。")
        }
        let url = path.isEmpty ? storage.defaultRoot : URL(fileURLWithPath:path,isDirectory:true)
        let info = try url.resourceValues(forKeys:[.isDirectoryKey,.isSymbolicLinkKey,.volumeUUIDStringKey])
        guard info.isDirectory == true,info.isSymbolicLink == false,
              volume == nil || info.volumeUUIDString == volume,
              url.resolvingSymlinksInPath().standardizedFileURL == url.standardizedFileURL else {
            throw WorkbenchError("游戏文件夹已移动或磁盘已断开，请重新选择。")
        }
        return url
    }
}

extension WorkbenchStore {
    func instanceIcon(_ item:Instance) -> String {
        guard let icon = settings.overrides[key(item.id)]?.icon,
              InstanceArtwork.choices.contains(where:{$0.0 == icon}) else {return item.icon}
        return icon
    }
    var selectedLibraryFolder:LibraryFolder {
        LibraryFolder(path:settings.gameRoot,volume:settings.gameVolume)
    }
    var libraryFolders:[LibraryFolder] {
        var known = Set<String>()
        let base = LibraryFolder(path:"",volume:nil)
        return ((settings.libraryFolders ?? []) + [base,selectedLibraryFolder]).filter {known.insert($0.id).inserted}
    }
}

enum InstanceArtwork {
    static let choices = [("Grass","草方块"),("CommandBlock","命令方块"),("Anvil","铁砧"),
                          ("Fabric","布料（Fabric）"),("NeoForge","狐狸（NeoForge）")]
}

struct LibrarySidebarContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var menuID:String?
    @State private var editing:LibraryFolder?
    @State private var label = ""
    private var locked:Bool {store.locked || store.scanning || store.preview}

    private func change(_ folder:LibraryFolder) {
        guard !locked else {return}
        do {
            let url = try folder.url(in:store.storage)
            try ProfileStorage.validateGameDirectory(url)
            var folders = store.libraryFolders
            if !folders.contains(where:{$0.id == folder.id}) {folders.append(folder)}
            if store.settings.libraryFolders != folders {store.settings.libraryFolders = folders}
            store.changeRoot(folder.path)
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func add(create:Bool) {
        guard !locked else {return}
        let panel = NSOpenPanel()
        panel.title = NativeText.localized(create ? "新建游戏文件夹" : "添加已有文件夹")
        panel.message = NativeText.localized(create ? "请新建或选择一个空文件夹。":"请选择包含 versions 的 Minecraft 文件夹。")
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = create
        panel.showsHiddenFiles = true
        guard panel.runModal() == .OK,let url = panel.url?.resolvingSymlinksInPath(),!locked else {return}
        do {
            if create {
                let contents = try FileManager.default.contentsOfDirectory(atPath:url.path)
                guard contents.allSatisfy({$0 == ".DS_Store"}) else {throw WorkbenchError("请选择一个空文件夹。")}
            }
            let volume = try url.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString
            let isDefault = url.standardizedFileURL == store.storage.defaultRoot.resolvingSymlinksInPath().standardizedFileURL
            change(LibraryFolder(path:isDefault ? "":url.path,volume:isDefault ? nil:volume))
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func open(_ folder:LibraryFolder) {
        guard !locked else {return}
        do {
            guard NSWorkspace.shared.open(try folder.url(in:store.storage)) else {throw WorkbenchError("无法打开游戏文件夹。")}
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func rename(_ folder:LibraryFolder, to text:String) {
        guard !locked else {return}
        let title = text.trimmingCharacters(in:.whitespacesAndNewlines)
        store.settings.libraryFolders = store.libraryFolders.map {item in
            guard item.id == folder.id else {return item}
            var copy = item
            copy.label = title.isEmpty ? nil:String(title.prefix(80))
            return copy
        }
    }
    private func command(_ title:String,_ symbol:String,_ action:@escaping ()->Void) -> some View {
        line(NativeText.localized(title),symbol) {menuID = nil;action()}
    }
    private func remove(_ folder:LibraryFolder) {
        guard !locked else {return}
        let remaining = store.libraryFolders.filter {$0.id != folder.id}
        if folder.id == store.selectedLibraryFolder.id {store.changeRoot("")}
        store.settings.libraryFolders = remaining
    }
    private func line(_ title:String,_ icon:String,selected:Bool = false,action:@escaping ()->Void) -> some View {
        Button(action:action) {
            HStack(spacing:10) {
                LauncherGlyph(symbol:icon,size:18)
                Text(title).font(.system(size:14)).lineLimit(1).truncationMode(.middle)
                Spacer(minLength:0)
            }.padding(.leading,11).frame(height:33).contentShape(Rectangle())
        }.buttonStyle(Feedback()).accessibilityAddTraits(selected ? .isSelected:[])
    }
    var body:some View {
        VStack(alignment:.leading,spacing:2) {
            Text("文件夹列表").font(.system(size:12,weight:.medium)).padding(.leading,12).padding(.bottom,3)
            ForEach(store.libraryFolders) {folder in
                let selected = folder.id == store.selectedLibraryFolder.id
                HStack(spacing:0) {
                    line(folder.path.isEmpty && folder.label == nil ? NativeText.localized("默认文件夹"):folder.title,"folder",selected:selected) {change(folder)}
                        .help(folder.path.isEmpty ? store.storage.defaultRoot.path:folder.path)
                    IconAction(symbol:"gearshape",help:"文件夹操作",size:28) {menuID = folder.id}
                        .popover(isPresented:Binding(get:{menuID == folder.id},set:{if !$0 {menuID = nil}})) {
                            VStack(alignment:.leading,spacing:2) {
                                command("打开","folder"){open(folder)}
                                command("刷新","arrow.clockwise"){change(folder)}
                                command("重命名","pencil"){label = folder.title;editing = folder}
                                if folder.label != nil {command("复原名称","arrow.counterclockwise"){rename(folder,to:"")}}
                                if !folder.path.isEmpty {
                                    Divider()
                                    command("移出列表","minus.circle"){remove(folder)}
                                }
                            }.padding(6).frame(width:174)
                        }
                }.padding(.trailing,5)
                    .background(selected ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:8))
                    .disabled(store.locked || store.scanning)
            }
            Text("添加或导入").font(.system(size:12,weight:.medium)).padding(.leading,12).padding(.top,12).padding(.bottom,3)
            line(NativeText.localized("新建游戏文件夹"),"plus"){add(create:true)}.disabled(store.locked || store.scanning)
            line(NativeText.localized("添加已有文件夹"),"folder"){add(create:false)}.disabled(store.locked || store.scanning)
            line(NativeText.localized("安装整合包"),"shippingbox"){store.nav.push(.download(.modpack))}
        }
        .alert("重命名文件夹",isPresented:Binding(get:{editing != nil},set:{if !$0 {editing = nil}}),presenting:editing) {folder in
            TextField("显示名称",text:$label)
            Button("取消",role:.cancel) {}
            Button("确定"){if !locked {rename(folder,to:label)}}
        } message:{_ in Text("只修改列表中的显示名称，保留磁盘上的原文件夹。")}
    }
}

// Finder actions require an existing ordinary directory on the scanned volume.
// A confirmation must still refer to the same directory after the user responds.
struct InstanceLocation:Identifiable {
    let item:Instance
    let folder:LibraryFolder
    let revision:Int
    let directory:URL
    let identity:AnyHashable
    var id:String {item.id}

    @MainActor init(_ item:Instance,store:WorkbenchStore) throws {
        guard !store.preview,!store.locked,!store.scanning,
              store.scan.instances.contains(item),!item.id.contains("/"),!item.id.hasPrefix(".") else {
            throw WorkbenchError("实例列表已变化，请重新选择。")
        }
        self.item = item
        folder = store.selectedLibraryFolder
        revision = store.revision
        let root = try folder.url(in:store.storage)
        directory = root.appendingPathComponent("versions",isDirectory:true).appendingPathComponent(item.id,isDirectory:true)
        let values = try directory.resourceValues(forKeys:[.isDirectoryKey,.isSymbolicLinkKey,.fileResourceIdentifierKey])
        guard values.isDirectory == true,values.isSymbolicLink == false,
              directory.resolvingSymlinksInPath().standardizedFileURL == directory.standardizedFileURL,
              let identifier = values.fileResourceIdentifier as? AnyHashable else {
            throw WorkbenchError("实例目录已移走或包含链接。")
        }
        identity = identifier
    }
    @MainActor static func open(_ item:Instance,in store:WorkbenchStore,child:String? = nil) {
        do {
            let instance = try InstanceLocation(item,store:store)
            var url = instance.directory
            if let child {
                guard ["saves","mods","screenshots"].contains(child) else {return}
                if store.isShared(item.id) {url = try instance.folder.url(in:store.storage)}
                url.appendPathComponent(child,isDirectory:true)
                if !FileManager.default.fileExists(atPath:url.path) {
                    try FileManager.default.createDirectory(at:url,withIntermediateDirectories:false)
                }
            }
            let info = try url.resourceValues(forKeys:[.isDirectoryKey,.isSymbolicLinkKey])
            guard info.isDirectory == true,info.isSymbolicLink == false,NSWorkspace.shared.open(url) else {
                throw WorkbenchError("无法打开实例文件夹。")
            }
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    @MainActor static func requestRemoval(_ item:Instance,in store:WorkbenchStore,pending:Binding<InstanceLocation?>) {
        let page = store.nav.page
        Task { @MainActor in
            do {
                let location = try InstanceLocation(item,store:store)
                try await location.checkRemoval(in:store)
                guard store.nav.page == page,pending.wrappedValue == nil else {return}
                pending.wrappedValue = location
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }

    @MainActor func checkRemoval(in store:WorkbenchStore) async throws {
        let root = try folder.url(in:store.storage)
        let checked:PublishedFile = try await Core.call(.checkInstanceRemoval,[
            "root":root.path,"gameVolume":folder.volume ?? "","id":item.id])
        try Task.checkCancellation()
        let current = try InstanceLocation(item,store:store)
        guard checked.id == item.id,current.folder.id == folder.id,current.revision == revision,
              current.identity == identity,current.directory == directory else {
            throw WorkbenchError("实例已变化，未移动任何文件。")
        }
    }

    @MainActor func recycle(in store:WorkbenchStore) async {
        do {
            // A dependent may have been created while the confirmation was open.
            try await checkRemoval(in:store)
            try FileManager.default.trashItem(at:directory,resultingItemURL:nil)
            store.settings.favorites.remove(store.key(item.id))
            store.settings.overrides[store.key(item.id)] = nil
            if case .instance = store.nav.page {store.nav.visit(.library)}
            store.refresh()
            store.show("已将 \(item.id) 移到废纸篓")
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
}

private struct InstanceRemoval:ViewModifier {
    @EnvironmentObject private var store:WorkbenchStore
    @Binding var pending:InstanceLocation?
    func body(content:Content) -> some View {
        content.alert("版本删除确认",isPresented:Binding(get:{pending != nil},set:{if !$0 {pending = nil}}),presenting:pending) {location in
            Button("取消",role:.cancel) {}
            Button("移到废纸篓",role:.destructive) {Task {await location.recycle(in:store)}}
        } message:{location in
            Text(NativeText.format("确定要将版本「{0}」及其中的存档、模组和设置一起移到废纸篓吗？",location.id) +
                 (store.isShared(location.id) ? NativeText.localized("共享游戏目录中的文件会保留。"):"") + "\n\(location.directory.path)")
        }
    }
}

extension View {
    func confirmInstanceRemoval(_ pending:Binding<InstanceLocation?>) -> some View {
        modifier(InstanceRemoval(pending:pending))
    }
}
