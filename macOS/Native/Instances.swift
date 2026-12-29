// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct LibraryContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var query = ""

    private var matches:[Instance] {
        let text = query.trimmingCharacters(in:.whitespacesAndNewlines)
        return store.scan.instances.filter {
            text.isEmpty || $0.title.localizedCaseInsensitiveContains(text) ||
            $0.version.localizedCaseInsensitiveContains(text) || $0.loader.localizedCaseInsensitiveContains(text)
        }
    }

    var body:some View {
        let items = matches
        StackPage {
            HStack(spacing:10) {
                HStack(spacing:9) {
                    Image(systemName:"magnifyingglass").opacity(0.75)
                    TextField("搜索实例、版本或加载器",text:$query).textFieldStyle(.plain)
                        .onExitCommand {query = ""}
                    if !query.isEmpty {
                        IconAction(symbol:"xmark.circle.fill",help:"清空搜索",size:26) {query = ""}
                    }
                }.padding(.horizontal,12).frame(height:40).frosted(radius:10)
                if store.scanning {
                    ProgressView().controlSize(.small).frame(width:34)
                } else {
                    IconAction(symbol:"arrow.clockwise",help:"重新扫描实例") {store.refresh()}
                        .disabled(store.locked)
                }
            }
            if store.scan.instances.isEmpty {
                if store.scanning {EmptyViewHint(symbol:"magnifyingglass",title:"正在扫描实例",note:"正在读取当前游戏目录。")}
                else {
                    EmptyViewHint(symbol:"cube",title:"还没有实例",note:"下载游戏，或在设置中选择已有的游戏目录。")
                    HStack {
                        Action(title:"下载游戏",symbol:"arrow.down.to.line",prominent:true) {store.nav.visit(.download(.game))}
                        Action(title:"游戏目录",symbol:"folder") {store.nav.push(.settings(.storage))}
                    }.frame(maxWidth:.infinity)
                }
            } else if items.isEmpty {
                EmptyViewHint(symbol:"magnifyingglass",title:"没有匹配的实例",note:"试试其他名称、游戏版本或加载器。")
            } else {
                LazyVStack(spacing:4) {
                    ForEach(Array(items.enumerated()),id:\.element.id) { index,item in
                        LibraryRow(item:item,index:query.isEmpty ? index:5)
                    }
                }.padding(6).frosted()
            }
        }
    }
}

private struct FavoriteAction:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    var body:some View {
        let saved = store.isFavorite(item)
        IconAction(symbol:saved ? "heart.fill":"heart",help:saved ? "取消收藏":"收藏实例") {
            store.toggleFavorite(item)
        }.disabled(store.locked)
    }
}

private struct LibraryRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var visible = false
    let item:Instance
    let index:Int

    var body:some View {
        let selected = store.current?.id == item.id
        let animate = style.motion && !reduceMotion && index < 5
        HoverRow(selected:selected) {
            Button {store.nav.push(.instance(item.id,.overview))} label:{
                HStack(spacing:12) {
                    BlockIcon(asset:item.icon,size:36)
                    VStack(alignment:.leading,spacing:4) {
                        Text(item.title).font(.system(size:15,weight:.semibold)).lineLimit(1).help(item.title)
                        if !item.subtitle.isEmpty {
                            Text(item.subtitle).font(.system(size:12)).lineLimit(1).opacity(0.76).help(item.subtitle)
                        }
                        if !item.ready {
                            Label(item.reason,systemImage:"exclamationmark.triangle").font(.system(size:12))
                                .lineLimit(1).help(item.reason)
                        }
                    }.padding(.vertical,8).frame(maxWidth:.infinity,alignment:.leading)
                }
            }.buttonStyle(Feedback()).help("查看实例设置")
            FavoriteAction(item:item)
            if selected {
                Label("当前实例",systemImage:"checkmark.circle.fill").font(.system(size:12,weight:.medium))
                    .fixedSize()
            } else {
                Action(title:"设为当前") {store.choose(item)}.disabled(store.locked || store.scanning)
            }
            IconAction(symbol:"slider.horizontal.3",help:"查看实例设置") {
                store.nav.push(.instance(item.id,.overview))
            }
        }
        .opacity(animate && !visible ? 0:1)
        .offset(y:animate && !visible ? 7:0)
        .onAppear {
            guard !visible else {return}
            withAnimation(animate ? .easeOut(duration:0.22).delay(Double(index)*0.035):nil) {visible = true}
        }
    }
}

// The identity includes the game root. Results and confirmations from a previous
// inspection cannot be applied to another folder, even for identical instance IDs.
private struct InstanceRevision:Hashable {
    let root:String
    let volume:String
    let id:String
    let revision:Int

