// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct ResourceForm:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let project:Project
    @State private var editing = false
    @State private var draft = ""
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

    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            VStack(alignment:.leading,spacing:10) {
                HStack(spacing:12) {
                    ProjectMark(project:project)
                    DownloadCaption(title:project.title,info:project.author + " · Modrinth")
                    ProjectHeart(project:project)
                }.frame(height:52)
                HStack(spacing:10) {
                    if let url = project.webURL {
                        Action(title:"转到 Modrinth"){NSWorkspace.shared.open(url)}.disabled(store.preview)
                    }
                    Action(title:"复制名称"){copyText(project.title);store.show("已复制资源名称")}
                    Action(title:note == nil ? "添加备注":"编辑备注"){draft = note ?? "";editing = true}
                }
                if !project.summary.isEmpty {
                    Text(project.summary).font(.system(size:13)).lineSpacing(4)
                        .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
                }
                if !project.rangeLabel.isEmpty {field("支持版本",project.rangeLabel)}
                if !project.loaderLabel.isEmpty {field("加载器",project.loaderLabel)}
                field("来源","Modrinth")
                field("下载次数",project.downloads.formatted())
                if let date = project.updated {field("更新时间",String(date.prefix(10)))}
                if let tags = project.tags,!tags.isEmpty {field("标签",tags.map(project.tagName).joined(separator:" · "))}
            }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
            if editing {
                VStack(alignment:.leading,spacing:12) {
                    Text("备注").font(.system(size:15,weight:.semibold))
                    TextEditor(text:$draft).scrollContentBackground(.hidden).padding(8)
                        .frame(height:82).background(style.selection,in:RoundedRectangle(cornerRadius:8))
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
                    Action(title:"删除"){save("")}
                }.padding(20).frosted(radius:14)
            }
            if project.category == .modpack {ModpackContent(project:project)}
            else {ResourceVersions(project:project)}
        }.animation(style.spring,value:editing)
    }
}

private struct ResourceVersions:View {
    @EnvironmentObject private var store:WorkbenchStore
    let project:Project
    @State private var target = ""
    @State private var world = ""
    @State private var worlds:[Details.World] = []
    @State private var readingWorlds = false
    private var dataPack:Bool {project.category == .datapack}
    @State private var trusted = false
    @State private var options:[ProjectVersions.Version] = []
    @State private var revision = ""
    @State private var resolved:String?
    @State private var error:String?
    @State private var expanded = true
    @State private var retry = 0

    private var folder:String {
        switch project.category {
        case .mod:return "mods"
        case .shader:return "shaderpacks"
        default:return "resourcepacks"
        }
    }

    private var requirements:String {
        switch project.category {
        case .datapack:return "数据包可在存档中运行命令。请先备份存档并确认下载来源。"
        case .mod:return "模组会在游戏中运行第三方代码。请核对项目来源，并另行安装所需依赖。"
        case .shader:return "请确认该实例已安装兼容的光影模组。"
        default:return "请先核对社区作者及资源包的使用说明。"
        }
    }

    private func accepts(_ item:Instance) -> Bool {
        guard item.ready || item.needsJava,!item.version.isEmpty,project.category != nil else {return false}
        return item.installerRequired || item.loader.hasPrefix("Fabric ") || ((project.category == .pack || dataPack) && item.loader == "原版")
    }

