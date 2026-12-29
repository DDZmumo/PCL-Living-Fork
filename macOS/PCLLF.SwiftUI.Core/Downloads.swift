// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct DownloadContent: View {
    let kind: ContentType
    var body: some View {
        if kind == .game { ReleaseBrowser() }
        else if kind == .modpack { ModpackContent() }
        else if kind == .map { CurseMaps() }
        else { ProjectBrowser(kind:kind).id(kind) }
    }
}

// PageDownloadInstall, GlassInstallRow and GlassResourceProjectRow share a
// 52-point band. The inline actions are siblings, not buttons inside buttons.
struct DownloadBand<Content:View>:View {
    @Environment(\.workbench) private var style
    @State private var hovered = false
    @FocusState private var focused:Bool
    var selected = false
    let select:()->Void
    @ViewBuilder let content:Content

    var body:some View {
        Button(action:select) {
            HStack(spacing:12) {content}
                .frame(maxWidth:.infinity,minHeight:40,alignment:.leading)
                .padding(.horizontal,8).padding(.vertical,6)
                .background(selected ? style.selection:hovered ? style.ink.opacity(0.08):Color.clear)
                .overlay(RoundedRectangle(cornerRadius:7).strokeBorder(focused ? style.ink.opacity(0.7):.clear,lineWidth:1.5))
                .overlay(alignment:.bottom) {
                    style.border.frame(height:0.7).padding(.leading,52).padding(.trailing,8)
                }.contentShape(Rectangle())
        }.buttonStyle(Feedback()).focused($focused)
            .accessibilityAddTraits(selected ? .isSelected:[])
            .onHover{hovered = $0}.animation(style.fade,value:hovered).animation(style.fade,value:selected)
    }
}

struct DownloadCaption:View {
    let title:String
    let info:String
    var body:some View {
        VStack(alignment:.leading,spacing:2) {
            Text(NativeText.message(title)).font(.system(size:15,weight:.semibold))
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
                        Text(NativeText.message(title)).font(.system(size:15,weight:.semibold))
                        Spacer()
                        if !badge.isEmpty && !expanded {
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
                BlockLoader().frame(width:40,height:40)
                Text(message)
            }
        }.font(.system(size:14)).frame(maxWidth:.infinity).padding(.vertical,24)
    }
}