    @MainActor func current(in store:WorkbenchStore) -> Bool {
        root == store.root.path && volume == (store.settings.gameVolume ?? "") &&
            revision == store.revision && store.scan.instances.contains{$0.id == id}
    }
    @MainActor func canWrite(_ store:WorkbenchStore) -> Bool {
        current(in:store) && !store.locked && !store.scanning && !store.preview
    }
    var input:Parameters {["root":root,"gameVolume":volume,"id":id]}
}

struct InstanceContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    let id:String
    let pane:InstancePane

    var body:some View {
        let scope = InstanceRevision(root:store.root.path,volume:store.settings.gameVolume ?? "",id:id,revision:store.revision)
        StackPage {
            if let item = store.scan.instances.first(where:{$0.id == id}) {
                if store.running != nil {
                    Label("游戏运行中，退出后可修改实例。",systemImage:"lock").padding(12).frosted()
                }
                if pane == .overview {
                    InstanceOverview(item:item,scope:scope)
                } else if pane == .clone {
                    CloneContent(item:item)
                } else if [.packs,.shaders,.screenshots,.keys,.schematics].contains(pane) {
                    LocalContent(item:item,pane:pane)
                } else {
                    InstanceFiles(item:item,scope:scope,pane:pane).id(scope)
                }
            } else {
                EmptyViewHint(symbol:"cube",title:"找不到此实例",note:"请返回实例列表，重新扫描游戏目录。")
                Action(title:"返回实例列表",symbol:"chevron.left") {store.nav.replace(.library)}
            }
        }
    }
}

private struct InstanceOverview:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var repair:InstanceRevision?
    let item:Instance
    let scope:InstanceRevision

    private var key:String {store.key(item.id)}
    private var options:InstanceSettings {store.settings.overrides[key] ?? InstanceSettings()}

    private func update(_ edit:(inout InstanceSettings)->Void) {
        guard scope.current(in:store),!store.locked else {return}
        var value = options
        edit(&value)
        guard value != options else {return}
        store.settings.overrides[key] = value == InstanceSettings() ? nil:value
        store.refresh()
    }

    private var java:some View {
        let choice = Binding<String?>(get:{options.java},set:{new in update {$0.java = new}})
        let selected = store.settings.executable(item.id,in:store.root)
        return Setting(title:"Java 运行环境",note:item.java > 0 ? "游戏需要 Java \(item.java) 或更高版本":"") {
            Picker("Java 运行环境",selection:choice) {
                Text("沿用全局").tag(String?.none)
                Text("自动选择").tag(Optional(""))
                ForEach(store.scan.runtimes) { runtime in
                    Text("Java \(runtime.version)  ·  \(runtime.path)").tag(Optional(runtime.path))
                }
                if !selected.isEmpty && options.java != nil && !store.scan.runtimes.contains(where:{$0.path == selected}) {
                    Text("指定的 Java 不可用").tag(Optional(selected))
                }
            }.labelsHidden().frame(width:185,alignment:.trailing).help(selected.isEmpty ? "自动选择":selected)
        }
    }

    private var memory:some View {
        let limit = Preferences.memoryLimit
        let inherited = store.settings.memory
        let mode = Binding<Int>(get:{options.memory == nil ? 0:options.memory == 0 ? 1:2},set:{new in
            update {$0.memory = new == 0 ? nil:new == 1 ? 0:min(limit,inherited > 0 ? inherited:4096)}
        })
        let amount = Binding<Int>(get:{min(limit,max(1024,options.memory ?? 1024))},set:{new in update {$0.memory = new}})
        return VStack(spacing:8) {
            Setting(title:"分配内存",note:inherited > 0 ? "全局分配 \(inherited) MiB":"全局自动分配") {
                Picker("分配内存",selection:mode) {
                    Text("沿用全局").tag(0)
                    Text("自动分配").tag(1)
                    Text("自定义").tag(2)
                }.labelsHidden().frame(width:185,alignment:.trailing)
            }
            if mode.wrappedValue == 2 {
                Stepper("\(amount.wrappedValue) MiB",value:amount,in:1024...limit,step:512)
                    .monospacedDigit().fixedSize().frame(maxWidth:.infinity,alignment:.trailing)
            }
        }
    }

    private func openFolder() {
        guard scope.current(in:store),!store.preview,!store.locked else {return}
        let folder = store.folder(item.id)
        let info = try? folder.resourceValues(forKeys:[.isDirectoryKey,.isSymbolicLinkKey])
        guard info?.isDirectory == true,info?.isSymbolicLink == false,
              folder.resolvingSymlinksInPath().standardizedFileURL == folder.standardizedFileURL,
              NSWorkspace.shared.open(folder) else {
            store.failure = Message(text:"无法打开实例目录，请检查文件夹位置及访问权限。")
            return
        }
    }

    var body:some View {
        Surface(title:"") {
            HStack(spacing:14) {
                BlockIcon(asset:item.icon,size:48)
                VStack(alignment:.leading,spacing:5) {
                    Text(item.title).font(.system(size:18,weight:.semibold)).lineLimit(2)
                    if !item.subtitle.isEmpty {Text(item.subtitle).font(.system(size:13)).opacity(0.76)}
                }
                Spacer(minLength:2)
                FavoriteAction(item:item)
                IconAction(symbol:"folder",help:"打开实例目录",action:openFolder).disabled(store.locked)
            }
            if !item.ready {
                HStack {
                    Label(item.reason,systemImage:"exclamationmark.triangle").fixedSize(horizontal:false,vertical:true)
                    if item.needsJava {
                        Spacer(minLength:2)
                        Action(title:"配置 Java") {store.nav.push(.settings(.java))}
                    }
                }
            }
        }
        Surface(title:"独立启动设置") {
            java
            memory
            HStack {
                Spacer()
                Action(title:"恢复全局设置",symbol:"arrow.counterclockwise") {update {$0 = InstanceSettings()}}
                    .disabled(options == InstanceSettings())
            }
        }.disabled(store.locked)
        Surface(title:"文件管理") {
            Setting(title:"修复游戏文件",note:"校验并补全客户端、依赖库和游戏资源。") {
                Action(title:"修复文件",symbol:"wrench") {repair = scope}.disabled(!scope.canWrite(store))
            }
        }
        .alert("修复「\(item.title)」？",isPresented:Binding(get:{repair != nil},set:{if !$0 {repair = nil}}),presenting:repair) { target in
            Button("取消",role:.cancel) {}
            Button("修复文件") {
                guard target.canWrite(store) else {return}
                store.manage(.repair,item:item,extra:["acceptInstaller":item.installerRequired,
                             "java":store.settings.executable(item.id,in:store.root)])
            }
        } message:{ _ in Text(item.installerRequired
            ? "将下载、校验并运行 \(item.loader) 的官方 Java 安装器。仅在信任此来源时继续。保留存档和模组。"
            : "将从官方来源重新下载损坏或缺失的文件。工作台安装的实例会同时重建启动配置，存档和模组会保留。") }
    }
}

