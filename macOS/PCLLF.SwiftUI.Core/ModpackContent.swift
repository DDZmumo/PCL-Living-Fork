// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct ModpackPreview: Decodable {
    struct Component:Decodable,Identifiable {
        let uid:String
        let version:String?
        let enabled:Bool
        var id:String {uid}
    }
    let digest, title, version, minecraft, loader, format: String
    let notices:[String]
    let components:[Component]?
    let optiFine:String?
    let requiresInstaller,requiresLegacy: Bool
    let required, overrides: Int
    let optional: [String]
}

extension WorkbenchStore {
    func installModpack(_ archive: URL, preview pack: ModpackPreview, name: String, optional: Set<String>,
                        acceptInstaller: Bool, lease: PackLease?, curseLease:CurseLease?) -> Bool {
        guard !preview, !scanning, rootError == nil, !exclusiveBusy, !(pack.requiresInstaller || pack.requiresLegacy) || acceptInstaller else { return false }
        var input: Parameters = [
            "useCurseForge":pack.format == "CurseForge",
            "action":"install", "root":root.path, "gameVolume":settings.gameVolume ?? "",
            "archive":archive.path, "digest":pack.digest, "name":name, "optional":optional.sorted(),
            "java":settings.defaultJava, "acceptInstaller":pack.requiresInstaller && acceptInstaller,
            "acceptLegacy":pack.requiresLegacy && acceptInstaller
        ]
        settings.attachJava(to:&input)
        input["project"] = lease?.project ?? curseLease?.project
        input["revision"] = lease?.revision ?? curseLease?.revision
        return perform("导入整合包 " + pack.title,kind:.transfer,key:"instance:"+name.lowercased()) { [self] update in
            defer { withExtendedLifetime((lease,curseLease)) {} }
            let result: PublishedFile = try await Core.call(.modpack, input, report:update)
            settings.overrides[key(result.id)] = nil
            let select = settings.autoSelect != false || current == nil
            if select { refresh(select:result.id) } else { refresh() }
            return select ? "整合包已安装，已选中 " + result.id : "整合包已安装到 " + result.id
        } != nil
    }
}

struct ModpackContent: View {
    @EnvironmentObject private var store: WorkbenchStore
    @Environment(\.workbench) private var style
    var project:Project?
    var packFilter = PackFilter()
    var curseLease:CurseLease?
    var closeCurse:(()->Void)?
    @State private var archive: URL?
    @State private var lease: PackLease?
    @State private var request = UUID()
    @State private var details: ModpackPreview?
    @State private var optional = Set<String>()
    @State private var name = ""
    @State private var accepted = false
    @State private var acceptInstaller = false
    @State private var error: String?
    @State private var hovering = false

    private var locked: Bool { store.preview || store.exclusiveBusy }
    private var trimmed: String { name.trimmingCharacters(in:.whitespacesAndNewlines) }
    private var invalidName: String? {
        if trimmed.isEmpty { return "请填写实例名称。" }
        if trimmed.hasPrefix(".") || trimmed.hasSuffix(".") || trimmed.utf8.count > 200 || trimmed.utf16.count > 120 ||
            trimmed.rangeOfCharacter(from:.controlCharacters.union(.init(charactersIn:"/\\:"))) != nil {
            return "请缩短名称，去掉首尾的点、路径分隔符和冒号。"
        }
        return store.scan.instances.contains { $0.id == trimmed } ? "已有同名实例，请更换名称。" : nil
    }

