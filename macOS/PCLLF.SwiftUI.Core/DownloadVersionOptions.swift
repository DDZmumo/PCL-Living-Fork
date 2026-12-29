// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

enum VersionChannel:String,CaseIterable {
    case release = "正式版", preview = "预览版", ancient = "远古版", april = "愚人节版"
}

extension GameRelease {
    var channel:VersionChannel {
        if type == "release" {return .release}
        if type == "special" || (type == "snapshot" && published == nil && date.hasSuffix("-04-01")) {return .april}
        return type == "snapshot" ? .preview:.ancient
    }
    var displayID:String {id == "20w14infinite" ? "20w14∞":id}
    var icon:String {
        switch channel {
        case .release:return "Grass"
        case .preview:return "CommandBlock"
        case .april:return "GoldBlock"
        case .ancient:return "CobbleStone"
        }
    }
    func description(pinned:Bool = false) -> String {
        if !pinned,let lore,!lore.isEmpty {return lore}
        let when = ReleaseClock.display(published) ?? date.replacingOccurrences(of:"-",with:"/")
        if !pinned {return when}
        return NativeText.format("最新{0}",NativeText.localized(channel.rawValue)) + (when.isEmpty ? "":NativeText.localized("，发布于 ")+when)
    }
    static func pinned(_ versions:[Self])->[Self] {
        let release = versions.first{$0.channel == .release}
        let preview = versions.first{$0.channel == .preview}
        let a = release?.published ?? release?.date ?? ""
        let b = preview?.published ?? preview?.date ?? ""
        return [release, b > a || release == nil ? preview:nil].compactMap{$0}
    }
    var wiki:URL? {
        guard let wikiSlug, !wikiSlug.isEmpty, wikiSlug != ".", wikiSlug != "..",
              !wikiSlug.contains("/"), !wikiSlug.contains("\\") else {return nil}
        return URL(string:"https://zh.minecraft.wiki/w/")!.appendingPathComponent(wikiSlug)
    }
}

enum ReleaseClock {
    private static let input:ISO8601DateFormatter = {
        let parser = ISO8601DateFormatter()
        parser.formatOptions = [.withInternetDateTime,.withFractionalSeconds]
        return parser
    }()
    private static let output:DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier:"en_US_POSIX")
        formatter.dateFormat = "yyyy/MM/dd HH:mm"
        return formatter
    }()
    static func display(_ value:String?)->String? {
        guard let value,let stamp = input.date(from:value) else {return nil}
        return output.string(from:stamp)
    }
}

extension WorkbenchStore {
    func saveVersion(_ game:GameRelease,server:Bool) {
        guard !preview,!exclusiveBusy else {return}
        let dialog = NSSavePanel()
        dialog.title = NativeText.localized(server ? "下载服务端":"另存为")
        dialog.nameFieldStringValue = game.id + (server ? "-server.jar":".jar")
        dialog.canCreateDirectories = true
        guard dialog.runModal() == .OK,let url = dialog.url else {return}
        guard url.pathExtension.lowercased() == "jar", !FileManager.default.fileExists(atPath:url.path) else {
            failure = Message(text:"请选用尚未存在的 .jar 文件名，原文件不会被覆盖。")
            return
        }
        let input:Parameters = ["root":url.deletingLastPathComponent().resolvingSymlinksInPath().path,
                                "id":game.id,"name":url.lastPathComponent,"server":server]
        perform("下载 "+game.id+(server ? " 服务端":" 客户端"),kind:.transfer,key:"save:"+url.path) {update in
            let file:PublishedFile = try await Core.call(.saveVersion,input,report:update)
            return "已保存 "+file.id
        }
    }
}

struct DownloadVersionActions:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:GameRelease
    var body:some View {
        Button("另存为"){store.saveVersion(item,server:false)}.disabled(store.exclusiveBusy || store.preview)
        Button("更新日志"){
            if let wiki = item.wiki {NSWorkspace.shared.open(wiki)}
        }.disabled(store.preview || item.wiki == nil)
        Button("下载服务端"){store.saveVersion(item,server:true)}.disabled(store.exclusiveBusy || store.preview)
    }
}

