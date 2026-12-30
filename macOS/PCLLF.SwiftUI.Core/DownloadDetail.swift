// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct ResourceForm:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let project:Project
    var packFilter = PackFilter()
    @State private var editing = false
    @State private var draft = ""
    @State private var translated:String?
    @State private var stale = false
    @State private var translating = false
    @State private var shown = false
    @State private var translationFailed = false
    @State private var starVersions:[ResourceRelease]?
    @State private var selectedVersion:String?
    @State private var stars = false
    @State private var switched = false
    @State private var additionalTypes:[String]?
    private var effective:Project {
        var source = project
        if additionalTypes?.count == 2 {source.kinds = additionalTypes}
        return switched && source.otherKind != nil ? source.asType(source.otherKind!):source
    }
    private var note:String? {store.settings.resourceNotes?[project.id]}

    private func field(_ title:String,_ value:String) -> some View {
        HStack(alignment:.firstTextBaseline,spacing:0) {
            Text(title).opacity(0.76).frame(width:84,alignment:.leading)
            Text(value).textSelection(.enabled).lineLimit(3)
        }.font(.system(size:13))
    }

    private func save(_ text:String) {
        var notes = store.settings.resourceNotes ?? [:]
        let value = text.trimmingCharacters(in:.whitespacesAndNewlines)
        notes[project.id] = value.isEmpty ? nil:value
        store.settings.resourceNotes = notes
        editing = false
    }

    private func translate() {
        if translated != nil {withAnimation(style.spring){shown.toggle()};return}
        struct Translation:Decodable {let text:String?;let current:Bool}
        translating = true
        Task {
            defer {translating = false}
            do {
                let reply:Translation = try await Core.call(.resourceIndex,["action":"translate","root":try store.cacheRoot().path,
                    "project":project.id,"summary":project.summary])
                translated = reply.text
                shown = true
                stale = !reply.current
                translationFailed = reply.text == nil
            } catch {translationFailed = true}
        }
    }

    @ViewBuilder private var translation:some View {
        HStack {
            Action(title:translating ? "正在翻译…":translated == nil ? "翻译简介":shown ? "收起译文":"显示译文",
                   symbol:"character.book.closed",run:translate).disabled(translating || store.preview)
            if translationFailed {Text("MCIM 暂无可用译文").font(.caption).opacity(0.8)}
        }
        if let translated,shown {
            VStack(alignment:.leading,spacing:5) {
                Text("中文译文 · MCIM").font(.caption).opacity(0.8)
                Text(translated).font(.system(size:13)).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                if stale {Text("译文基于较早的简介，请以当前原文为准。").font(.caption).foregroundStyle(.orange)}
            }.padding(.leading,12).overlay(alignment:.leading){style.ink.frame(width:2)}
        }
    }

    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            VStack(alignment:.leading,spacing:10) {
                HStack(spacing:12) {
                    ProjectMark(project:project)
                    DownloadCaption(title:project.title,info:[project.author,project.rangeLabel,project.platformTitle].filter{!$0.isEmpty}.joined(separator:" · "))
                    ProjectHeart(project:project)
                }.frame(height:52)
                LazyVGrid(columns:[GridItem(.adaptive(minimum:138,maximum:190),spacing:8)],alignment:.leading,spacing:8) {
                    if let url = project.webURL {
                        Action(title:"转到 "+project.platformTitle){NSWorkspace.shared.open(url)}.disabled(store.preview)
                    }
                    if effective.category == .mod {
                        Action(title:"模组星图",symbol:"point.3.connected.trianglepath.dotted"){stars = true}
                            .disabled(starVersions?.isEmpty != false)
                    }
                    if let url = project.wikiURL {
                        Action(title:"转到 MC 百科"){NSWorkspace.shared.open(url)}.disabled(store.preview)
                    }
                    if let other = project.alternateID {
                        Action(title:other.hasPrefix("cf:") ? "查看 CurseForge":"查看 Modrinth") {
                            store.openCatalogProject(other)
                        }.disabled(store.preview)
                    }
                    Action(title:"复制名称"){copyText(project.title);store.show("已复制资源名称")}
                    Action(title:note == nil ? "添加备注":"编辑备注"){draft = note ?? "";editing = true}
                }
                if !project.summary.isEmpty {
                    Text(project.summary).font(.system(size:13)).lineSpacing(4)
                        .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
                    translation
                }
                if !project.rangeLabel.isEmpty {field("支持版本",project.rangeLabel)}
                if !project.loaderLabel.isEmpty {field("加载器",project.loaderLabel)}
                field("来源",project.platformTitle)
                field("下载次数",project.downloads.formatted())
                if let date = project.updated {field("更新时间",String(date.prefix(10)))}
                if let tags = project.tags,!tags.isEmpty {
                    HStack(spacing:0) {
                        Text("标签").opacity(0.76).frame(width:84,alignment:.leading)
                        ScrollView(.horizontal,showsIndicators:false) {
                            HStack(spacing:6) {ForEach(tags,id:\.self) {tag in
                                Text(project.tagName(tag)).font(.system(size:12)).padding(.horizontal,8).padding(.vertical,4)
                                    .background(style.selection,in:Capsule())
                            }}
                        }
                    }
                }
            }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
            if editing {
                VStack(alignment:.leading,spacing:12) {
                    Text("备注").font(.system(size:15,weight:.semibold))
                    TextEditor(text:$draft).scrollContentBackground(.hidden).padding(8)
                        .frame(height:82).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                    Text("备注只保存在本机，会显示在详情页和收藏列表里。").font(.caption).opacity(0.8)
                    HStack {
                        Action(title:"保存",prominent:true){save(draft)}.disabled(draft.count > 2000)
                        Action(title:"取消"){editing = false}
                        Spacer()
                        Text("\(draft.count) / 2000").font(.caption)
                    }
                }.padding(20).frosted(radius:14)
            } else if let note {
                HStack {
                    Text(note).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                    Spacer()
                    Action(title:"删除",tone:.danger){save("")}
                }.padding(20).frosted(radius:14)
            }
            if project.isCurseForge && (project.kind == "modpack" || project.kind == "map") {CurseArchiveView(project:project,filter:packFilter)}
            else if project.category == .modpack {ModpackContent(project:project,packFilter:packFilter)}
            else {
                if let alternative = effective.otherKind {
                    HStack {
                        Text(NativeText.format("以下是这个项目的{0}版本。",NativeText.localized(effective.category!.rawValue)))
                            .font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
                        Spacer()
                        Action(title:NativeText.format("查看{0}版本",NativeText.localized(alternative.rawValue)),symbol:"arrow.left.arrow.right") {
                            withAnimation(style.spring) {starVersions = nil;selectedVersion = nil;switched.toggle()}
                        }
                    }.padding(14).frosted()
                }
                ResourceVersions(project:effective,options:$starVersions,selected:$selectedVersion,additionalTypes:$additionalTypes)
                    .id(effective.kind)
            }
        }.animation(style.spring,value:editing)
            .sheet(isPresented:$stars) {
                ResourceStarSheet(project:effective,versions:starVersions ?? [],initial:selectedVersion)
            }
    }
}

