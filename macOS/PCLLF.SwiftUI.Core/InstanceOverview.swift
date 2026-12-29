// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

private struct InstanceStats:Decodable {
    let mods, packs, shaders, saves, screenshots:Int?
    func count(_ pane:InstancePane) -> Int? {
        switch pane {
        case .mods:return mods
        case .packs:return packs
        case .shaders:return shaders
        case .worlds:return saves
        case .screenshots:return screenshots
        default:return nil
        }
    }
}

private struct InstanceTileButton:View {
    @Environment(\.workbench) private var style
    @State private var hovering = false
    let title:String
    let icon:String
    var number:String?
    let invoke:()->Void
    private var caption:String {
        if NativeText.active == "en" {
            if title == InstancePane.packs.rawValue {return "Packs"}
            if title == "Mod" {return "Mods"}
        }
        return NativeText.localized(title)
    }
    var body:some View {
        Button(action:invoke) {
            if let number {
                VStack(alignment:.leading,spacing:2) {
                    Text(number).font(.system(size:22,weight:.semibold)).monospacedDigit()
                    HStack(spacing:6) {
                        LauncherGlyph(symbol:icon,size:14)
                        Text(verbatim:caption).font(.system(size:12)).lineLimit(2).minimumScaleFactor(0.8)
                    }.opacity(0.84)
                }.padding(.horizontal,8).frame(maxWidth:.infinity,minHeight:72,alignment:.leading)
                    .background(style.ink.opacity(hovering ? 0.16:0.07),in:RoundedRectangle(cornerRadius:8))
                    .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
            } else {
                VStack(spacing:8) {
                    LauncherGlyph(symbol:icon,size:20)
                    Text(NativeText.localized(title)).font(.system(size:12.5)).multilineTextAlignment(.center).lineLimit(2).minimumScaleFactor(0.8)
                }.frame(maxWidth:.infinity,minHeight:78).frosted(radius:8)
                    .overlay(RoundedRectangle(cornerRadius:8).fill(style.ink.opacity(hovering ? 0.09:0)).allowsHitTesting(false))
            }
        }.buttonStyle(Feedback()).accessibilityLabel(NativeText.localized(title))
            .help(NativeText.localized("打开 ")+NativeText.localized(title)).onHover {hovering = $0}.animation(style.fade,value:hovering)
    }
}