    var body: some View {
        Group {
            if curseLease != nil {preview}
            else if let project {
                if archive != nil {preview}
                else {ModpackOnline(selected:project,filter:packFilter){select($0.file,keeping:$0)}}
            } else if archive != nil {
                StackPage {preview}
            } else {
                ProjectBrowser(kind:.modpack,chooseArchive:choose)
                    .overlay {
                        if hovering {
                            Label("松开以识别并导入 .mrpack 或 .zip",systemImage:"shippingbox")
                                .font(.title3).frame(maxWidth:.infinity,maxHeight:.infinity)
                                .frosted(radius:14).padding(24).allowsHitTesting(false)
                        }
                    }
                    .animation(style.fade,value:hovering)
            }
        }
        .dropDestination(for:URL.self) {items,_ in
            guard curseLease == nil,!locked,items.count == 1,let file = items.first,file.isFileURL,["mrpack","zip"].contains(file.pathExtension.lowercased()) else {return false}
            select(file)
            return true
        } isTargeted:{hovering = $0 && !locked}
        .onAppear {if let curseLease,archive==nil {select(curseLease.file)}}
        .task(id:request) {
            guard let archive,!store.preview else {return}
            let hold = lease
            defer {withExtendedLifetime(hold) {}}
            do {
                let pack:ModpackPreview = try await Core.call(.modpack,
                    ["action":"preview","archive":archive.path,"useCurseForge":archive.pathExtension.lowercased()=="zip"])
                guard !Task.isCancelled else { return }
                name = pack.title
                details = pack
            } catch {
                guard !Task.isCancelled else { return }
                self.error = error.localizedDescription
            }
        }
    }

    @ViewBuilder private var preview:some View {
        Surface(title:"导入整合包") {
            HStack(spacing:14) {
                Image(systemName:"shippingbox").font(.system(size:25, weight:.light))
                VStack(alignment:.leading, spacing:5) {
                    Text(curseLease?.title ?? lease?.title ?? archive?.lastPathComponent ?? NativeText.localized("整合包"))
                        .font(.system(size:15, weight:.medium)).lineLimit(1).truncationMode(.middle)
                    Text(details?.format ?? NativeText.localized("自动识别整合包格式"))
                        .font(.system(size:12)).opacity(0.76)
                }
                Spacer(minLength:0)
                if archive != nil {
                    IconAction(symbol:"xmark", help:project == nil ? "返回在线搜索":"返回版本列表") { clear();closeCurse?() }
                }
                if curseLease == nil { Action(title:"重新选择",symbol:"folder",run:choose).disabled(locked) }
            }.padding(.vertical,6)
            if let error {
                Divider()
                Label(error,systemImage:"exclamationmark.circle")
                    .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
            } else if archive != nil && details == nil {
                HStack(spacing:10) {
                    ProgressView().controlSize(.small)
                    Text("正在检查整合包…")
                }
            }
        }
        if let details, let archive {settings(details,archive:archive)}
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.title = NativeText.localized("选择整合包")
        panel.message = NativeText.localized("支持 Modrinth、CurseForge、MultiMC、Prism、HMCL 和 MCBBS。")
        panel.resolvesAliases = false
        if let type = UTType(filenameExtension:"mrpack") { panel.allowedContentTypes = [type,.zip] }
        guard panel.runModal() == .OK, let url = panel.url, !locked else { return }
        select(url)
    }

    private func clear() {
        details = nil
        error = nil
        accepted = false
        acceptInstaller = false
        optional.removeAll()
        archive = nil
        if let project,let lease,store.downloadHistory.pendingPacks[project.id] === lease {
            store.downloadHistory.pendingPacks[project.id] = nil
        }
        lease = nil
        request = UUID()
    }

    private func select(_ file: URL, keeping download: PackLease? = nil) {
        clear()
        lease = download
        archive = file.standardizedFileURL
        request = UUID()
    }