struct ResourceRelease:Identifiable,Decodable {
    struct Requirement:Decodable {
        let project,revision,file:String?
    }
    let id,number,channel:String
    let games,loaders:[String]
    let date:String
    let size:Int64
    let required:[Requirement]
    let file:String
    var sha512:String?
    var sha1:String?
    var label:String {channel == "release" ? "正式版":channel == "beta" ? "测试版":"预览版"}
    func matches(version:String,loader:String,channel:String)->Bool {
        (version.isEmpty || games.contains(version)) && (loader.isEmpty || loaders.contains(loader)) &&
        (channel.isEmpty || self.channel == channel)
    }
    static func compatibleLoader(_ item:Instance,kind:ContentType?)->String {
        switch kind {
        case .datapack:return "datapack"
        case .shader:return "iris"
        case .pack:return "minecraft"
        default:return item.loader.components(separatedBy:" ").first?.lowercased() ?? ""
        }
    }
    func matches(_ item:Instance,kind:ContentType?)->Bool {
        matches(version:item.version,loader:Self.compatibleLoader(item,kind:kind),channel:"")
    }
}

private struct ResourceVersions:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let project:Project
    @State private var target = ""
    @State private var game = ""
    @State private var loader = ""
    @State private var channel = ""
    @Binding var options:[ResourceRelease]?
    @Binding var selected:String?
    @Binding var additionalTypes:[String]?
    @State private var expanded = Set<String>()
    private var choices:[Instance] {
        store.scan.instances.filter {item in
            guard item.ready || item.needsJava,!item.version.isEmpty else {return false}
            return item.loader.hasPrefix("Forge") || item.loader.hasPrefix("NeoForge") || item.loader.hasPrefix("Fabric ") ||
                ((project.category == .pack || project.category == .datapack) && (item.loader == "原版" || item.loader.hasPrefix("OptiFine")))
        }
    }
    private var destination:Instance? {choices.first{$0.id == target}}
    private var games:[String] {
        let versions = Set((options ?? []).flatMap(\.games)).union([game]).union(project.gameVersions ?? [])
        return [""]+versions.filter{!$0.isEmpty}.sorted{$0.localizedStandardCompare($1) == .orderedDescending}
    }
    private var loaders:[String] {
        [""]+Set((options ?? []).flatMap(\.loaders)).union([loader]).filter{!$0.isEmpty}.sorted()
    }
    private var filter:some View {
        VStack(alignment:.leading,spacing:12) {
            ResourceRadios(label:"游戏版本",value:$game,options:games,title:{$0.isEmpty ? "全部版本":$0})
            if loaders.count > 2 || project.category == .mod {
                ResourceRadios(label:"加载器",value:$loader,options:loaders,title:{key in
                    Loader.allCases.first{$0.key == key}?.rawValue ?? (key.isEmpty ? "全部加载器":key.capitalized)
                })
            }
            HStack {
                ResourceRadios(label:"发布类型",value:$channel,options:["","release","beta","alpha"],
                               title:{["":"全部类型","release":"正式版","beta":"测试版","alpha":"预览版"][$0] ?? $0})
                Action(title:"重置条件"){game = "";loader = "";channel = ""}
            }
            Divider()
            if choices.isEmpty {
                Setting(title:"暂时没有可安装的实例",note:"仍可浏览版本或另存为文件。") {
                    Action(title:"下载游戏"){store.nav.push(.download(.game))}
                }
            } else {
                HStack(spacing:8) {
                    Text("安装到").frame(width:76,alignment:.leading)
                    DownloadChoice(label:"目标实例",value:$target,options:[""]+choices.map(\.id),title:{id in
                        guard let item = choices.first(where:{$0.id == id}) else {return "仅浏览版本"}
                        return item.id+" · "+item.subtitle
                    })
                }
            }
        }.padding(20).frosted(radius:14)
    }

    private func setTarget(_ item:Instance?) {
        game = item?.version ?? ""
        loader = item.map{ResourceRelease.compatibleLoader($0,kind:project.category)} ?? ""
        channel = ""
        selected = nil
    }

    @ViewBuilder private func rows(_ all:[ResourceRelease])->some View {
        let visible = all.filter{$0.matches(version:game,loader:loader,channel:channel)}
        let grouped = Dictionary(grouping:visible){game.isEmpty ? $0.games.last ?? "其他":game}
        let keys = grouped.keys.sorted{$0.localizedStandardCompare($1) == .orderedDescending}
        if keys.isEmpty {
            EmptyViewHint(symbol:"cube",title:"没有符合条件的版本",note:"请尝试其他游戏版本和加载器组合。")
            Action(title:"显示全部版本"){target = "";setTarget(nil)}
        } else {
            ForEach(keys,id:\.self) {key in
                let versions = grouped[key] ?? []
                let open = Binding<Bool>(get:{!expanded.contains(key) && (key == keys.first || expanded.contains("+"+key))},set:{value in
                    if value {expanded.remove(key);expanded.insert("+"+key)}
                    else {expanded.insert(key);expanded.remove("+"+key)}
                })
                DownloadGroup(title:"Minecraft "+key,expanded:open,badge:String(versions.count)) {
                    LazyVStack(spacing:0) {
                        ForEach(versions) {version in
                            let chosen = selected == version.id
                            ResourceVersionRow(project:project,version:version,chosen:chosen) {
                                withAnimation(style.spring){selected = chosen ? nil:version.id}
                            }
                            if chosen {
                                ResourceInstall(project:project,item:destination,version:version)
                                    .id(version.id+"#"+target)
                                    .transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
                            }
                        }
                    }
                }
            }
        }
    }

    var body:some View {
        ReleaseFeed(project:project,game:game,versions:$options,types:$additionalTypes) {list in
            filter
            rows(list)
        }
        .onAppear {if let current=store.current,choices.contains(current) {target=current.id;setTarget(current)}}
        .onChange(of:target){_ in setTarget(destination)}
        .onChange(of:[game,loader,channel]){_ in selected = nil;expanded.removeAll()}
        .onChange(of:choices.map(\.id)){if !$0.contains(target) {target = ""}}
    }
}

