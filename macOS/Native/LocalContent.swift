// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers
import QuickLook
import ImageIO
import Darwin

struct LocalInventory: Decodable {
    struct Entry: Decodable, Identifiable {
        let id, detail, date, stamp: String
        let directory: Bool
        let size: Int64
        let icon: Data?
    }
    let folder: String
    let items: [Entry]
}

struct LocalPath: Decodable { let path: String }
struct LocalSelection: Decodable { let paths: [String] }

struct LocalScope: Hashable {
    let root, volume, id: String
    let revision: Int
    let pane: InstancePane

    @MainActor func current(_ store: WorkbenchStore) -> Bool {
        root == store.root.path && volume == (store.settings.gameVolume ?? "") &&
        revision == store.revision && store.scan.instances.contains { $0.id == id }
    }
    @MainActor func writable(_ store: WorkbenchStore) -> Bool {
        current(store) && !store.locked && !store.scanning && !store.preview
    }
    var input: Parameters {
        var result: Parameters = ["root": root, "gameVolume": volume, "id": id]
        switch pane {
        case .packs: result["kind"] = "packs"
        case .shaders: result["kind"] = "shaders"
        case .screenshots: result["kind"] = "screenshots"
        case .schematics: result["kind"] = "schematics"
        default: break
        }
        return result
    }
}

struct LocalContent: View {
    @EnvironmentObject private var store: WorkbenchStore
    let item: Instance
    let pane: InstancePane

    var body: some View {
        let scope = LocalScope(root: store.root.path, volume: store.settings.gameVolume ?? "",
                               id: item.id, revision: store.revision, pane: pane)
        Group {
            if pane == .keys { LocalKeys(scope: scope) }
            else { LocalFiles(scope: scope) }
        }.id(scope)
    }
}

struct LocalSearch: View {
    @Environment(\.workbench) private var style
    @Binding var query: String
    let prompt: String
    let refresh: () -> Void
    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "magnifyingglass").opacity(0.65)
            TextField(prompt, text: $query).textFieldStyle(.plain)
            if !query.isEmpty {
                IconAction(symbol: "xmark.circle.fill", help: "清空搜索", size: 24) { query = "" }
            }
            IconAction(symbol: "arrow.clockwise", help: "刷新", size: 26, action: refresh)
        }.padding(.horizontal,10).frame(height:32)
            .background(style.ink.opacity(0.065),in:RoundedRectangle(cornerRadius:8))
            .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
    }
}

struct ResourceFilter:View {
    @Environment(\.workbench) private var style
    @State private var hover = false
    let title:String
    let symbol:String
    let selected:Bool
    let choose:()->Void
    var body:some View {
        Button(action:choose) {
            HStack(spacing:6) {
                LauncherGlyph(symbol:symbol,size:14)
                Text(title).font(.system(size:13)).lineLimit(1)
            }.padding(.horizontal,9).frame(minHeight:30)
                .background(style.ink.opacity(selected ? 0.14:hover ? 0.08:0),in:RoundedRectangle(cornerRadius:8))
                .contentShape(Rectangle())
        }.buttonStyle(Feedback()).onHover {hover = $0}.animation(style.fade,value:hover)
            .accessibilityAddTraits(selected ? .isSelected:[])
    }
}
private struct LocalFiles: View {
    @EnvironmentObject private var store: WorkbenchStore
    let scope: LocalScope
    @State private var inventory: LocalInventory?
    @State private var errorText: String?
    @State private var reload = 0
    @State private var query = ""
    @State private var filter = 0
    @State private var order = 0
    @State private var sorting = false
    private let sortTitles = ["最近修改","名称","大小"]
    @State private var previewURL: URL?
    @State private var dragging = false
    @State private var selection = Set<String>()

