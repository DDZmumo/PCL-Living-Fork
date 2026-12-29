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
        var added:Int64?
        var modified:Int64?
        var locked:Bool?
    }
    let folder: String
    let items: [Entry]
}

struct LocalPath: Decodable { let path: String }
struct LocalSelection: Decodable { let paths: [String] }

struct ResourceFolderLevel:Hashable {
    let name:String
    let device:UInt32
    let inode:UInt64
    init?(_ file:LocalInventory.Entry) {
        let stamp = file.stamp.split(separator:"/")
        guard file.directory,!file.id.isEmpty,!file.id.contains("/"),!file.id.hasPrefix("."),
              stamp.count >= 2,let device = UInt32(stamp[0]),let inode = UInt64(stamp[1]) else {return nil}
        name = file.id
        self.device = device
        self.inode = inode
    }
    var input:Parameters {["file":name,"device":device,"inode":inode]}
}

struct LocalScope: Hashable {
    let root, volume, id: String
    let revision: Int
    let pane: InstancePane
    var shared = false
    var folders:[ResourceFolderLevel] = []

    @MainActor func current(_ store: WorkbenchStore) -> Bool {
        root == store.root.path && volume == (store.settings.gameVolume ?? "") &&
        revision == store.revision && shared == store.isShared(id) && store.scan.instances.contains { $0.id == id }
    }
    @MainActor func writable(_ store: WorkbenchStore) -> Bool {
        current(store) && !store.locked && !store.scanning && !store.preview
    }
    var input: Parameters {
        var result: Parameters = ["root": root, "gameVolume": volume, "id": id, "shared": shared]
        switch pane {
        case .mods: result["kind"] = "mods"
        case .worlds: result["kind"] = "worlds"
        case .packs: result["kind"] = "packs"
        case .shaders: result["kind"] = "shaders"
        case .screenshots: result["kind"] = "screenshots"
        case .schematics: result["kind"] = "schematics"
        default: break
        }
        if !folders.isEmpty {result["folders"] = folders.map(\.input)}
        return result
    }
}

struct LocalContent: View {
    @EnvironmentObject private var store: WorkbenchStore
    let item: Instance
    let pane: InstancePane

    var body: some View {
        let scope = LocalScope(root: store.root.path, volume: store.settings.gameVolume ?? "",
                               id: item.id, revision: store.revision, pane: pane, shared: store.isShared(item.id))
        Group {
            if pane == .keys { LocalKeys(scope: scope) }
            else { LocalFolderContent(base:scope,item:item) }
        }.id(store.key(item.id)+pane.rawValue+(scope.shared ? "/shared":""))
    }
}

private struct LocalFolderContent:View {
    let base:LocalScope
    let item:Instance
    @State private var folders:[ResourceFolderLevel] = []
    private var scope:LocalScope {
        var current = base
        current.folders = folders
        return current
    }
    var body:some View {
        ManagedResources(scope:scope,item:item,navigateFolder:{folders = $0}).id(folders)
    }
}

struct LocalSearch: View {
    @Environment(\.workbench) private var style
    @Binding var query: String
    let prompt: String
    var updates:(()->Void)?
    var checking = false
    let refresh: () -> Void
    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "magnifyingglass").opacity(0.65)
            TextField(NativeText.localized(prompt), text: $query).textFieldStyle(.plain)
            if !query.isEmpty {
                IconAction(symbol: "xmark.circle.fill", help: "清空搜索", size: 24) { query = "" }
            }
            if let updates {
                IconAction(symbol:checking ? "xmark":"arrow.triangle.2.circlepath",
                           help:checking ? "取消检查":"检查更新",size:26,action:updates)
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
    var verbatim = false
    let choose:()->Void
    var body:some View {
        Button(action:choose) {
            HStack(spacing:6) {
                LauncherGlyph(symbol:symbol,size:14)
                Text(verbatim ? title:NativeText.message(title)).font(.system(size:13)).lineLimit(1)
            }.padding(.horizontal,9).frame(minHeight:30)
                .background(style.ink.opacity(selected ? 0.14:hover ? 0.08:0),in:RoundedRectangle(cornerRadius:8))
                .contentShape(Rectangle())
        }.buttonStyle(Feedback()).onHover {hover = $0}.animation(style.fade,value:hover)
            .accessibilityAddTraits(selected ? .isSelected:[])
    }
}
struct ScreenshotThumbnail: View {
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
