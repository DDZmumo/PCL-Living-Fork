// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import ImageIO
import Darwin
import UniformTypeIdentifiers

enum CustomInstanceIcon {
    static func location(_ token:String,in storage:ProfileStorage)->URL? {
        guard token.hasPrefix("local-icon-"),let id = UUID(uuidString:String(token.dropFirst("local-icon-".count))) else {return nil}
        return storage.directory.appendingPathComponent("InstanceIcons",isDirectory:true).appendingPathComponent(id.uuidString+".png")
    }

    private static func thumbnail(_ path:URL,limit:Int)->CGImage? {
        let fd = open(LaunchCommand.absolutePath(path),O_RDONLY | O_CLOEXEC | O_NOFOLLOW_ANY | O_NONBLOCK)
        guard fd >= 0 else {return nil}
        let file = FileHandle(fileDescriptor:fd,closeOnDealloc:true)
        defer {try? file.close()}
        var info = stat()
        guard fstat(fd,&info) == 0,info.st_mode & S_IFMT == S_IFREG,info.st_size > 0,info.st_size <= limit,
              let data = try? file.read(upToCount:Int(info.st_size)),data.count == info.st_size else {return nil}
        return thumbnail(data,maximum:256)
    }
    static func thumbnail(_ data:Data,maximum:Int)->CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData,nil),
              let type = CGImageSourceGetType(source) as String?,
              [UTType.png,.jpeg,.heic,.gif,.webP].contains(where:{$0.identifier == type}),
              let properties = CGImageSourceCopyPropertiesAtIndex(source,0,nil) as? [CFString:Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int,
              (1...16384).contains(width),(1...16384).contains(height),width*height <= 100_000_000 else {return nil}
        let settings:[CFString:Any] = [kCGImageSourceCreateThumbnailFromImageAlways:true,
            kCGImageSourceCreateThumbnailWithTransform:true,kCGImageSourceThumbnailMaxPixelSize:maximum]
        return CGImageSourceCreateThumbnailAtIndex(source,0,settings as CFDictionary)
    }

    static func save(_ file:URL,in storage:ProfileStorage) throws -> String {
        let bytes = NSMutableData()
        guard let image = thumbnail(file,limit:16 << 20),
              let destination = CGImageDestinationCreateWithData(bytes,UTType.png.identifier as CFString,1,nil) else {
            throw WorkbenchError("请选择不超过 16 MiB 的有效 PNG、JPEG、GIF、HEIC 或 WebP 图片。")
        }
        // Encode decoded pixels only. Retain no EXIF location, source filename
        // or external image reference in preferences or the game directory.
        CGImageDestinationAddImage(destination,image,nil)
        guard CGImageDestinationFinalize(destination),bytes.length <= 1 << 20 else {throw WorkbenchError("图标编码失败。")}
        let key = "local-icon-"+UUID().uuidString
        guard let url = location(key,in:storage) else {throw WorkbenchError("无法创建图标。")}
        try FileManager.default.createDirectory(at:url.deletingLastPathComponent(),withIntermediateDirectories:true,
                                                attributes:[.posixPermissions:0o700])
        try ExclusiveFile(url).publish(bytes as Data)
        return key
    }

    static func read(_ key:String,in storage:ProfileStorage)->CGImage? {
        guard let url = location(key,in:storage) else {return nil}
        return thumbnail(url,limit:1 << 20)
    }
}

struct InstanceIcon:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance?
    let size:CGFloat
    @State private var image:CGImage?
    @State private var identity:String?
    var body:some View {
        let key = item.flatMap{store.settings.overrides[store.key($0.id)]?.icon}
        Group {
            if let image,key == identity {
                Image(decorative:image,scale:1).resizable().scaledToFit().frame(width:size,height:size)
                    .clipShape(RoundedRectangle(cornerRadius:size/7)).accessibilityHidden(true)
            } else {BlockIcon(asset:item.map(store.instanceIcon) ?? "Grass",size:size)}
        }.task(id:key) {
            image = nil
            identity = key
            let storage = store.storage
            guard let key,CustomInstanceIcon.location(key,in:storage) != nil else {return}
            let current = await Task.detached(priority:.utility){CustomInstanceIcon.read(key,in:storage)}.value
            if !Task.isCancelled {image = current}
        }
    }
}

struct InstanceIconPicker:View {
    @EnvironmentObject private var store:WorkbenchStore
    let scope:InstanceRevision
    @Binding var value:String

    private func importIcon() {
        guard scope.canWrite(store) else {return}
        let panel = NSOpenPanel()
        panel.title = NativeText.localized("选择实例图标")
        panel.allowedContentTypes = [.png,.jpeg,.gif,.heic,.webP]
        panel.message = NativeText.localized("将图标缩略图保存到本机，不保留原图的文件位置。")
        guard panel.runModal() == .OK,let url = panel.url,scope.canWrite(store) else {return}
        let storage = store.storage
        store.perform("设置实例图标") {_ in
            let key = try await Task.detached(priority:.userInitiated){try CustomInstanceIcon.save(url,in:storage)}.value
            guard scope.current(in:store) else {throw WorkbenchError("此实例已变更，请重新选择。")}
            let path = store.key(scope.id)
            var updated = store.settings.overrides[path] ?? InstanceSettings()
            updated.icon = key
            store.settings.overrides[path] = updated
            return "已更新实例图标"
        }
    }
    var body:some View {
        let custom = CustomInstanceIcon.location(value,in:store.storage) != nil
        HStack(spacing:6) {
            GlassChoice(title:"图标",selection:Binding(get:{custom ? "custom":value},set:{
                if $0 == "custom" {importIcon()} else {value = $0}
            }),values:[""]+InstanceArtwork.choices.map(\.0)+["custom"]) {entry in
                if entry == "custom" {return custom ? "自定义图片":"自定义图片…"}
                return InstanceArtwork.choices.first(where:{$0.0 == entry})?.1 ?? "自动"
            }
            if custom {IconAction(symbol:"photo",help:"更换图片",action:importIcon)}
        }
    }
}