    private var pane: InstancePane { scope.pane }
    private var accepts: [UTType] {
        switch pane {
        case .screenshots: return [.png, .jpeg, .bmp]
        case .schematics: return ["litematic", "schem", "schematic", "nbt"].compactMap { UTType(filenameExtension: $0) }
        default: return [.zip]
        }
    }
    private var hint: String {
        switch pane {
        case .screenshots: return "在游戏内截图或拖入 PNG、JPEG、BMP 图片。"
        case .schematics: return "拖入 .litematic、.schem、.schematic 或 .nbt 文件。"
        default: return "拖入 ZIP 安装包，或从「下载」查找新资源。"
        }
    }

    private func filtered(_ entries: [LocalInventory.Entry]) -> [LocalInventory.Entry] {
        let text = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let matches = entries.filter {
            (filter == 0 || (filter == 2) == $0.directory) &&
            (text.isEmpty || ($0.id + " " + $0.detail).localizedCaseInsensitiveContains(text))
        }
        switch order {
        case 1: return matches.sorted { $0.id.localizedStandardCompare($1.id) == .orderedAscending }
        case 2: return matches.sorted { $0.size > $1.size }
        default: return matches
        }
    }

    private func open(_ entry: LocalInventory.Entry? = nil, preview: Bool = false) {
        guard scope.current(store), !store.preview, entry != nil || scope.writable(store) else { return }
        Task {
            var input = scope.input
            if let entry { input["file"] = entry.id; input["stamp"] = entry.stamp }
            do {
                let result: LocalPath = try await Core.call(.localFolder, input)
                guard scope.current(store) else { return }
                let url = URL(fileURLWithPath: result.path)
                if preview { previewURL = url }
                else if entry != nil { NSWorkspace.shared.activateFileViewerSelecting([url]) }
                else if !NSWorkspace.shared.open(url) { throw WorkbenchError("无法打开资源文件夹。") }
            } catch { store.failure = Message(text: error.localizedDescription) }
        }
    }

    private func pick() {
        let picker = NSOpenPanel()
        picker.title = "导入" + pane.rawValue
        picker.allowedContentTypes = accepts
        picker.allowsMultipleSelection = true
        if picker.runModal() == .OK { _ = importFiles(picker.urls) }
    }

    private func revealSelected(_ data: LocalInventory) {
        guard scope.current(store), !store.preview else { return }
        let files = data.items.filter { selection.contains($0.id) }.map { ["file": $0.id, "stamp": $0.stamp] }
        Task {
            var input = scope.input
            input["files"] = files
            do {
                let result: LocalSelection = try await Core.call(.localFolder, input)
                guard scope.current(store) else { return }
                NSWorkspace.shared.activateFileViewerSelecting(result.paths.map { URL(fileURLWithPath: $0) })
            } catch { store.failure = Message(text: error.localizedDescription) }
        }
    }

    private func checkmark(_ entry: LocalInventory.Entry) -> some View {
        let checked = selection.contains(entry.id)
        return Button {
            if checked { selection.remove(entry.id) } else { selection.insert(entry.id) }
        } label: {
            Image(systemName: checked ? "checkmark.square.fill" : "square")
                .font(.system(size: 15)).opacity(checked ? 1 : 0.6)
        }.buttonStyle(Feedback()).accessibilityLabel((checked ? "取消选择 " : "选择 ") + entry.id)
    }

    private func importFiles(_ urls: [URL]) -> Bool {
        guard scope.writable(store), !urls.isEmpty, urls.allSatisfy(\.isFileURL) else { return false }
        let selection = scope
        store.perform("导入" + pane.rawValue) { update in
            var count = 0
            defer { if count > 0 { store.resourcesChanged() } }
            for (index, url) in urls.enumerated() {
                try Task.checkCancellation()
                do {
                    var input = selection.input
                    input["source"] = url.path
                    let _: PublishedFile = try await Core.call(.localImport, input) { title, fraction in
                        update(title, (Double(index) + fraction) / Double(urls.count))
                    }
                    count += 1
                } catch is CancellationError { throw CancellationError() }
                catch {
                    let prefix = count > 0 ? "前 \(count) 项已导入。\n" : ""
                    throw WorkbenchError(prefix + url.lastPathComponent + " · " + error.localizedDescription)
                }
            }
            return "已导入 \(count) 个文件到 " + selection.id
        }
        return true
    }