private struct InstanceFiles:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    let pane:InstancePane
    @State private var details:Details?
    @State private var failure:String?
    @State private var attempt = 0

    var body:some View {
        VStack(alignment:.leading,spacing:22) {
            if let details {
                if pane == .mods {
                    InstanceMods(item:item,scope:scope,mods:details.mods)
                } else {
                    InstanceWorlds(item:item,scope:scope,details:details)
                }
            } else if let failure {
                EmptyViewHint(symbol:"exclamationmark.triangle",title:"无法读取实例文件",note:failure)
                Action(title:"重试",symbol:"arrow.clockwise") {attempt += 1}
            } else {
                ProgressView("正在读取实例文件").controlSize(.small).frame(maxWidth:.infinity).padding(30)
            }
        }.task(id:attempt) {
            failure = nil
            if store.preview {details = Details(worlds:[],backups:[],mods:[]);return}
            do {
                let result:Details = try await Core.call(.inspect,scope.input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                details = result
            } catch {
                guard !Task.isCancelled,scope.current(in:store) else {return}
                failure = error.localizedDescription
            }
        }
    }
}

private func instanceBytes(_ size:Int64) -> String {
    ByteCountFormatter.string(fromByteCount:size,countStyle:.file)
}

private struct InstanceMods:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    let mods:[Details.Mod]
    @State private var check = 0
    @State private var checking = false
    @State private var result:Dependents?
    @State private var failure:String?

    var body:some View {
        let active = store.current?.id == item.id
        let moddable = item.loader.hasPrefix("Fabric") || item.installerRequired
        let unlocked = scope.canWrite(store) && !checking
        Surface(title:"") {
            HStack {
                Text("已启用 \(mods.filter(\.enabled).count) / \(mods.count)").fontWeight(.medium).monospacedDigit()
                Spacer()
                if checking {ProgressView().controlSize(.small)}
                Action(title:"检查依赖",symbol:"checklist") {check += 1}.disabled(!unlocked || mods.isEmpty)
                Action(title:"下载模组",symbol:"arrow.down.to.line") {
                    guard store.current?.id == item.id,scope.canWrite(store),moddable else {return}
                    store.nav.visit(.download(.mod))
                }.disabled(!unlocked || !active || !moddable)
            }
            if !moddable || !active {
                Text(!moddable ? "请先安装 Fabric、Forge 或 NeoForge。":"请先将此实例设为当前实例，再下载模组。")
                    .font(.system(size:12)).opacity(0.75)
            }
            if let failure {Label(failure,systemImage:"exclamationmark.triangle")}
            if let result {
                Divider()
                Text("已检查 \(result.count) 个启用的模组").fontWeight(.medium)
                if result.errors.isEmpty && result.warnings.isEmpty {
                    Label("未发现依赖问题",systemImage:"checkmark.circle")
                }
                ForEach(result.errors,id:\.self) {message in
                    Label(message,systemImage:"xmark.octagon.fill").textSelection(.enabled)
                }
                ForEach(result.warnings,id:\.self) {message in
                    Label(message,systemImage:"exclamationmark.triangle").textSelection(.enabled)
                }
            }
        }.task(id:check) {
            guard check > 0,scope.canWrite(store) else {return}
            checking = true
            result = nil
            failure = nil
            defer {checking = false}
            do {
                let report:Dependents = try await Core.call(.dependencies,scope.input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                result = report
            } catch {
                guard !Task.isCancelled,scope.current(in:store) else {return}
                failure = error.localizedDescription
            }
        }
        if mods.isEmpty {
            EmptyViewHint(symbol:"puzzlepiece.extension",title:"没有模组",note:"此实例的 mods 文件夹中没有模组文件。")
        } else {
            LazyVStack(spacing:2) {
                ForEach(mods) { mod in
                    HoverRow {
                        Image(systemName:mod.enabled ? "puzzlepiece.extension.fill":"puzzlepiece.extension")
                            .font(.system(size:19)).frame(width:26).opacity(mod.enabled ? 1:0.55)
                        VStack(alignment:.leading,spacing:4) {
                            Text(mod.id).lineLimit(1).truncationMode(.middle).help(mod.id)
                            Text((mod.enabled ? "已启用":"已停用")+" · "+instanceBytes(mod.size))
                                .font(.system(size:12)).opacity(0.74)
                        }.frame(maxWidth:.infinity,alignment:.leading)
                        Action(title:mod.enabled ? "停用":"启用") {
                            guard scope.canWrite(store) else {return}
                            store.manage(.toggle,item:item,extra:["file":mod.id,"size":mod.size,"stamp":mod.stamp])
                        }.disabled(!unlocked).accessibilityHint(mod.id)
                    }
                }
            }.padding(6).frosted()
        }
    }
}