struct VersionWorkspace:View {
    @Environment(\.workbench) private var style
    let page:Page
    private var release:GameRelease? {
        if case .install(let value) = page {return value}
        return nil
    }
    var body:some View {
        ZStack {
            ReleaseBrowser()
                .opacity(release == nil ? 1:0)
                .offset(x:release == nil || !style.motion ? 0:-50)
                .disabled(release != nil).allowsHitTesting(release == nil).accessibilityHidden(release != nil)
            if let release {
                InstallForm(release:release).id(release.id)
                    .transition(style.motion ? .opacity.combined(with:.offset(x:50)):.identity)
            }
        }.animation(style.motion ? .easeOut(duration:0.25):nil,value:release?.id)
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
    @State private var older:GameRelease?
    @State private var lastPicked:String?
    @FocusState private var searchFocus:Bool
    @State private var opened:Set<VersionChannel> = []

    private func select(_ item:GameRelease) {
        if item.canInstall == false {older = item;return}
        lastPicked = item.id
        store.downloadHistory.catalogChannel = Set(opened.map(\.rawValue))
        store.downloadHistory.catalogQuery = query
        store.nav.push(.install(item))
    }
    private func tile(_ item:GameRelease) -> some View {
        Button {select(item)} label:{
            HStack(spacing:16) {
                BlockIcon(asset:item.icon,size:44)
                VStack(alignment:.leading,spacing:0) {
                    Text(item.displayID).font(.system(size:24,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.64)
                    Text(item.description(pinned:true)).font(.system(size:12.5)).opacity(0.78)
                        .padding(.top,3).lineLimit(2)
                    Text("安装 →").font(.system(size:13,weight:.semibold)).padding(.top,10)
                }.frame(maxWidth:.infinity,alignment:.leading)
            }.padding(.horizontal,20).padding(.vertical,14).frame(minHeight:112).frosted(radius:8)
        }.buttonStyle(Feedback()).help(item.description(pinned:true)).accessibilityLabel(NativeText.localized("安装 ")+item.id)
    }

    private func rows(_ list:[GameRelease]) -> some View {
        // The WPF expander virtualizes the large version groups in an inner viewport.
        let height = min(440,52*list.count)
        return ScrollView {
            LazyVStack(spacing:0) {
                ForEach(list) {item in
                    DownloadBand(selected:lastPicked == item.id,select:{select(item)}) {
                        BlockIcon(asset:item.icon,size:32)
                        DownloadCaption(title:item.displayID,info:item.description())
                        if item.canInstall == false {Text("仅下载").font(.system(size:12)).opacity(0.74)}
                    else if LegacyVersion.java8(item.id) || LegacyVersion.adjusted(item.id) {InstanceChip(title:"兼容模式")}
                    }.help(item.description()).contextMenu {DownloadVersionActions(item:item)}
                }
            }
        }.frame(height:CGFloat(height))
    }

    @ViewBuilder private func body(_ releases:[GameRelease]) -> some View {
        let term = query.trimmingCharacters(in:.whitespacesAndNewlines)
        let groups = Dictionary(grouping:releases,by:\.channel)
        let pinned = GameRelease.pinned(releases)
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
                let result = releases.filter{$0.id.localizedCaseInsensitiveContains(term) || $0.displayID.localizedCaseInsensitiveContains(term)}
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
        .alert("此版本仅支持单独下载",isPresented:Binding(get:{older != nil},set:{if !$0 {older = nil}}),presenting:older) {item in
            Button("另存为") {store.saveVersion(item,server:false)}
            Button("下载服务端") {store.saveVersion(item,server:true)}
            Button("取消",role:.cancel){}
        } message:{ item in
            Text(NativeText.format("Minecraft {0} 不提供 Apple 芯片所需的原生库，无法在当前启动器中直接安装。",item.id))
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
                    let result:Catalog = try await Core.call(.catalog,store.catalogParameters)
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
    case vanilla = "原版", fabric = "Fabric", forge = "Forge", neoforge = "NeoForge", liteLoader = "LiteLoader"
    var key:String { self == .vanilla ? "vanilla" : rawValue.lowercased() }
    var suffix:String { self == .vanilla ? "" : "-" + rawValue }
    var requiresInstaller:Bool { self == .forge || self == .neoforge }
    var asset:String { switch self {
    case .fabric:return "Fabric";case .forge:return "Anvil";case .neoforge:return "NeoForge";case .vanilla:return "Grass";case .liteLoader:return "CommandBlock"
    } }
}

struct LoaderList:Decodable {
    struct Entry:Decodable {let version:String;let recommended:Bool}
    let versions:[Entry]
}

struct ComponentCard:View {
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
        if options?.isEmpty == true {return "无"}
        return options == nil && !store.preview ? "获取中……":"可以添加"
    }

    private func row(_ entry:LoaderList.Entry,hint:String? = nil)->some View {
        let info = hint ?? (component == .forge ? "":entry.recommended ? "稳定版":"测试版")
        return HStack(spacing:4) {
            DownloadBand(selected:selection == component && version == entry.version,select:{select(component,entry.version);expanded = false}) {
                BlockIcon(asset:component.asset,size:32)
                DownloadCaption(title:entry.version.replacingOccurrences(of:"+build",with:""),info:info)
                if selection == component && version == entry.version {Image(systemName:"checkmark")}
            }
            if component.requiresInstaller {
                ComponentDownloadActions(component:.init(game:release.id,kind:component.key,version:entry.version))
            }
        }
    }

    private func highlights(_ list:[LoaderList.Entry])->[(option:LoaderList.Entry,hint:String)] {
        guard component.requiresInstaller,list.count > 1 else {return []}
        var result:[(LoaderList.Entry,String)] = []
        let stable = list.first(where:{$0.recommended})
        let latest = list.max {$0.version.compare($1.version,options:.numeric) == .orderedAscending}
        if let stable {result.append((stable,component == .forge ? "推荐版":"最新稳定版"))}
        if let latest,latest.version != stable?.version {result.append((latest,component == .forge ? "最新版":"最新测试版"))}
        return result
    }

    var body:some View {
        DownloadGroup(title:component.rawValue,expanded:$expanded,badge:badge,locked:unavailable,
                      clear:selection == component ? {select(.vanilla,"");expanded = false} : nil) {
            if let options {
                let featured = highlights(options)
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:0) {
                        ForEach(featured.indices,id:\.self) {index in
                            row(featured[index].option,hint:featured[index].hint)
                        }
                        if !featured.isEmpty {
                            Text("全部版本 (\(options.count))").font(.system(size:14))
                                .padding(.leading,6).padding(.top,13).padding(.bottom,4)
                        }
                        ForEach(options,id:\.version) {option in row(option)}
                    }
                }.frame(height:min(440,CGFloat((options.count+featured.count)*52 + (featured.isEmpty ? 0:36))))
            } else if store.preview {
                EmptyView()
            } else {
                DownloadStatus(message:"正在查询兼容版本…",error:error){attempt += 1}
            }
        }.disabled(unavailable && selection != component)
            .opacity(unavailable && selection != component ? 0.55:1)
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
    @State private var choice:VersionOptions
    @State private var apiLoading = false
    private var loader:Loader {choice.loader}
    private var version:String {choice.version}
    private var name:String {choice.name}
    @State private var trustInstaller = false
    @State private var accepted = false
    @State private var checked:URL?
    @State private var occupied = false

    init(release:GameRelease) {
        self.release = release
        _choice = State(initialValue:VersionOptions(game:release.id))
    }

    private var issue:String? {
        if let error = store.rootError {return error}
        guard !name.isEmpty else {return "请填写新实例的名称。"}
        guard name == name.trimmingCharacters(in:.whitespacesAndNewlines),
              !name.hasPrefix("."), !name.hasSuffix("."),
              name.rangeOfCharacter(from:.controlCharacters.union(.init(charactersIn:"/\\:"))) == nil
        else {return "请去掉路径分隔符、冒号、首尾空格和首尾的点。"}
        guard name.utf16.count <= 70, name.utf8.count <= 200 else {return "名称过长，请缩短实例名。"}
        if store.scan.instances.contains(where:{$0.id == name}) {return "已有同名实例，请更换名称。"}
        return nil
    }

    private func select(_ component:Loader,_ selected:String) {
        trustInstaller = false
        if component != .fabric {apiLoading = false}
        else if choice.loader != .fabric {apiLoading = true}
        choice.change(component,selected)
    }
    private var components:[Loader] {
        if LegacyVersion.java8(release.id) || LegacyVersion.adjusted(release.id) {return LegacyVersion.choices(release.id)}
        var result:[Loader] = []
        if release.forgeAvailable ?? (release.type == "release") {result.append(.forge)}
        if release.date.isEmpty || release.date >= "2023-06-11" {result.append(.neoforge)}
        result.append(.fabric)
        return result
    }
    private var authorization:String {
        if LegacyVersion.java8(release.id) {return LegacyVersion.consent}
        if loader == .fabric && choice.optiFine != nil {return "信任选择的 OptiFabric，并同意将已校验的 OptiFine 作为模组安装"}
        guard choice.optiFine != nil else {return "允许下载、校验并运行 \(loader.rawValue) 官方 Java 安装器"}
        if loader.requiresInstaller {
            return "允许运行 \(loader.rawValue) 官方安装器，并将校验后的 OptiFine 安装为模组"
        }
        return "允许下载、校验并运行 OptiFine 官方 Java 补丁处理器"
    }
    private var canStart:Bool {
        !store.preview && !store.exclusiveBusy && !store.scanning && accepted && issue == nil &&
        checked == store.folder(name) && !occupied && !apiLoading && choice.paired &&
        (loader == .vanilla || !version.isEmpty) && (!(loader.requiresInstaller || choice.optiFine != nil || LegacyVersion.java8(choice.game)) || trustInstaller)
    }
    private func start() {
        guard canStart else {return}
        store.install(release,loader:loader,version:version,name:name,acceptInstaller:trustInstaller,fabricApi:choice.api?.id,optiFine:choice.optiFine?.file,optiFabric:choice.bridge)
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
                        TextField("版本名称",text:Binding(get:{name},set:{value in
                            choice.name = value
                            choice.nameEdited = true
                        })).glassInput().onSubmit{start()}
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
                if loader == .fabric && choice.api == nil && !apiLoading {
                    Label("如果不安装 Fabric API，大多数 Mod 都会无法使用！",systemImage:"exclamationmark.circle")
                        .padding(12).frame(maxWidth:.infinity,alignment:.leading).frosted()
                }
                LegacyVersionNotice(game:choice.game)
                ForEach(components,id:\.self) {component in
                    ComponentCard(release:release,component:component,selection:loader,version:version,select:select)
                }
                if loader == .fabric {
                    FabricApiCard(choice:$choice,loading:$apiLoading)
                    OptiFabricCard(choice:$choice,accepted:$trustInstaller).id(choice.game+"#"+version)
                }
                if !LegacyVersion.java8(choice.game) {
                    OptiFineCard(choice:$choice,accepted:$trustInstaller)
                        .id(loader.key+"#"+version+"#"+(choice.bridge?.digest ?? ""))
                }
                VStack(alignment:.leading,spacing:10) {
                    if !choice.paired {Text("请同时选择 OptiFabric 和 OptiFine，或取消这两项。").font(.callout)}
                    if loader.requiresInstaller || choice.optiFine != nil || LegacyVersion.java8(choice.game) {
                        Toggle(authorization,isOn:$trustInstaller).toggleStyle(WorkbenchCheckBox()).fixedSize(horizontal:false,vertical:true)
                    }
                    HStack(spacing:4) {
                        Toggle("我已阅读并同意",isOn:$accepted).toggleStyle(WorkbenchCheckBox())
                        Link("《Minecraft 最终用户许可协议》",destination:URL(string:"https://www.minecraft.net/zh-hans/eula")!)
                            .underline().disabled(store.preview)
                    }
                    Text(store.settings.autoSelect == false && store.current != nil ? "保留当前启动实例":"完成后自动选中新实例")
                        .font(.system(size:12)).opacity(0.76)
                }.padding(14).frame(maxWidth:.infinity,alignment:.leading).frosted()
            }
        }
        // Reserve the 38-point action, its 14-point inset and the edge gap
        // outside the scroll viewport. At compact heights it must never cover
        // the license link or the installer's confirmation checkbox.
        .padding(.bottom,58)
        .overlay(alignment:.bottom) {
            Button(action:start) {
                HStack(spacing:9) {
                    SidebarGlyph(label:"备份与还原",symbol:"square.and.arrow.down")
                    Text("开始下载").font(.system(size:14,weight:.semibold))
                }.padding(.horizontal,16).frame(height:38).frosted(radius:8)
            }.buttonStyle(Feedback()).padding(.bottom,14).disabled(!canStart)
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
