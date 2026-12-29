// SPDX-License-Identifier: MPL-2.0
import SwiftUI

// The tool's preferred instance is local to the page. Browsing saves and
// schematics must not replace the workbench's launch selection.
struct MoreResources:View {
    @EnvironmentObject private var store:WorkbenchStore
    let worlds:Bool

    var body:some View {
        ResourceWorkspace(worlds:worlds)
            .id(store.settings.directoryKey(store.root) + (worlds ? "/worlds":"/schematics"))
    }
}

private struct ResourceWorkspace:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var preferred = ""
    let worlds:Bool

    private var item:Instance? {
        store.scan.instances.first {$0.id == preferred} ?? store.current ?? store.scan.instances.first
    }
    private var title:String {worlds ? "种子探索器":"投影管理"}
    private var path:String {
        if let item {
            return store.gameFolder(item.id).appendingPathComponent(worlds ? "saves":"schematics").path
        }
        return store.scanning ? "正在读取实例……":"当前没有可用的游戏实例。"
    }

    private var displayPath:String {
        if let item,store.settings.gameRoot.isEmpty {
            return (store.isShared(item.id) ? "Minecraft/" : "Minecraft/versions/\(item.id)/") + (worlds ? "saves":"schematics")
        }
        return path
    }
    private var identity:some View {
        HStack(spacing:16) {
            LauncherGlyph(symbol:worlds ? "globe.asia.australia":"cube.transparent",size:24)
                .frame(width:52,height:52).background(style.ink.opacity(0.18),in:Circle())
                .overlay(Circle().strokeBorder(style.ink.opacity(0.35)))
            VStack(alignment:.leading,spacing:4) {
                Text(NativeText.localized(title)).font(.system(size:20,weight:.semibold)).fixedSize()
                Text(displayPath).font(.system(size:12.5)).opacity(0.84).lineLimit(1)
                    .truncationMode(.middle).help(path).textSelection(.enabled)
            }.frame(maxWidth:.infinity,alignment:.leading)
        }
    }
    private var actions:some View {
        HStack(spacing:8) {
            SettingsInstancePicker(title:worlds ? "选择存档所属实例":"选择投影所属实例",
                selection:Binding(get:{item?.id ?? ""},set:{preferred = $0}),instances:store.scan.instances)
                .disabled(store.scan.instances.isEmpty || store.scanning || store.locked)
            Action(title:"刷新") {store.refresh()}.disabled(store.scanning || store.locked || store.preview)
        }.fixedSize()
    }
    private var header:some View {
        ViewThatFits(in:.horizontal) {
            HStack(spacing:16) {identity.frame(minWidth:180,idealWidth:230,maxWidth:.infinity);actions}
            VStack(alignment:.leading,spacing:12) {identity;actions}
        }.frame(maxWidth:.infinity,alignment:.leading).padding(.horizontal,22).padding(.vertical,20)
            .background(LinearGradient(colors:[style.ink.opacity(0.13),.clear],startPoint:.topLeading,endPoint:.bottomTrailing),
                        in:RoundedRectangle(cornerRadius:16))
            .frosted(radius:16)
    }

    var body:some View {
        StackPage {
            VStack(alignment:.leading,spacing:14) {
                header
                if worlds {SeedLauncher()}
                if let error = store.rootError {
                    Setting(title:"游戏目录不可用",note:error) {
                        Action(title:"检查目录"){store.nav.push(.settings(.storage))}
                    }.padding(16).frosted()
                } else if let item {
                    if worlds {
                        let scope = InstanceRevision(root:store.root.path,volume:store.settings.gameVolume ?? "",
                                                     id:item.id,revision:store.revision,shared:store.isShared(item.id))
                        SavedWorldExplorer(scope:scope).id(scope)
                    } else {
                        LocalContent(item:item,pane:.schematics)
                    }
                } else if !store.scanning {
                    EmptyViewHint(symbol:"cube",title:"没有可用实例",note:"选择已有的 Minecraft 文件夹，或下载游戏后再试。")
                    HStack {
                        Action(title:"选择实例",symbol:"square.grid.2x2"){store.nav.push(.library)}
                        Action(title:"下载游戏",symbol:"arrow.down.to.line",prominent:true){store.nav.visit(.download(.game))}
                    }.frame(maxWidth:.infinity)
                }
            }
        }.onAppear {if preferred.isEmpty {preferred = item?.id ?? ""}}
    }
}