private struct ResourceInstall:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let project:Project
    let item:Instance?
    let version:ResourceRelease
    @State private var worlds:[Details.World] = []
    @State private var world = ""
    @State private var readingWorlds = false
    @State private var error:String?
    @State private var trusted = false
    @State private var reviewing = false
    @State private var names:[String:String] = [:]
    private var dataPack:Bool {project.category == .datapack}
    private var ids:[String] {Array(Set(version.required.compactMap(\.project))).sorted()}
    private func folder(_ item:Instance)->URL {
        let suffix = dataPack ? "saves/"+world+"/datapacks":project.category == .mod ? "mods":project.category == .shader ? "shaderpacks":"resourcepacks"
        return store.gameFolder(item.id).appendingPathComponent(suffix)
    }

    @ViewBuilder private var dependencies:some View {
        if !version.required.isEmpty {
            Text("必需依赖（\(version.required.count)）").fontWeight(.semibold)
            ForEach(Array(version.required.enumerated()),id:\.offset) {_,dep in
                if let id = dep.project,let url = URL(string:id.hasPrefix("cf:") ? "https://www.curseforge.com/projects/"+id.dropFirst(3) : "https://modrinth.com/project/"+id) {
                    Link(destination:url) {
                        Label((names[id] ?? id)+(dep.revision.map{" · "+$0} ?? ""),systemImage:"arrow.up.right.square")
                    }.disabled(store.preview)
                } else {Text(dep.file ?? dep.revision ?? NativeText.localized("请在项目页核对依赖。"))}
            }
            if project.category != .mod {Text("请先核对并另行安装所需依赖。").font(.caption)}
        }
    }

    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            Text(project.suggestedName(version.file,style:store.settings.resourceNaming))
                .textSelection(.enabled).lineLimit(2).truncationMode(.middle).help(version.file)
            dependencies
            if let item,version.matches(item,kind:project.category) {
                if dataPack {
                    if readingWorlds {ProgressView("正在读取存档…").controlSize(.small)}
                    else if let error {Text(error).foregroundStyle(.orange)}
                    else if worlds.isEmpty {Text("这个实例还没有可用的存档。")}
                    else {
                        DownloadChoice(label:"目标存档",value:$world,options:[""]+worlds.map(\.id),title:{id in
                            guard let choice = worlds.first(where:{$0.id == id}) else {return "请选择目标存档"}
                            return choice.name+" · "+choice.id
                        })
                    }
                }
                if !dataPack || !world.isEmpty {InstallLocation(url:folder(item))}
                if dataPack {Text("数据包可在存档中运行命令，请先备份。").font(.caption)}
                if project.category == .shader {Text("请确认已安装兼容光影的模组。").font(.caption)}
                if project.category == .mod {
                    Text("先检查版本、前置和本地冲突，再确认安装。").font(.caption)
                    Action(title:"检查并安装 Mod",symbol:"checklist",prominent:true){reviewing = true}
                        .disabled(store.exclusiveBusy || store.preview || store.scanning)
                        .sheet(isPresented:$reviewing) {InstallReviewSheet(projects:[project],kind:.mod,exact:version,initial:item)}
                } else {
                    Toggle("我已核对版本和依赖，并信任此来源",isOn:$trusted).toggleStyle(WorkbenchCheckBox())
                    Action(title:"安装"+(project.category?.rawValue ?? "资源"),symbol:"arrow.down.to.line",prominent:true){
                        if dataPack {installDataPack(item)}
                        else {store.installProject(project,for:item,revision:version.id)}
                    }.disabled(store.exclusiveBusy || store.preview || store.scanning || !trusted || (dataPack && !worlds.contains{$0.id == world}))
                }
            } else {
                Text(item == nil ? "请先选择安装到的实例。":"所选版本与目标实例不兼容，请选择其他版本或实例。").font(.callout)
            }
        }.padding(14).frame(maxWidth:.infinity,alignment:.leading).background(style.selection,in:RoundedRectangle(cornerRadius:10))
        .onChange(of:world){_ in trusted = false}
        .task(id:ids) {
            struct Reply:Decodable {let names:[String:String]}
            guard !store.preview,!ids.isEmpty,ids.count <= 64 else {return}
            let list:Reply? = try? await Core.call(.resourceIndex,["action":"dependencies","project":project.id,"ids":ids])
            if !Task.isCancelled {names = list?.names ?? [:]}
        }
        .task(id:item.map{store.resourceScope($0.id)}) {
            trusted = false
            world = ""
            worlds = []
            error = nil
            guard dataPack,!store.preview,let item else {return}
            readingWorlds = true
            defer {readingWorlds = false}
            do {
                let list:Details = try await Core.call(.inspect,["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "",
                                                                "id":item.id,"shared":store.isShared(item.id)])
                if !Task.isCancelled {worlds = list.worlds}
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }

    private func installDataPack(_ item:Instance) {
        guard worlds.contains(where:{$0.id == world}) else {return}
        let params:Parameters = ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id,
            "shared":store.isShared(item.id),"project":project.id,"kind":"datapack","version":item.version,
            "loader":item.loader,"world":world,"revision":version.id]
        let scope = store.resourceScope(item.id)
        store.perform("下载数据包",kind:.transfer,key:"data:"+scope+"/"+world+"/"+project.id,scope:scope){report in
            let result:PublishedFile = try await Core.call(.resource,project.namingInput(params,settings:store.settings),report:report)
            store.resourcesChanged()
            return "已安装数据包 "+result.id+(result.warning ?? "")
        }
    }
}