struct InstanceOverview:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var repair:InstanceRevision?
    @State private var pending:InstanceLocation?
    @State private var stats:InstanceStats?
    @State private var editingNote = false
    @State private var note = ""
    let item:Instance
    let scope:InstanceRevision
    private var options:InstanceSettings {store.settings.overrides[store.key(item.id)] ?? InstanceSettings()}

    private func edit(_ property:WritableKeyPath<InstanceSettings,String?>,default fallback:String = "") -> Binding<String> {
        Binding(get:{options[keyPath:property] ?? fallback},set:{value in
            guard scope.canWrite(store) else {return}
            var updated = options
            updated[keyPath:property] = value == fallback ? nil:value
            store.settings.overrides[store.key(item.id)] = updated == InstanceSettings() ? nil:updated
        })
    }
    private var header:some View {
        VStack(alignment:.leading,spacing:20) {
            HStack(spacing:18) {
                InstanceIcon(item:item,size:56).clipShape(RoundedRectangle(cornerRadius:12))
                VStack(alignment:.leading,spacing:8) {
                    Text(item.id).font(.system(size:20,weight:.semibold)).lineLimit(2)
                    if let text = options.note {Text(text).font(.system(size:13)).lineLimit(2).opacity(0.85)}
                    HStack(spacing:6) {
                        if !item.version.isEmpty {
                            InstanceChip(title:NativeText.localized(item.icon == "CommandBlock" ? "快照版 ":"正式版 ")+item.version)
                        }
                        if !item.loader.isEmpty && item.loader != "原版" {
                            InstanceChip(title:item.loader,dot:item.loaderDot)
                        }
                    }
                }
            }.frame(minHeight:64)
            HStack(spacing:10) {
                ForEach([InstancePane.mods,.packs,.shaders,.worlds,.screenshots]) {pane in
                    InstanceTileButton(title:pane == .mods ? "Mod":pane.rawValue,icon:pane.icon,
                                       number:stats?.count(pane).map(String.init) ?? "—") {
                        store.nav.replace(.instance(item.id,pane))
                    }
                }
            }
            if !item.ready {
                HStack {
                    Text(NativeText.message(item.reason)).fixedSize(horizontal:false,vertical:true)
                    Spacer(minLength:4)
                    if item.needsJava {
                        Action(title:"配置 Java"){store.nav.replace(.instance(item.id,.java))}
                    }
                }
            }
        }.padding(.horizontal,22).padding(.vertical,20).frosted(radius:16)
            .task(id:scope) {
                stats = nil
                guard !store.preview else {return}
                let result:InstanceStats? = try? await Core.call(.instanceStats,scope.input)
                if !Task.isCancelled && scope.current(in:store) {stats = result}
            }
    }

    private var shortcuts:some View {
        VStack(alignment:.leading,spacing:8) {
            Text("快捷方式").font(.system(size:15,weight:.semibold))
                .padding(.horizontal,10).padding(.vertical,3).background {CaptionFrost()}
            HStack(spacing:10) {
                InstanceTileButton(title:"版本文件夹",icon:"folder") {InstanceLocation.open(item,in:store)}
                InstanceTileButton(title:"存档文件夹",icon:InstancePane.worlds.icon) {InstanceLocation.open(item,in:store,child:"saves")}
                InstanceTileButton(title:"Mod 文件夹",icon:InstancePane.mods.icon) {InstanceLocation.open(item,in:store,child:"mods")}
                InstanceTileButton(title:"截图文件夹",icon:InstancePane.screenshots.icon) {InstanceLocation.open(item,in:store,child:"screenshots")}
            }.disabled(!scope.canWrite(store))
        }
    }
    private var personalization:some View {
        SettingsGroup(title:"个性化") {
            SettingsRow(title:"图标",note:"在版本列表和主页上显示的图标。") {
                InstanceIconPicker(scope:scope,value:edit(\.icon))
            }
            Divider()
            SettingsRow(title:"分类",note:"版本在列表中归入哪一组，也可以隐藏它。") {
                GlassChoice(title:"分类",selection:edit(\.category),values:["","隐藏的版本","可安装 Mod","常规版本","不常用版本","愚人节版本"]) {
                    $0.isEmpty ? "自动":$0 == "隐藏的版本" ? "从版本列表中隐藏":$0
                }
            }
            Divider()
            SettingsRow(title:"名称与描述",note:item.id,verbatimNote:true) {
                InstanceRelocation(scope:scope,moving:false)
                Action(title:"修改描述") {note = options.note ?? "";editingNote = true}
                Action(title:store.isFavorite(item) ? "取消收藏":"加入收藏夹"){store.toggleFavorite(item)}
            }
        }.disabled(!scope.current(in:store) || store.locked || store.scanning)
            .alert("修改描述",isPresented:$editingNote) {
                TextField("版本描述",text:$note)
                Button("取消",role:.cancel){}
                Button("确定") {edit(\.note).wrappedValue = String(note.trimmingCharacters(in:.whitespacesAndNewlines).prefix(180))}
            }
    }
    var body:some View {
        header
        shortcuts
        personalization
        SettingsGroup(title:"管理") {
            SettingsRow(title:"补全文件",note:"校验依赖文件，重新下载缺失或损坏的文件和资源索引。") {
                Action(title:"开始补全") {repair = scope}.disabled(!scope.canWrite(store))
            }
            Divider()
            SettingsRow(title:"导出启动脚本",note:"生成可独立运行的本机试玩脚本。需要保留 Java 和游戏文件，脚本不含登录信息。") {
                Action(title:"导出…",symbol:"square.and.arrow.up"){store.exportLaunchScript(item,scope:scope)}
                    .disabled(!item.ready || !scope.canWrite(store))
            }
            Divider()
            SettingsRow(title:"移动实例",note:scope.shared ? "请先在版本独立设置中启用隔离。":"将实例、存档和还原记录移到其他游戏目录。原版本会另行保留。") {
                InstanceRelocation(scope:scope,moving:true)
            }
        }.alert("修复「\(item.title)」？",isPresented:Binding(get:{repair != nil},set:{if !$0 {repair = nil}}),presenting:repair) {target in
            Button("取消",role:.cancel) {}
            Button("修复文件") {
                guard target.canWrite(store) else {return}
                store.manage(.repair,item:item,extra:["acceptInstaller":item.installerRequired,"acceptLegacy":LegacyVersion.java8(item.version),
                             "java":store.settings.executable(item.id,in:store.root)])
            }
        } message:{ _ in Text(LegacyVersion.java8(item.version) ? NativeText.localized(LegacyVersion.consent)+NativeText.localized("。存档和模组会保留。") :
            item.needsOptiFine == true ? NativeText.localized("将校验 OptiFabric 并补全 OptiFine 模组。存档和其他模组会保留。") :item.installerRequired
            ? NativeText.format("将下载、校验并运行 {0} 的官方 Java 安装器。仅在信任此来源时继续。保留存档和模组。",item.loader)
            : NativeText.localized("将从官方来源重新下载损坏或缺失的文件。工作台安装的实例会同时重建启动配置，存档和模组会保留。")) }
        SettingsGroup(title:"危险操作") {
            SettingsRow(title:"删除版本",note:scope.shared ? "移除版本文件夹及其内容。共享目录中的存档、Mod 和设置会保留。" :
                        "将版本文件夹移到废纸篓，其中的存档、Mod 和设置会一并移除。") {
                Action(title:"删除",tone:.danger) {
                    do {pending = try InstanceLocation(item,store:store)}
                    catch {store.failure = Message(text:error.localizedDescription)}
                }.foregroundStyle(.red).disabled(!scope.canWrite(store))
            }
        }.confirmInstanceRemoval($pending)
    }
}