    private var toolbar: some View {
        let visible = inventory.map {filtered($0.items)} ?? []
        let all = !visible.isEmpty && visible.allSatisfy {selection.contains($0.id)}
        return VStack(spacing:10) {
            LocalSearch(query:$query,prompt:"搜索" + pane.rawValue) {selection.removeAll(); reload += 1}
            HStack(spacing:8) {
                Action(title:"打开文件夹",symbol:"folder",prominent:true){open()}
                Action(title:pane == .screenshots ? "导入图片":"从文件安装",symbol:"tray.and.arrow.down"){pick()}
                if pane == .packs || pane == .shaders {
                    Action(title:"下载新资源",symbol:"arrow.down.to.line"){
                        store.nav.push(.download(pane == .packs ? .pack:.shader))
                    }
                }
                Action(title:all ? "取消全选":"全选",symbol:"checkmark"){
                    selection = all ? []:Set(visible.map(\.id))
                }.disabled(visible.isEmpty)
                Spacer(minLength:0)
            }.disabled(!scope.writable(store))
        }.padding(.vertical,10).padding(.horizontal,12).frosted(radius:12)
    }

    @ViewBuilder private func list(_ data:LocalInventory) -> some View {
        let visible = filtered(data.items)
        HStack(spacing:4) {
            ResourceFilter(title:"全部",symbol:"list.bullet",selected:filter == 0){filter = 0}
            if pane != .screenshots {
                ResourceFilter(title:"文件",symbol:"doc",selected:filter == 1){filter = 1}
                ResourceFilter(title:"文件夹",symbol:"folder",selected:filter == 2){filter = 2}
            }
            Spacer(minLength:2)
            Text("\(visible.count) 项").font(.system(size:12)).opacity(0.78)
            Button {
                sorting.toggle()
            } label:{
                HStack(spacing:5) {
                    LauncherGlyph(symbol:"arrow.up.arrow.down",size:15)
                    Text(sortTitles[order]).font(.system(size:13))
                    Image(systemName:"chevron.down").font(.system(size:10))
                }.padding(.horizontal,8).frame(height:30)
            }.buttonStyle(Feedback()).help("排序")
                .popover(isPresented:$sorting,arrowEdge:.bottom) {
                    VStack(alignment:.leading,spacing:2) {
                        ForEach(sortTitles.indices,id:\.self) {index in
                            ResourceFilter(title:sortTitles[index],symbol:order == index ? "checkmark":"arrow.up.arrow.down",
                                           selected:order == index){order = index; sorting = false}
                        }
                    }.padding(7)
                }
        }
        .onChange(of: query) { _ in selection.removeAll() }
        .onChange(of: filter) { _ in selection.removeAll() }
        if !selection.isEmpty {
            HStack {
                Text("已选择 \(selection.count) 项").fontWeight(.medium)
                Spacer()
                Action(title: "在访达显示", symbol: "folder") { revealSelected(data) }
                IconAction(symbol: "xmark", help: "取消选择") { selection.removeAll() }
            }.padding(8).frosted()
        }
        if visible.isEmpty {
            VStack(alignment:.leading,spacing:8) {
                Text(data.items.isEmpty ? "还没有" + pane.rawValue:"没有符合条件的项目").font(.system(size:15,weight:.semibold))
                Text(data.items.isEmpty ? hint:"请更换关键词或筛选条件。").font(.system(size:13)).opacity(0.78)
            }.padding(10)
        } else if pane == .screenshots {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 182), spacing: 12)], spacing: 12) {
                ForEach(visible) { entry in
                    VStack(alignment: .leading, spacing: 3) {
                        Button { open(entry, preview: true) } label: {
                            ScreenshotThumbnail(path: data.folder + "/" + entry.id)
                                .aspectRatio(16/9, contentMode: .fit).clipShape(RoundedRectangle(cornerRadius: 8))
                        }.buttonStyle(Feedback()).accessibilityLabel("预览 " + entry.id)
                        HStack(spacing: 4) {
                            checkmark(entry)
                            Text(entry.id).lineLimit(1).truncationMode(.middle).font(.caption).help(entry.id)
                            Spacer(minLength: 1)
                            IconAction(symbol: "folder", help: "在访达显示", size: 26) { open(entry) }
                        }
                    }.padding(8).frosted(radius: 11)
                }
            }
        } else {
            LazyVStack(spacing: 2) {
                ForEach(visible) { entry in
                    InstanceFileRow(selected: selection.contains(entry.id)) {
                        checkmark(entry)
                        if let icon = entry.icon, let image = NSImage(data: icon) {
                            Image(nsImage: image).resizable().interpolation(.none).scaledToFit().frame(width: 32, height: 32)
                        } else {
                            Image(systemName: entry.directory ? "folder" : pane.icon)
                                .font(.system(size: 22)).frame(width: 32, height: 32)
                        }
                        VStack(alignment: .leading, spacing: 4) {
                            Text(entry.id).fontWeight(.medium).lineLimit(1).truncationMode(.middle).help(entry.id)
                            Text(entry.detail + " · " + entry.date).font(.caption).lineLimit(2).opacity(0.74)
                        }.frame(maxWidth: .infinity, alignment: .leading)
                        IconAction(symbol: "folder", help: "在访达显示") { open(entry) }
                    }
                }
            }.padding(.horizontal,4)
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            toolbar
            if let inventory {
                VStack(alignment:.leading,spacing:8) {list(inventory)}
                    .padding(.horizontal,12).padding(.vertical,10).frosted()
            }
            else if let errorText {
                EmptyViewHint(symbol: "exclamationmark.triangle", title: "读取失败", note: errorText)
            } else { ProgressView().controlSize(.small).frame(maxWidth: .infinity) }
        }
        .quickLookPreview($previewURL)
        .overlay(RoundedRectangle(cornerRadius: 14).stroke(dragging ? Color.accentColor : .clear, lineWidth: 2).allowsHitTesting(false))
        .dropDestination(for: URL.self) { urls, _ in importFiles(urls) } isTargeted: { dragging = $0 }
        .task(id: reload) {
            errorText = nil
            inventory = nil
            if store.preview { inventory = LocalInventory(folder: "", items: []); return }
            do {
                let result: LocalInventory = try await Core.call(.localResources, scope.input)
                if !Task.isCancelled && scope.current(store) { inventory = result }
            } catch {
                if !Task.isCancelled && scope.current(store) { errorText = error.localizedDescription }
            }
        }
    }
}

