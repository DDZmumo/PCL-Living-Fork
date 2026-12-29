// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct DownloadContent: View {
    let kind: ContentType
    var body: some View {
        if kind == .game { ReleaseBrowser() }
        else if kind == .modpack { ModpackContent() }
        else if kind == .map { MapContent() }
        else { ProjectBrowser(kind:kind).id(kind) }
    }
}

// PageDownloadInstall, GlassInstallRow and GlassResourceProjectRow share a
// 52-point band. The inline actions are siblings, not buttons inside buttons.
struct DownloadBand<Content:View>:View {
    @Environment(\.workbench) private var style
    @State private var hovered = false
    let select:()->Void
    @ViewBuilder let content:Content

    var body:some View {
        Button(action:select) {
            HStack(spacing:12) {content}
                .frame(maxWidth:.infinity,minHeight:40,alignment:.leading)
                .padding(.horizontal,8).padding(.vertical,6)
                .background(hovered ? style.selection:Color.clear)
                .overlay(alignment:.bottom) {
                    style.border.frame(height:0.7).padding(.leading,52).padding(.trailing,8)
                }.contentShape(Rectangle())
        }.buttonStyle(Feedback()).onHover{hovered = $0}.animation(style.fade,value:hovered)
    }
}

struct DownloadCaption:View {
    let title:String
    let info:String
    var body:some View {
        VStack(alignment:.leading,spacing:2) {
            Text(title).font(.system(size:15,weight:.semibold))
            if !info.isEmpty {Text(info).font(.system(size:12)).opacity(0.78)}
        }.lineLimit(1).frame(maxWidth:.infinity,alignment:.leading)
    }
}

struct DownloadGroup<Content:View>:View {
    @Environment(\.workbench) private var style
    let title:String
    @Binding var expanded:Bool
    var badge = ""
    var locked = false
    var clear:(()->Void)?
    @ViewBuilder let content:Content

    var body:some View {
        VStack(spacing:0) {
            HStack(spacing:8) {
                Button {withAnimation(style.spring){expanded.toggle()}} label:{
                    HStack(spacing:8) {
                        Text(title).font(.system(size:15,weight:.semibold))
                        Spacer()
                        if !badge.isEmpty {
                            HStack(spacing:6) {
                                if locked {Image(systemName:"lock").font(.system(size:11))}
                                else if clear != nil {Image(systemName:"checkmark").font(.system(size:10,weight:.semibold))}
                                Text(badge).font(.system(size:12.5)).lineLimit(1)
                            }.padding(.vertical,3).padding(.horizontal,10)
                                .background(clear == nil ? .clear:style.selection,in:Capsule())
                        }
                        Image(systemName:"chevron.down").font(.system(size:12,weight:.medium))
                            .rotationEffect(.degrees(expanded ? 180:0))
                            .frame(width:26,height:26)
                    }.frame(minHeight:36).contentShape(Rectangle())
                }.buttonStyle(Feedback()).accessibilityValue(expanded ? "已展开":"已折叠")
                if let clear {IconAction(symbol:"xmark",help:"取消选择 "+title,size:26,action:clear)}
            }
            if expanded {
                content.padding(.top,6)
                    .transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
            }
        }
        .padding(.horizontal,18).padding(.vertical,10).frosted(radius:14)
    }
}

struct DownloadStatus:View {
    let message:String
    var error:String?
    let retry:()->Void

    var body:some View {
        VStack(spacing:10) {
            if let error {
                Image(systemName:"exclamationmark.circle").font(.system(size:40,weight:.light))
                Text(error).multilineTextAlignment(.center).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                Action(title:"重试",run:retry)
            } else {
                ProgressView().controlSize(.large)
                Text(message)
            }
        }.font(.system(size:14)).frame(maxWidth:.infinity).padding(.vertical,24)
    }
}

private enum VersionChannel:String,CaseIterable {
    case release = "正式版", preview = "预览版", ancient = "远古版", april = "愚人节版"
}

private extension GameRelease {
    // Keep the launcher's actual identifier when classifying special versions.
    var channel:VersionChannel {
        if type == "release" {return .release}
        if type == "special" || (type == "snapshot" && (date.hasSuffix("-04-01") ||
                ["22w13oneblockatatime","23w13a_or_b","24w14potato","25w14craftmine","26w14a"].contains(id.lowercased()))) {
            return .april
        }
        return type == "snapshot" ? .preview:.ancient
    }
    var icon:String {channel == .release ? "Grass":"CommandBlock"}
    func description(pinned:Bool = false) -> String {
        let label = (pinned ? "最新":"") + channel.rawValue
        return date.isEmpty ? label : label + "，发布于 " + date.replacingOccurrences(of:"-",with:"/")
    }
}