private struct InstanceWorlds:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    let details:Details
    @State private var restore:Details.Point?

    var body:some View {
        Surface(title:"世界（\(details.worlds.count)）") {
            if details.worlds.isEmpty {Text("此实例中还没有单人世界。").opacity(0.75)}
            LazyVStack(spacing:4) {
                ForEach(details.worlds) { world in
                    HoverRow {
                        Image(systemName:"globe.asia.australia").font(.system(size:22))
                        VStack(alignment:.leading,spacing:5) {
                            Text(world.name).font(.system(size:15,weight:.medium)).lineLimit(1).help(world.id)
                            let summary = [world.version,world.played].filter{!$0.isEmpty}.joined(separator:" · ")
                            if !summary.isEmpty {Text(summary).font(.system(size:12)).opacity(0.78)}
                            if !world.seed.isEmpty {
                                Text("种子  "+world.seed).monospacedDigit().font(.system(size:12))
                                    .textSelection(.enabled).opacity(0.78)
                            }
                        }.padding(.vertical,8).frame(maxWidth:.infinity,alignment:.leading)
                        Action(title:"备份",symbol:"tray.and.arrow.down") {
                            guard scope.canWrite(store) else {return}
                            store.manage(.backup,item:item,extra:["world":world.id])
                        }.disabled(!scope.canWrite(store)).accessibilityHint(world.name)
                    }
                }
            }
        }
        Surface(title:"备份（\(details.backups.count)）") {
            if details.backups.isEmpty {Text("备份世界后，可在这里恢复副本。").opacity(0.75)}
            LazyVStack(spacing:4) {
                ForEach(details.backups) { point in
                    HoverRow {
                        Image(systemName:"clock.arrow.circlepath").font(.system(size:21))
                        VStack(alignment:.leading,spacing:5) {
                            Text(point.name).fontWeight(.medium).lineLimit(1).help(point.name)
                            Text("\(point.created) · \(instanceBytes(point.size))").font(.system(size:12)).opacity(0.76)
                        }.frame(maxWidth:.infinity,alignment:.leading)
                        Action(title:"恢复为新世界") {restore = point}.disabled(!scope.canWrite(store))
                    }
                }
            }
        }
        .alert("恢复为新世界？",isPresented:Binding(get:{restore != nil},set:{if !$0 {restore = nil}}),presenting:restore) { point in
            Button("取消",role:.cancel) {}
            Button("创建新世界") {
                guard scope.canWrite(store) else {return}
                store.manage(.restore,item:item,extra:["point":point.id])
            }
        } message:{ point in
            Text("将从「\(point.name)」在 \(point.created) 的备份创建一个独立副本。已有世界会保留。")
        }
    }
}