private struct SavedWorldExplorer:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var saves:[Details.World]?
    @State private var selectedWorld:Details.World?
    @State private var explorer:ExplorerInput?
    @State private var query = ""
    @State private var failure:String?
    @State private var reload = 0
    let scope:InstanceRevision

    private func copySeed(_ world:Details.World) {
        guard !world.seed.isEmpty,scope.current(in:store) else {return}
        copyText(world.seed)
        store.show("已复制「\(world.name)」的世界种子")
    }
    private func worldRow(_ world:Details.World) -> some View {
        InstanceFileRow {
            BlockIcon(asset:"Grass",size:38)
            VStack(alignment:.leading,spacing:5) {
                HStack(spacing:6) {
                    Text(world.name).font(.system(size:15,weight:.semibold)).lineLimit(1).help(world.id)
                    if !world.version.isEmpty {InstanceChip(title:world.version)}
                }
                Text(world.seed.isEmpty ? NativeText.localized("未读取到种子"):NativeText.localized("种子  ")+world.seed)
                    .font(.system(size:13,design:.monospaced)).textSelection(.enabled)
                let details = [world.name == world.id ? "":world.id,world.played]
                    .filter{!$0.isEmpty}.joined(separator:" · ")
                if !details.isEmpty {
                    Text(details).font(.system(size:12)).opacity(0.8).lineLimit(1).truncationMode(.middle)
                }
            }.frame(maxWidth:.infinity,alignment:.leading)
            IconAction(symbol:"info.circle",help:"存档详情"){selectedWorld = world}
            Action(title:"查看地图",symbol:"map") {
                explorer=ExplorerInput(scope:scope,world:world,storage:store.storage.directory)
            }.disabled(store.preview || !scope.current(in:store))
            Action(title:"复制种子",symbol:"doc.on.doc"){copySeed(world)}
                .disabled(world.seed.isEmpty).accessibilityHint(world.name)
        }.padding(.vertical,5)
    }

    @ViewBuilder private func list(_ worlds:[Details.World]) -> some View {
        let term = query.trimmingCharacters(in:.whitespacesAndNewlines)
        let matching = worlds.filter {world in
            term.isEmpty || [world.name,world.id,world.version,world.seed].contains {$0.localizedCaseInsensitiveContains(term)}
        }
        HStack(spacing:8) {
            LocalSearch(query:$query,prompt:"搜索存档、版本或种子"){reload += 1}
            Action(title:"管理存档",symbol:"globe.asia.australia"){store.nav.push(.instance(scope.id,.worlds))}
        }.padding(.vertical,6).padding(.horizontal,9).frosted(radius:10)
        if worlds.isEmpty {
            EmptyViewHint(symbol:"globe.asia.australia",title:"还没有存档",note:"在所选实例中创建并保存世界后，可以在这里查看种子。")
        } else {
            VStack(alignment:.leading,spacing:4) {
                HStack {
                    Text("本地存档").font(.system(size:15,weight:.semibold))
                    Spacer()
                    InstanceChip(title:String(matching.count))
                }.padding(.horizontal,8).padding(.vertical,6)
                if matching.isEmpty {Text("没有匹配的存档").padding(8)}
                LazyVStack(spacing:0) {
                    ForEach(matching) {world in
                        if matching.first?.id != world.id {Divider().padding(.leading,58)}
                        worldRow(world)
                    }
                }
            }.padding(10).frosted()
        }
    }

    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            if let saves {list(saves)}
            else if let failure {
                Setting(title:"无法读取存档",note:failure) {Action(title:"重试"){reload += 1}}
                    .padding(16).frosted()
            } else {ProgressView("正在读取存档…").controlSize(.small).frame(maxWidth:.infinity)}
        }.sheet(item:$explorer) {source in WorldExplorerSheet(source:source)}
        .popover(item:$selectedWorld) {world in
            VStack(alignment:.leading,spacing:12) {
                Text(world.name).font(.headline).lineLimit(2)
                ScrollView {WorldDetailContent(world:world)}
            }.padding(16).frame(width:390,height:370)
        }.task(id:reload) {
            selectedWorld = nil
            failure = nil
            saves = nil
            if store.preview {saves = [];return}
            do {
                let data:Details = try await Core.call(.inspect,scope.input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                saves = data.worlds
            } catch {
                if !Task.isCancelled && scope.current(in:store) {failure = error.localizedDescription}
            }
        }
    }
}