private struct ScreenshotThumbnail: View {
    let path: String
    @State private var image: CGImage?
    var body: some View {
        Color.primary.opacity(0.06).overlay {
            if let image { Image(decorative: image, scale: 1).resizable().scaledToFill() }
            else { Image(systemName: "photo").font(.title2) }
        }.clipped().task(id: path) {
            let decoded = await Task.detached(priority: .utility) { Self.thumbnail(path) }.value
            if !Task.isCancelled { image = decoded }
        }
    }

    private nonisolated static func thumbnail(_ path: String) -> CGImage? {
        // Refuse symlinks at open time, even if the path changed since the scan.
        let fd = Darwin.open(path, O_RDONLY | O_NOFOLLOW_ANY | O_NONBLOCK | O_CLOEXEC)
        guard fd >= 0 else { return nil }
        let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        defer { try? file.close() }
        var info = stat()
        let limit = 64 * 1024 * 1024
        guard fstat(fd, &info) == 0, (info.st_mode & S_IFMT) == S_IFREG, info.st_size > 0, info.st_size <= limit,
              let data = try? file.read(upToCount: Int(info.st_size)),
              let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true,
                                       kCGImageSourceCreateThumbnailWithTransform: true,
                                       kCGImageSourceThumbnailMaxPixelSize: 560]
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
    }
}
