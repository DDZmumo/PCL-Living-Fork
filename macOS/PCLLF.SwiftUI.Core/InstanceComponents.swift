// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct InstalledComponents:Decodable {
    let signature,minecraft,loader,loaderVersion:String
    let optiFine,api,pack,format:String?
    var bridge:String? = nil
    let managed,warnings:[String]

    // The existing API file is a verified local component. Its version label
    // cannot be used as a Modrinth revision ID to download a replacement.
    static let retainedAPI = "local:installed"
    var options:VersionOptions {
        var choice = VersionOptions(game:minecraft)
        choice.change(Loader.allCases.first{$0.key == loader} ?? .vanilla,loaderVersion)
        if let api {
            choice.chooseAPI(ApiVersion(id:Self.retainedAPI,version:api,channel:"release",published:""))
        } else {choice.apiIsManual = true}
        if let file = optiFine {
            let version = (file.components(separatedBy:"_HD_U_").last ?? file).replacingOccurrences(of:".jar",with:"")
            choice.optiFine = OptiFineChoice(file:file,version:version,date:"",preview:file.hasPrefix("preview_"),
                                            compatible:true,forge:nil,neoForge:nil)
        }
        if let bridge {choice.bridge = OptiFabricChoice(id:"installed",version:bridge,file:"",digest:signature)}
        return choice
    }

    func request(_ choice:VersionOptions,scope:InstanceRevision)->Parameters {
        var input = scope.input
        input["action"] = "preview"
        input["signature"] = signature
        input["minecraft"] = choice.game
        input["loader"] = choice.loader.key
        input["loaderVersion"] = choice.version
        if choice.api?.id == Self.retainedAPI {input["keepApi"] = true}
        else {input["fabricApi"] = choice.api?.id}
        input["optiFine"] = choice.optiFine?.file
        choice.bridge?.attach(to:&input)
        return input
    }

    struct Edit:Identifiable {
        let id,before,after:String
    }
    func changes(_ target:VersionOptions)->[Edit] {
        let current = options
        func description(_ value:VersionOptions)->String {
            [value.loader.rawValue,value.version].filter{!$0.isEmpty}.joined(separator:" ")
        }
        return [
            Edit(id:"Minecraft",before:minecraft,after:target.game),
            Edit(id:"加载器",before:description(current),after:description(target)),
            Edit(id:"Fabric API",before:api ?? "无",after:target.api?.version ?? "无"),
            Edit(id:"OptiFabric",before:bridge ?? "无",after:target.bridge?.version ?? "无"),
            Edit(id:"OptiFine",before:current.optiFine?.version ?? "无",after:target.optiFine?.version ?? "无")
        ].filter{$0.before != $0.after}
    }
}

private struct ComponentPreview:Decodable,Identifiable {
    let preview:String
    let removed,warnings:[String]
    let requiresInstaller,requiresLegacy,changeGame:Bool
    var id:String {preview}
}