private struct ResourceRadios:View {
    @Environment(\.workbench) private var style
    let label:String
    @Binding var value:String
    let options:[String]
    let title:(String)->String
    @State private var hovered:String?
    var body:some View {
        ScrollViewReader {scroll in
            ScrollView(.horizontal,showsIndicators:false) {
                LazyHStack(spacing:10) {
                    ForEach(options,id:\.self) {option in
                        Button {value = option} label:{
                            Text(title(option)).font(.system(size:14)).lineLimit(1).fixedSize()
                                .padding(.horizontal,12).padding(.vertical,8).frame(minWidth:54,minHeight:38)
                                .background(value == option ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:10))
                                .overlay(RoundedRectangle(cornerRadius:10).strokeBorder(hovered == option ? style.border:.clear,lineWidth:0.7))
                                .contentShape(Rectangle())
                        }.buttonStyle(Feedback()).onHover{hovered = $0 ? option:nil}
                            .accessibilityAddTraits(value == option ? .isSelected:[])
                            .id(option)
                    }
                }
            }.frame(height:38).accessibilityLabel(label)
                .onAppear {scroll.scrollTo(value,anchor:.center)}
                .onChange(of:value) {change in withAnimation(style.spring){scroll.scrollTo(change,anchor:.center)}}
                .animation(style.fade,value:hovered)
        }
    }
}