    var body:some View {
        let choices = store.scan.instances.filter(accepts)
        let item = choices.first{$0.id == target}
        let request = item.map{store.key($0.id)+"/"+$0.subtitle} ?? ""
        Group {
            if choices.isEmpty {
                Setting(title:"没有可用的目标实例",note:requirements) {
                    Action(title:"下载游戏"){store.nav.push(.download(.game))}
                }.padding(20).frosted(radius:14)
            } else {
                VStack(alignment:.leading,spacing:10) {
                    HStack {
                        Text("安装到").frame(width:78,alignment:.leading)
                        DownloadChoice(label:"目标实例",value:$target,options:choices.map(\.id),title:{id in
                            guard let choice = choices.first(where:{$0.id == id}) else {return "请选择目标实例"}
                            return choice.title+"  ·  "+choice.subtitle
                        })
                    }
                    if let item,!store.preview {
                        if dataPack {
                            if readingWorlds {ProgressView("正在读取存档…").controlSize(.small)}
                            else if worlds.isEmpty {Text("该实例还没有可用存档。").font(.callout)}
                            else {
                                HStack {
                                    Text("存档").frame(width:78,alignment:.leading)
                                    DownloadChoice(label:"目标存档",value:$world,options:worlds.map(\.id),title:{id in
                                        guard let value = worlds.first(where:{$0.id == id}) else {return "请选择存档"}
                                        return value.name+" · "+value.id
                                    })
                                }
                                if !world.isEmpty {
                                    InstallLocation(url:store.folder(item.id).appendingPathComponent("saves/"+world+"/datapacks"))
                                }
                            }
                        } else {InstallLocation(url:store.folder(item.id).appendingPathComponent(folder))}
                    }
                }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
                if let item {
                    if resolved != request || error != nil {
                        DownloadStatus(message:"正在获取版本列表",error:resolved == request ? error:nil){retry += 1}.frosted()
                    } else if options.isEmpty {
                        EmptyViewHint(symbol:"cube",title:"没有符合条件的版本",note:"请尝试其他游戏版本和加载器组合。")
                    } else {
                        DownloadGroup(title:"Minecraft "+item.version,expanded:$expanded,badge:String(options.count)) {
                            ScrollView {
                                LazyVStack(spacing:0) {
                                    ForEach(options) {option in
                                        DownloadBand(select:{revision = option.id}) {
                                            BlockIcon(asset:option.channel == "release" ? "Grass":"CommandBlock",size:32)
                                            DownloadCaption(title:option.title,
                                                info:item.loader + (option.required == 0 ? "":" · \(option.required) 项必需依赖"))
                                            Image(systemName:option.id == revision ? "checkmark.circle.fill":"circle")
                                        }
                                    }
                                }
                            }.frame(height:CGFloat(min(5,options.count)*52))
                        }
                        VStack(alignment:.leading,spacing:12) {
                            Text(requirements).font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
                            if let option = options.first(where:{$0.id == revision}) {
                                Text("已选择 "+option.title).font(.system(size:13,weight:.medium))
                            }
                            HStack {
                                Toggle("我信任此项目的来源",isOn:$trusted).toggleStyle(.checkbox)
                                Spacer()
                                Action(title:"安装"+(project.category?.rawValue ?? "资源"),symbol:"arrow.down.to.line",prominent:true) {
                                    if dataPack {installDataPack(item)}
                                    else {store.installProject(project,for:item,revision:revision)}
                                }.disabled(store.preview || store.locked || store.scanning || !trusted || resolved != request ||
                                           revision.isEmpty || project.webURL == nil || (dataPack && world.isEmpty))
                            }
                        }.padding(20).frosted(radius:14)
                    }
                }
            }
        }
        .onAppear {if let current = store.current,accepts(current) {target = current.id}}
        .task(id:"\(retry)/"+request) {
            trusted = false
            world = ""
            worlds = []
            readingWorlds = false
            revision = ""
            resolved = nil
            options = []
            error = nil
            guard let item else {return}
            if store.preview {resolved = request;return}
            do {
                if dataPack {
                    readingWorlds = true
                    let saves:Details = try await Core.call(.inspect,[
                        "root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id])
                    guard !Task.isCancelled,target == item.id else {return}
                    worlds = saves.worlds
                    readingWorlds = false
                }
                let list:ProjectVersions = try await Core.call(.projectVersions,[
                    "root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id,
                    "project":project.id,"kind":project.kind,"loader":item.loader,"version":item.version])
                guard !Task.isCancelled,target == item.id else {return}
                options = list.versions
                revision = options.first?.id ?? ""
            } catch {
                guard !Task.isCancelled,target == item.id else {return}
                readingWorlds = false
                self.error = error.localizedDescription
            }
            resolved = request
        }
        .onChange(of:revision){_ in trusted = false}
        .onChange(of:world){_ in trusted = false}
        .onChange(of:choices.map(\.id)){if !$0.contains(target) {target = ""}}
    }
    private func installDataPack(_ item:Instance) {
        guard worlds.contains(where:{$0.id == world}) else {return}
        let params:Parameters = ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id,
            "project":project.id,"kind":"datapack","version":item.version,"loader":item.loader,"world":world,"revision":revision]
        store.nav.back()
        store.perform("下载数据包"){report in
            let result:PublishedFile = try await Core.call(.resource,params,report:report)
            store.resourcesChanged()
            return "已安装数据包 "+result.id+(result.warning ?? "")
        }
    }
}