struct VersionOptions {
    var loader = Loader.vanilla
    var version = ""
    var api:ApiVersion?
    var optiFine:OptiFineChoice?
    var bridge:OptiFabricChoice?
    var paired:Bool {loader != .fabric || (optiFine != nil) == (bridge != nil)}
    var apiIsManual = false
    var name:String
    var nameEdited = false
    let game:String
    init(game:String) {self.game = game;name = game}
    mutating func change(_ loader:Loader,_ version:String) {
        if self.loader != loader || self.version != version {optiFine = nil;bridge = nil}
        self.loader = loader
        self.version = version
        if loader != .fabric {api = nil;apiIsManual = false}
        guard !nameEdited else {return}
        let tag = version.components(separatedBy:"+")[0]
        switch loader {
        case .vanilla:name = game
        case .fabric:name = game+"-Fabric "+tag
        case .liteLoader:name = game+"-LiteLoader"
        case .forge:name = game+"-Forge_"+version
        case .neoforge:name = game+"-NeoForge_"+tag
        }
    }
    mutating func chooseOptiFine(_ value:OptiFineChoice?) {
        optiFine = value
        guard !nameEdited else {return}
        change(loader,version)
        if let value {name += "-OptiFine_"+value.version}
    }
    mutating func chooseAPI(_ version:ApiVersion?,automatically:Bool = false) {
        guard loader == .fabric && !(apiIsManual && automatically) else {return}
        api = version
        if !automatically {apiIsManual = true}
    }
}

struct ApiVersion:Decodable,Identifiable {
    let id,version,channel,published:String
    var title:String {version.components(separatedBy:"+")[0]}
    var info:String {
        let label = channel == "release" ? "正式版":channel == "beta" ? "测试版":"开发版"
        return label + (ReleaseClock.display(published).map{"，发布于 "+$0} ?? "")
    }
}
private struct ApiOptions:Decodable {let versions:[ApiVersion]}

struct FabricApiCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Binding var choice:VersionOptions
    @Binding var loading:Bool
    @State private var options:[ApiVersion]?
    @State private var error:String?
    @State private var expanded = false
    @State private var revision = 0
    private var status:String {
        if let selected = choice.api {return selected.title}
        if error != nil {return "加载失败"}
        if options == nil {return "获取中……"}
        return options?.isEmpty == true ? "无":"可以添加"
    }
    var body:some View {
        DownloadGroup(title:"Fabric API",expanded:$expanded,badge:status,locked:options?.isEmpty == true,
                      clear:choice.api == nil ? nil:{choice.chooseAPI(nil);expanded = false}) {
            if let options {
                ScrollView {
                    LazyVStack(spacing:0) {
                        ForEach(options) {option in
                            DownloadBand(select:{choice.chooseAPI(option);expanded = false}) {
                                BlockIcon(asset:"Fabric",size:32)
                                DownloadCaption(title:option.title,info:option.info)
                                if choice.api?.id == option.id {Image(systemName:"checkmark")}
                            }
                        }
                    }
                }.frame(height:min(440,CGFloat(options.count*52)))
            } else {
                DownloadStatus(message:"正在获取 Fabric API…",error:error){revision += 1}
            }
        }.disabled(options?.isEmpty == true && choice.api == nil).opacity(options?.isEmpty == true && choice.api == nil ? 0.55:1)
        .task(id:revision) {
            guard !store.preview else {return}
            loading = true
            error = nil
            do {
                let results:ApiOptions = try await Core.call(.loaders,["id":choice.game,"loader":"fabric-api"])
                guard !Task.isCancelled else {return}
                options = results.versions
                choice.chooseAPI(results.versions.first,automatically:true)
                if results.versions.isEmpty {expanded = false}
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
            loading = false
        }
    }
}