private struct ReleaseBrowser:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var generation = 0
    @State private var catalog:[GameRelease]?
    @State private var error:String?
    @State private var query = ""
    @State private var find = false
    @FocusState private var searchFocus:Bool
    @State private var opened:Set<VersionChannel> = []

    private func select(_ item:GameRelease) {
        store.downloadHistory.catalogChannel = Set(opened.map(\.rawValue))
        store.downloadHistory.catalogQuery = query
        store.nav.push(.install(item))
    }
    private func tile(_ item:GameRelease) -> some View {
        Button {select(item)} label:{
            HStack(spacing:16) {
                BlockIcon(asset:item.icon,size:44)
                VStack(alignment:.leading,spacing:0) {
                    Text(item.id).font(.system(size:24,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.64)
                    Text(item.description(pinned:true)).font(.system(size:12.5)).opacity(0.78)
                        .padding(.top,3).lineLimit(2)
                    Text("安装 →").font(.system(size:13,weight:.semibold)).padding(.top,10)
                }.frame(maxWidth:.infinity,alignment:.leading)
            }.padding(.horizontal,20).padding(.vertical,14).frame(minHeight:112).frosted(radius:8)
        }.buttonStyle(Feedback()).help(item.description(pinned:true)).accessibilityLabel("安装 "+item.id)
    }

    private func rows(_ list:[GameRelease]) -> some View {
        // The WPF expander virtualizes the large version groups in an inner viewport.
        let visible = min(6,list.count)
        return ScrollView {
            LazyVStack(spacing:0) {
                ForEach(list) {item in
                    DownloadBand(select:{select(item)}) {
                        BlockIcon(asset:item.icon,size:32)
                        DownloadCaption(title:item.id,info:item.description())
                    }.help(item.description())
                }
            }
        }.frame(height:CGFloat(52*visible))
    }

    @ViewBuilder private func body(_ releases:[GameRelease]) -> some View {
        let term = query.trimmingCharacters(in:.whitespacesAndNewlines)
        let groups = Dictionary(grouping:releases,by:\.channel)
        let release = groups[.release]?.first
        let preview = groups[.preview]?.first
        let previewNewer = release == nil || (preview?.date ?? "") > (release?.date ?? "") ||
            (preview?.date == release?.date && releases.first(where:{$0 == preview || $0 == release}) == preview)
        let pinned = [release, previewNewer ? preview:nil].compactMap{$0}
        VStack(alignment:.leading,spacing:10) {
            HStack(spacing:4) {
                if find {
                    DownloadSearch(text:$query,placeholder:"搜索版本号",live:true,search:{})
                        .focused($searchFocus)
                } else {
                    Text("最新版本").font(.system(size:15,weight:.semibold)).padding(.horizontal,10).padding(.vertical,3)
                        .background {CaptionFrost()}
                    Spacer()
                }
                IconAction(symbol:find ? "xmark":"magnifyingglass",help:find ? "收起搜索":"搜索版本",size:28) {
                    withAnimation(style.fade) {find.toggle();query = ""}
                    searchFocus = find
                }.frosted(radius:8)
                IconAction(symbol:"arrow.clockwise",help:"刷新版本列表",size:28){generation += 1}.frosted(radius:8)
            }
            if term.isEmpty {
                HStack(spacing:12) {ForEach(pinned) {tile($0)}}
            } else {
                let result = releases.filter{$0.id.localizedCaseInsensitiveContains(term)}
                if result.isEmpty {EmptyViewHint(symbol:"magnifyingglass",title:"没有匹配的版本",note:"请尝试其他版本号。")}
                else {rows(result).padding(10).frosted(radius:14)}
            }
        }
        if term.isEmpty {
            VStack(spacing:16) {
                ForEach(VersionChannel.allCases,id:\.self) {channel in
                    if let entries = groups[channel],!entries.isEmpty {
                        DownloadGroup(title:channel.rawValue,expanded:Binding(get:{opened.contains(channel)},set:{open in
                            if open {opened.insert(channel)} else {opened.remove(channel)}
                        })) {rows(entries)}
                    }
                }
            }
        }
    }

    var body:some View {
        Group {
            if let catalog {
                StackPage {body(catalog)}
            } else {
                DownloadStatus(message:"正在读取 Minecraft 版本列表",error:error){generation += 1}
                    .frosted().padding(24).frame(maxHeight:.infinity)
            }
        }
        .task(id:generation) {
            error = nil
            catalog = nil
            if generation == 0 {
                if let expanded = store.downloadHistory.catalogChannel {
                    opened = Set(expanded.compactMap(VersionChannel.init(rawValue:)))
                    query = store.downloadHistory.catalogQuery
                    find = !query.isEmpty
                } else if store.settings.snapshots == true {opened.insert(.preview)}
                if !store.downloadHistory.catalog.isEmpty {
                    catalog = store.downloadHistory.catalog
                    return
                }
            }
            do {
                if store.preview {
                    let versions = Set(store.scan.instances.map(\.version).filter{!$0.isEmpty})
                    catalog = versions.sorted(by:>).map { id in
                        GameRelease(id:id,type:id.contains("w") || id.contains("snapshot") ? "snapshot":"release",date:"")
                    }
                } else {
                    let result:Catalog = try await Core.call(.catalog)
                    try Task.checkCancellation()
                    guard !result.versions.isEmpty else {throw WorkbenchError("没有可用的版本。")}
                    catalog = result.versions
                }
                store.downloadHistory.catalog = catalog ?? []
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }
}

struct InstallLocation:View {
    let url:URL
    var body:some View {
        HStack(alignment:.firstTextBaseline,spacing:7) {
            Image(systemName:"folder").accessibilityHidden(true)
            Text((url.path as NSString).abbreviatingWithTildeInPath)
                .textSelection(.enabled).lineLimit(2).truncationMode(.middle)
                .fixedSize(horizontal:false,vertical:true)
        }.font(.system(size:12)).opacity(0.8).help(url.path)
    }
}

enum Loader:String,CaseIterable {
    case vanilla = "原版", fabric = "Fabric", forge = "Forge", neoforge = "NeoForge"
    var key:String { self == .vanilla ? "vanilla" : rawValue.lowercased() }
    var suffix:String { self == .vanilla ? "" : "-" + rawValue }
    var requiresInstaller:Bool { self == .forge || self == .neoforge }
    var asset:String { switch self {
    case .fabric:return "Fabric";case .forge:return "Anvil";case .neoforge:return "NeoForge";case .vanilla:return "Grass"
    } }
}

struct LoaderList:Decodable {
    struct Entry:Decodable {let version:String;let recommended:Bool}
    let versions:[Entry]
}

private struct ComponentCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    let release:GameRelease
    let component:Loader
    let selection:Loader
    let version:String
    let select:(Loader,String)->Void
    @State private var options:[LoaderList.Entry]?
    @State private var error:String?
    @State private var attempt = 0
    @State private var expanded = false

    private var incompatible:Bool {selection != .vanilla && selection != component}
    private var unavailable:Bool {incompatible || options?.isEmpty == true}
    private var badge:String {
        if selection == component {return version}
        if incompatible {return "与 "+selection.rawValue+" 不兼容"}
        if error != nil {return "加载失败"}
        if options?.isEmpty == true {return "无可用版本"}
        return options == nil && !store.preview ? "加载中…":"未选择"
    }

    var body:some View {
        DownloadGroup(title:component.rawValue,expanded:$expanded,badge:badge,locked:unavailable,
                      clear:selection == component ? {select(.vanilla,"")} : nil) {
            if let options {
                ScrollView {
                    LazyVStack(spacing:0) {
                        ForEach(options,id:\.version) {option in
                            DownloadBand(select:{select(component,option.version);expanded = false}) {
                                BlockIcon(asset:component.asset,size:32)
                                DownloadCaption(title:option.version,info:option.recommended ? "推荐版本":component.rawValue)
                                if selection == component && version == option.version {Image(systemName:"checkmark")}
                            }
                        }
                    }
                }.frame(height:CGFloat(min(options.count,5)*52))
            } else if store.preview {
                EmptyView()
            } else {
                DownloadStatus(message:"正在查询兼容版本…",error:error){attempt += 1}
            }
        }.disabled(unavailable)
            .opacity(unavailable ? 0.55:1)
            .onChange(of:incompatible){if $0 {expanded = false}}
            .task(id:attempt) {
                guard !store.preview else {return}
                error = nil
                do {
                    let result:LoaderList = try await Core.call(.loaders,["id":release.id,"loader":component.key])
                    try Task.checkCancellation()
                    options = result.versions
                    if result.versions.isEmpty {expanded = false}
                } catch where Task.isCancelled {return}
                catch {self.error = error.localizedDescription}
            }
    }
}

struct InstallForm:View {
    @EnvironmentObject private var store:WorkbenchStore
    let release:GameRelease
    @State private var loader = Loader.vanilla
    @State private var version = ""
    @State private var trustInstaller = false
    @State private var name:String
    @State private var accepted = false
    @State private var checked:URL?
    @State private var occupied = false

    init(release:GameRelease) {
        self.release = release
        _name = State(initialValue:release.id)
    }

    private var issue:String? {
        if let error = store.rootError {return error}
        guard !name.isEmpty else {return "请填写新实例的名称。"}
        guard name == name.trimmingCharacters(in:.whitespacesAndNewlines),
              !name.hasPrefix("."), !name.hasSuffix("."),
              name.rangeOfCharacter(from:.controlCharacters.union(.init(charactersIn:"/\\:"))) == nil
        else {return "请去掉路径分隔符、冒号、首尾空格和首尾的点。"}
        guard name.utf16.count <= 120, name.utf8.count <= 200 else {return "名称过长，请缩短实例名。"}
        if store.scan.instances.contains(where:{$0.id == name}) {return "已有同名实例，请更换名称。"}
        return nil
    }

    private func select(_ component:Loader,_ selected:String) {
        if name == release.id + loader.suffix {name = release.id + component.suffix}
        trustInstaller = false
        loader = component
        version = selected
    }

    var body:some View {
        let error = issue
        let path = error == nil ? store.folder(name) : nil
        let duplicate = path != nil && path == checked && occupied
        StackPage {
            VStack(alignment:.leading,spacing:16) {
                VStack(alignment:.leading,spacing:8) {
                    HStack(spacing:10) {
                        IconAction(symbol:"arrow.left",help:"返回版本列表",size:30) {store.nav.back()}
                        BlockIcon(asset:loader == .vanilla ? release.icon:loader.asset,size:32)
                        TextField("版本名称",text:$name).textFieldStyle(.plain)
                            .padding(.horizontal,10).frame(height:34)
                            .background(.primary.opacity(0.06),in:RoundedRectangle(cornerRadius:8))
                            .accessibilityLabel("版本名称")
                    }
                    if let error {
                        Label(error,systemImage:"exclamationmark.circle").font(.callout)
                    } else if duplicate {
                        Label("目标位置已有同名文件或目录，请更换名称。",systemImage:"exclamationmark.circle").font(.callout)
                    } else if let path,!store.preview {
                        InstallLocation(url:path).padding(.leading,42)
                    }
                }.padding(20).frosted(radius:14)
                if loader == .fabric {
                    Label("大多数 Fabric 模组还需要 Fabric API。安装完成后可在模组页下载。",systemImage:"info.circle")
                        .padding(12).frame(maxWidth:.infinity,alignment:.leading).frosted()
                }
                ForEach([Loader.forge,.neoforge,.fabric],id:\.self) {component in
                    ComponentCard(release:release,component:component,selection:loader,version:version,select:select)
                }
                VStack(alignment:.leading,spacing:10) {
                    if loader.requiresInstaller {
                        Toggle("允许下载、校验并运行 \(loader.rawValue) 官方 Java 安装器",isOn:$trustInstaller)
                            .toggleStyle(.checkbox)
                    }
                    HStack(spacing:4) {
                        Toggle("我已阅读并同意",isOn:$accepted).toggleStyle(.checkbox)
                        Link("《Minecraft 最终用户许可协议》",destination:URL(string:"https://www.minecraft.net/zh-hans/eula")!)
                            .underline().disabled(store.preview)
                    }
                    Text(store.settings.autoSelect == false && store.current != nil ? "保留当前启动实例":"完成后自动选中新实例")
                        .font(.system(size:12)).opacity(0.76)
                }.padding(14).frame(maxWidth:.infinity,alignment:.leading).frosted()
            }.padding(.bottom,38)
        }.overlay(alignment:.bottom) {
            Button {
                store.install(release,loader:loader,version:version,name:name,acceptInstaller:trustInstaller)
            } label:{
                Label("开始下载",systemImage:"square.and.arrow.down")
                    .font(.system(size:14,weight:.semibold)).padding(.horizontal,16).frame(height:38).frosted(radius:8)
            }.buttonStyle(Feedback()).padding(.bottom,14)
                .disabled(store.preview || store.locked || store.scanning || !accepted || path == nil || checked != path ||
                          occupied || (loader != .vanilla && version.isEmpty) || (loader.requiresInstaller && !trustInstaller))
        }
        .task(id:path) {
            guard let path,!store.preview else {return}
            let exists = await Task.detached(priority:.userInitiated) {FileManager.default.fileExists(atPath:path.path)}.value
            guard !Task.isCancelled else {return}
            occupied = exists
            checked = path
        }
    }
}