private struct ResourceVersionRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let project:Project
    let version:ResourceRelease
    let chosen:Bool
    let select:()->Void
    @State private var hovered = false
    @FocusState private var focused:Bool
    private var info:String {
        [version.label,version.loaders.joined(separator:" / "),String(version.date.prefix(10)),
         ByteCountFormatter.string(fromByteCount:version.size,countStyle:.file)].filter{!$0.isEmpty}.joined(separator:" · ")
    }
    private var enabled:Bool {!store.preview && !store.exclusiveBusy && (version.sha512 != nil || version.sha1 != nil)}
    var body:some View {
        HStack(spacing:0) {
            DownloadBand(selected:chosen,select:select) {
                BlockIcon(asset:version.channel == "release" ? "Grass":"CommandBlock",size:32)
                DownloadCaption(title:version.number,info:info)
                if !version.required.isEmpty {Text("\(version.required.count) 项依赖").font(.caption).opacity(0.8)}
                LauncherGlyph(symbol:chosen ? "chevron.up":"arrow.down.to.line",size:18)
            }.help(version.file)
            ResourceNotesButton(project:project,revision:version.id,compact:true)
                .opacity(hovered || focused || chosen ? 1:0.62)
            IconAction(symbol:"square.and.arrow.down",help:"另存为",size:36,action:save)
                .frame(width:44).disabled(!enabled)
                .opacity(hovered || focused || chosen ? 1:0.32)
        }.contentShape(Rectangle()).onHover{hovered = $0}.focused($focused)
            .animation(style.fade,value:hovered)
            .contextMenu {Button("另存为…",action:save).disabled(!enabled)}
    }
    private func save() {
        guard enabled,let digest = version.sha512 ?? version.sha1 else {return}
        let dialog = NSSavePanel()
        dialog.title = NativeText.localized("另存为")
        dialog.message = NativeText.localized("仅保存所选文件，不安装或运行。请确认项目来源，已有文件不会被覆盖。")
        dialog.nameFieldStringValue = project.suggestedName(version.file,style:store.settings.resourceNaming)
        dialog.canCreateDirectories = true
        guard dialog.runModal() == .OK,let url = dialog.url,!store.exclusiveBusy else {return}
        let suffix = (version.file as NSString).pathExtension.lowercased()
        guard !suffix.isEmpty,url.pathExtension.lowercased() == suffix,!FileManager.default.fileExists(atPath:url.path) else {
            store.failure = Message(text:"请选择未占用的 .\(suffix) 文件名。");return
        }
        let input:Parameters = ["root":url.deletingLastPathComponent().resolvingSymlinksInPath().path,
            "name":url.lastPathComponent,"kind":project.kind,"project":project.id,"revision":version.id,
            "size":version.size,"file":version.file,(project.isCurseForge ? "sha1":"sha512"):digest]
        store.perform("另存为 "+version.file,kind:.transfer,key:"save:"+url.path) {update in
            let result:PublishedFile = try await Core.call(.saveResource,input,report:update)
            return "已保存 "+result.id
        }
    }
}