struct InstanceComponentsView:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    @State private var installed:InstalledComponents?
    @State private var request = 0
    @State private var error:String?

    var body:some View {
        Group {
            if let installed {
                ComponentEditor(item:item,scope:scope,installed:installed,reload:{request += 1})
                    .id(installed.signature)
            } else {
                DownloadStatus(message:"正在读取已安装组件",error:error){request += 1}.frosted()
            }
        }.task(id:request) {
            installed = nil
            error = nil
            if store.preview {
                let loader = Loader.allCases.first{$0.rawValue == item.loaderName} ?? .vanilla
                installed = InstalledComponents(signature:"",minecraft:item.version,loader:loader.key,
                    loaderVersion:item.loader.split(separator:" ").dropFirst().first.map(String.init) ?? "",
                    optiFine:nil,api:nil,pack:nil,format:nil,managed:[],warnings:[])
                return
            }
            do {
                var input = scope.input
                input["action"] = "status"
                let result:InstalledComponents = try await Core.call(.components,input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                installed = result
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }
}

private struct ComponentEditor:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Instance
    let scope:InstanceRevision
    let installed:InstalledComponents
    let reload:()->Void
    @State private var choice:VersionOptions
    @State private var gameOpen = false
    @State private var query = ""
    @State private var apiLoading = false
    @State private var accepted = false
    @State private var preview:ComponentPreview?
    @State private var pending:UUID?
    @State private var error:String?

    init(item:Instance,scope:InstanceRevision,installed:InstalledComponents,reload:@escaping ()->Void) {
        self.item = item
        self.scope = scope
        self.installed = installed
        self.reload = reload
        _choice = State(initialValue:installed.options)
    }
    private var changes:[InstalledComponents.Edit] {installed.changes(choice)}
    private var selectionKey:String {
        [choice.game,choice.loader.key,choice.version,choice.api?.id ?? "",choice.optiFine?.file ?? "",choice.bridge?.digest ?? ""].joined(separator:"/")
    }
    private var canEdit:Bool {scope.canWrite(store) && pending == nil}
    private func selectGame(_ release:GameRelease) {
        withAnimation(style.spring) {
            if release.id != choice.game {
                choice = release.id == installed.minecraft ? installed.options : VersionOptions(game:release.id)
                apiLoading = false
                accepted = false
            }
            gameOpen = false
        }
    }
    private func select(_ loader:Loader,_ version:String) {
        withAnimation(style.spring) {
            let replacing = loader != choice.loader
            choice.change(loader,version)
            choice.apiIsManual = true
            if replacing && loader == .fabric && choice.game == installed.minecraft {
                choice.chooseAPI(installed.options.api)
            }
            if loader != .fabric {apiLoading = false}
            accepted = false
        }
    }

    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            header
            DownloadGroup(title:"Minecraft",expanded:$gameOpen,badge:choice.game,
                          clear:choice.game == installed.minecraft ? nil:{reset()}) {
                ComponentGamePicker(query:$query,selected:choice.game,choose:selectGame)
            }
            LegacyVersionNotice(game:choice.game)
            ForEach(LegacyVersion.choices(choice.game),id:\.self) {component in
                ComponentCard(release:GameRelease(id:choice.game,type:"release",date:""),component:component,
                    selection:choice.loader,version:choice.version,select:select)
                    .id(choice.game + "/" + component.key)
            }
            if choice.loader == .fabric {
                FabricApiCard(choice:$choice,loading:$apiLoading).id(choice.game)
                OptiFabricCard(choice:$choice,accepted:$accepted).id(choice.game+"#"+choice.version)
                if !choice.paired {Text("请同时选择 OptiFabric 和 OptiFine，或取消这两项。").font(.callout)}
            }
            if !LegacyVersion.java8(choice.game) {
                OptiFineCard(choice:$choice,accepted:$accepted)
                    .id(choice.game+"/"+choice.loader.key+"/"+choice.version+"/"+(choice.bridge?.digest ?? ""))
            }
            if !changes.isEmpty {
                ComponentDiffList(changes:changes)
                    .padding(16).frosted(radius:14)
                    .transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
            }
            if let error {
                HStack {
                    Label(error,systemImage:"exclamationmark.circle").textSelection(.enabled)
                    Spacer()
                    Action(title:"刷新",run:reload)
                }.padding(12).frosted()
            }
        }.disabled(!canEdit)
        .onChange(of:selectionKey) {_ in error = nil;accepted = false;preview = nil}
        .task(id:pending) {
            guard let pending else {return}
            defer {if self.pending == pending {self.pending = nil}}
            do {
                let result:ComponentPreview = try await Core.call(.components,installed.request(choice,scope:scope))
                guard !Task.isCancelled,scope.current(in:store),pending == self.pending else {return}
                preview = result
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
        .sheet(item:$preview) {review in confirmation(review)}
        Color.clear.frame(height:0)
            .preference(key:ResourceDock.self,value:AnyView(
                Action(title:pending == nil ? "预览组件修改":"正在检查组件…",symbol:"pencil",prominent:true) {
                    error = nil
                    pending = UUID()
                }.disabled(!canEdit || changes.isEmpty || apiLoading || !choice.paired)
                    .padding(4).frosted()
            ))
    }

    private var header:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack(spacing:12) {
                BlockIcon(asset:item.icon,size:38)
                DownloadCaption(title:item.title,info:"已安装 · " + item.subtitle)
                if !changes.isEmpty {Action(title:"恢复原选择",symbol:"arrow.uturn.backward",run:reset)}
                IconAction(symbol:"arrow.clockwise",help:"重新读取已安装组件",action:reload)
            }
            if let pack = installed.pack {
                Divider()
                Text([installed.format,pack].compactMap{$0}.joined(separator:" · ") + NativeText.localized("。仅更换组件会保留原整合包的文件清单。"))
                    .font(.callout).opacity(0.84).fixedSize(horizontal:false,vertical:true)
            }
            ForEach(installed.warnings,id:\.self) {warning in
                Label(warning,systemImage:"info.circle").font(.callout).fixedSize(horizontal:false,vertical:true)
            }
        }.padding(18).frosted(radius:14)
    }
    private func reset() {
        withAnimation(style.spring) {
            choice = installed.options
            query = ""
            gameOpen = false
            apiLoading = false
            accepted = false
        }
    }
    private func confirmation(_ review:ComponentPreview)->some View {
        VStack(alignment:.leading,spacing:16) {
            Text("确认修改组件").font(.title2.bold())
            Text(item.title).lineLimit(2)
            ComponentDiffList(changes:changes)
            Divider()
            VStack(alignment:.leading,spacing:8) {
                Label("修改前会创建还原点。可在「还原点」中恢复当前环境。",systemImage:"clock.arrow.circlepath")
                if !review.removed.isEmpty {
                    Text("替换或移除已核实的组件文件").fontWeight(.medium)
                    ForEach(review.removed,id:\.self) {Text($0).lineLimit(2).textSelection(.enabled)}
                }
                ForEach(review.warnings,id:\.self) {Label($0,systemImage:"exclamationmark.triangle")}
            }.font(.callout).fixedSize(horizontal:false,vertical:true)
            if review.requiresInstaller || review.requiresLegacy {
                Toggle(review.requiresLegacy ? LegacyVersion.consent:choice.loader == .fabric ?
                       "信任所选 OptiFabric，并安装已校验的 OptiFine 模组":"允许下载、校验并运行所选组件的官方安装器",isOn:$accepted).toggleStyle(WorkbenchCheckBox())
            }
            HStack {
                Spacer()
                Action(title:"取消"){preview = nil}.keyboardShortcut(.cancelAction)
                Action(title:"确认修改",prominent:true){apply(review)}
                    .disabled(!canEdit || (review.requiresInstaller || review.requiresLegacy) && !accepted)
            }
        }.padding(24).frame(width:510)
    }
    private func apply(_ review:ComponentPreview) {
        guard scope.canWrite(store),!(review.requiresInstaller || review.requiresLegacy) || accepted else {return}
        var input = store.withProtection(installed.request(choice,scope:scope),for:item.id)
        store.settings.attachJava(to:&input)
        input["action"] = "apply"
        input["preview"] = review.preview
        input["acceptInstaller"] = review.requiresInstaller && accepted
        input["acceptLegacy"] = review.requiresLegacy && accepted
        input["java"] = store.settings.executable(item.id,in:store.root)
        preview = nil
        accepted = false
        store.perform("修改组件 · " + item.title) {report in
            let result:PublishedFile = try await Core.call(.components,input,report:report)
            store.refresh()
            return "已修改 " + result.id + " 的组件，原环境已留档"
        }
    }
}