struct InstanceLaunchPreferences:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let pane:InstancePane
    let scope:InstanceRevision
    private var key:String {store.key(item.id)}
    private var options:InstanceSettings {store.settings.overrides[key] ?? InstanceSettings()}

    private func update(_ edit:(inout InstanceSettings)->Void) {
        guard scope.canWrite(store) else {return}
        var value = options
        edit(&value)
        guard value != options else {return}
        let updatingJava = value.java != options.java
        store.settings.overrides[key] = value == InstanceSettings() ? nil:value
        if updatingJava {store.refresh()}
    }

    @ViewBuilder private var java:some View {
        let selected = store.settings.executable(item.id,in:store.root)
        let known = store.scan.runtimes.filter(\.native)
        let explicit = options.java ?? ""
        let paths = known.map(\.path) + (!explicit.isEmpty && !known.contains(where:{$0.path == explicit}) ? [explicit]:[])
        let choice = Binding<String>(get:{options.java ?? "inherit"},set:{new in update {$0.java = new == "inherit" ? nil:new}})
        SettingsGroup(title:"这个实例使用哪个 Java") {
            SettingsRow(title:"使用的 Java",note:"选择方式只影响当前实例。") {
                SettingsEntryList(title:"使用的 Java",selection:choice,entries:["inherit",""] + paths) {path in
                    if path == "inherit" {return NativeText.localized("沿用全局")}
                    if path.isEmpty {return NativeText.localized("自动选择")}
                    if let match = known.first(where:{$0.path == path}) {return "Java \(match.version) · \(match.path)"}
                    return NativeText.localized("指定的 Java 不可用")
                }
            }
            if !selected.isEmpty {
                Divider()
                Text(selected).textSelection(.enabled).lineLimit(3).truncationMode(.middle)
                    .font(.system(size:12)).padding(.vertical,12).opacity(0.78)
            }
            if item.needsJava {Text(NativeText.message(item.reason)).padding(.bottom,10).fixedSize(horizontal:false,vertical:true)}
        }.disabled(!scope.canWrite(store))
        SettingsGroup(title:"运行环境") {
            SettingsRow(title:"本机 Java",note:"查看已安装的 Java，导入或下载新的发行版。") {
                Action(title:"管理本机 Java"){store.nav.push(.settings(.java))}
            }
        }
    }

    private var memory:some View {
        SettingsMemory(configured:Binding(get:{options.memory},set:{new in update {$0.memory = new}}),
                       inherited:store.settings.memory).disabled(!scope.canWrite(store))
    }

    var body:some View {
        if pane == .java {java}
        else {
            SettingsGroup(title:"启动选项") {
                InstanceIsolationRow(scope:scope)
                Divider()
                SettingsRow(title:"Java",note:options.java == nil ? "沿用全局设置":options.java?.isEmpty == true ? "自动选择":"指定 Java") {
                    Action(title:"管理 Java"){store.nav.replace(.instance(item.id,.java))}
                }
                Divider()
                SettingsRow(title:"恢复全局设置",note:"移除该实例的内存和 Java 配置。") {
                    Action(title:"恢复全局设置") {update {$0.memory = nil;$0.java = nil}}
                        .disabled(!scope.canWrite(store) || options.memory == nil && options.java == nil)
                }
            }
            memory
            LaunchEditor(item:item)
            HStack {
                Spacer()
                Action(title:"全局设置",symbol:"arrow.right"){store.nav.push(.settings(.launch))}
                Spacer()
            }
        }
    }
}