    @ViewBuilder private func settings(_ pack: ModpackPreview, archive: URL) -> some View {
        LegacyVersionNotice(game:pack.minecraft)
        Surface(title:"安装选项") {
            HStack(spacing:12) {
                BlockIcon(asset:pack.loader == "原版" ? "Grass" : pack.loader.hasPrefix("NeoForge") ? "NeoForge" :
                          pack.requiresInstaller ? "Anvil" : "Fabric", size:40)
                VStack(alignment:.leading, spacing:5) {
                    Text(pack.title + "  ·  " + pack.version).font(.system(size:15,weight:.semibold)).lineLimit(2)
                    Text("Minecraft \(pack.minecraft)  ·  \(pack.loader)").font(.system(size:13)).opacity(0.8)
                }
            }
            if let components = pack.components {
                ForEach(components) {component in
                    HStack {
                        Image(systemName:component.enabled ? "checkmark.circle":"minus.circle")
                        Text(component.uid).lineLimit(1)
                        Spacer()
                        Text(component.enabled ? (component.version ?? NativeText.localized("自动选择")):NativeText.localized("已停用"))
                    }.font(.callout).opacity(component.enabled ? 1:0.65)
                }
            }
            if let opti = pack.optiFine {Text(opti).font(.callout)}
            ForEach(pack.notices,id:\.self) {notice in
                Label(notice,systemImage:"info.circle").font(.callout).fixedSize(horizontal:false,vertical:true)
            }
            Divider()
            Setting(title:"实例名称",note:"\(pack.required) 个必需文件，\(pack.overrides) 个内置文件") {
                TextField("实例名称",text:$name).textFieldStyle(.plain).padding(.horizontal,10)
                    .frame(maxWidth:210,minHeight:34).background(style.selection,in:RoundedRectangle(cornerRadius:8))
            }
            if let error = store.rootError ?? invalidName {
                Label(error,systemImage:"exclamationmark.circle").font(.callout).fixedSize(horizontal:false,vertical:true)
            } else {
                Text((store.folder(trimmed).path as NSString).abbreviatingWithTildeInPath)
                    .font(.system(size:12)).opacity(0.76).textSelection(.enabled).lineLimit(2).truncationMode(.middle)
            }
        }.disabled(locked)
        if !pack.optional.isEmpty {
            Surface(title:"可选文件") {
                HStack {
                    Text("已选择 \(optional.count) / \(pack.optional.count)")
                    Spacer()
                    Action(title:optional.count == pack.optional.count ? "全部取消" : "全选") {
                        optional = optional.count == pack.optional.count ? [] : Set(pack.optional)
                    }
                }
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:9) {
                        ForEach(pack.optional, id:\.self) { path in
                            Toggle(path, isOn:Binding(get:{optional.contains(path)},set:{ selected in
                                if selected {optional.insert(path)} else {optional.remove(path)}
                            })).toggleStyle(WorkbenchCheckBox()).lineLimit(1).truncationMode(.middle).help(path)
                        }
                    }
                }.frame(height:min(160,CGFloat(pack.optional.count) * 28))
            }.disabled(locked)
        }
        Surface(title:"") {
            Text("模组会在游戏中运行第三方代码。请确认整合包来自可信来源。")
                .font(.callout).fixedSize(horizontal:false,vertical:true)
            if pack.requiresInstaller || pack.requiresLegacy {
                Toggle(pack.requiresLegacy ? LegacyVersion.consent:"允许运行所选组件的官方客户端安装器", isOn:$acceptInstaller)
                    .toggleStyle(WorkbenchCheckBox()).disabled(locked)
            }
            HStack(spacing:4) {
                Toggle("我信任此文件并同意", isOn:$accepted).toggleStyle(WorkbenchCheckBox())
                Link("Minecraft 最终用户许可协议", destination:URL(string:"https://www.minecraft.net/zh-hans/eula")!)
                    .underline()
            }.disabled(locked)
            HStack {
                Text(store.settings.autoSelect == false && store.current != nil ? "保留当前启动实例" : "完成后自动选中新实例")
                    .font(.system(size:12)).opacity(0.72)
                Spacer()
                Action(title:"开始安装",symbol:"arrow.down.to.line",prominent:true) {
                    guard store.installModpack(archive,preview:pack,name:trimmed,optional:optional,acceptInstaller:acceptInstaller,lease:lease,curseLease:curseLease) else {return}
                    if lease != nil || curseLease != nil {clear();closeCurse?()}
                    accepted = false
                    acceptInstaller = false
                }.disabled(locked || store.scanning || !accepted || ((pack.requiresInstaller || pack.requiresLegacy) && !acceptInstaller)
                           || store.rootError != nil || invalidName != nil || store.isDownloading("instance:"+trimmed.lowercased()))
            }
        }
    }
}