private struct ComponentDiffList:View {
    let changes:[InstalledComponents.Edit]
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            ForEach(changes) {change in
                HStack(spacing:10) {
                    Text(change.id).fontWeight(.medium).frame(width:90,alignment:.leading)
                    Text(change.before).opacity(0.76)
                    Image(systemName:"arrow.right").font(.caption)
                    Text(change.after).fontWeight(.semibold)
                }.lineLimit(2).frame(maxWidth:.infinity,alignment:.leading)
            }
        }.font(.system(size:13))
    }
}

private struct ComponentGamePicker:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Binding var query:String
    let selected:String
    let choose:(GameRelease)->Void
    @State private var versions:[GameRelease]?
    @State private var attempt = 0
    @State private var error:String?

    var body:some View {
        VStack(spacing:8) {
            DownloadSearch(text:$query,placeholder:"搜索 Minecraft 版本",live:true,search:{})
            if let versions {
                let visible = versions.filter{$0.canInstall != false && (query.isEmpty || $0.id.localizedCaseInsensitiveContains(query))}
                if visible.isEmpty {Text("没有符合条件的版本").padding(12)}
                else {
                    ScrollView {
                        LazyVStack(spacing:0) {
                            ForEach(visible) {release in
                                DownloadBand(selected:release.id == selected,select:{choose(release)}) {
                                    BlockIcon(asset:release.icon,size:30)
                                    DownloadCaption(title:release.displayID,info:release.description())
                                    if release.id == selected {Image(systemName:"checkmark")}
                                }
                            }
                        }
                    }.frame(height:min(270,CGFloat(visible.count)*52))
                }
            } else {DownloadStatus(message:"正在读取版本列表",error:error){attempt += 1}}
        }.task(id:attempt) {
            error = nil
            if !store.downloadHistory.catalog.isEmpty {versions = store.downloadHistory.catalog;return}
            do {
                let catalog:Catalog = try await Core.call(.catalog,store.catalogParameters)
                try Task.checkCancellation()
                versions = catalog.versions
                store.downloadHistory.catalog = catalog.versions
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }
}
