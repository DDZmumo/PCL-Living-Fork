// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct InstancePage:View {
    @EnvironmentObject var desk:Desk
    var body:some View {
        Group {
            if let item = desk.current {
                Group {
                    switch desk.areaInstance {
                    case "ItemSetup":LaunchSettings(instance:item)
                    case "ItemJava":JavaManagement(instance:item)
                    case "ItemKeybindings":KeybindingsPage(item:item)
                    case "ItemPersonal":PersonalOptionsPage(instance:item)
                    case "ItemModify":InstanceComponents(item:item)
                    case "ItemRestorePoints":RestorePoints(item:item)
                    case "ItemClone":ClonePage(item:item)
                    case "ItemScreenshots":LocalFiles(entry:item,schematics:false)
                    case "ItemSchematics":LocalFiles(entry:item,schematics:true)
                    case "ItemExport":ExportPage(item:item)
                    case "ItemPackUpdate":PackUpdatePage(item:item)
                    default:InstanceOverview(item:item)
                    }
                }.id(item.id+desk.areaInstance)
            } else {
                LFScroll{LFCard{ActionButton("实例选择"){desk.change(.library)}}}
            }
        }
    }
}
private struct InstanceOverview:View {
    @EnvironmentObject var desk:Desk
    let item:Instance
    let page = "PageInstanceOverall"
    let groups = ["自动","从版本列表中隐藏","可安装 Mod 的版本","常规版本","不常用版本","愚人节版本"]
    var preferredLogo:String {desk.prefs.instanceLogos[item.id] ?? ""}
    var icons:[XamlElement] {
        (classic.pages[page] ?? []).filter{$0["Tag"]?.contains("/images/Blocks/") == true}
    }
    var logo:Binding<String> {
        Binding(get:{preferredLogo.hasPrefix("/") ? "custom":preferredLogo},set:{value in
            if value == "custom" {selectImage()}
            else {desk.prefs.instanceLogos[item.id] = value.word}
        })
    }
    var category:Binding<String>{
        Binding(get:{
            let value = desk.prefs.instanceCategories[item.id] ?? groups[0]
            return value == "已隐藏的版本" ? groups[1]:value
        },set:{value in
            desk.prefs.instanceCategories[item.id] = value == groups[0] ? nil:value == groups[1] ? "已隐藏的版本":value
        })
    }
    var body:some View {
        LFScroll {
            LFCard(classic.title(page,"PanDisplay","个性化")) {
                VStack(alignment:.leading,spacing:13) {
                    HStack(spacing:20){
                        ClassicItemImage(key:preferredLogo.word ?? item.logoPath,size:58)
                        VStack(alignment:.leading,spacing:6) {
                            FieldLine(name:"图标",width:55){
                                Picker("图标",selection:logo) {
                                    Text("自动").tag("")
                                    Text("自定义...").tag("custom")
                                    ForEach(icons,id:\.self){el in
                                        Text(el["Content"] ?? el.caption).tag((el["Tag"] ?? "").components(separatedBy:"/images/").last ?? "")
                                    }
                                }.labelsHidden()
                            }
                            FieldLine(name:"分类",width:55){
                                Picker("分类",selection:category){ForEach(groups,id:\.self){Text($0).tag($0)}}.labelsHidden()
                            }
                        }
                    }
                    HStack(spacing:10){
                        ActionButton(classic.title(page,"BtnDisplayRename","修改版本名")){desk.renameInstance(item)}.disabled(item.origin != .owned || !desk.canChange)
                        ActionButton(classic.title(page,"BtnDisplayDesc","修改版本描述")){
                            if let text = desk.input("修改版本描述",desk.prefs.descriptions[item.id] ?? "") {desk.prefs.descriptions[item.id] = text.word}
                        }
                        ActionButton(desk.prefs.favorites.contains(item.id) ? "移出收藏夹":classic.title(page,"BtnDisplayStar","加入收藏夹")){desk.favorite(item)}
                    }
                }
            }
            LFCard(classic.title(page,"PanFolder","快捷方式")){
                LazyVGrid(columns:[GridItem(.adaptive(minimum:118),spacing:10)],alignment:.leading,spacing:10) {
                    shortcut("BtnFolderVersion","版本文件夹","")
                    shortcut("BtnFolderSaves","存档文件夹","saves")
                    shortcut("BtnFolderMods","Mod 文件夹","mods")
                    shortcut("BtnFolderScreen","截图文件夹","screenshots")
                }
                if item.origin == .external {
                    LFCheck(title:"使用原游戏目录",on:Binding(get:{desk.prefs.shareExternal.contains(item.id)},set:{_ in desk.toggleExternal(item)}))
                        .disabled(!desk.canChange).padding(.top,12)
                }
            }
            LFCard(classic.title(page,"PanManage","高级管理")){
                HStack(spacing:10) {
                    ActionButton(classic.title(page,"BtnManageCheck","补全文件")){desk.repair(item)}.disabled(item.origin == .prism)
                    ActionButton(classic.title(page,"BtnManageDelete","删除版本")){desk.trashInstance(item)}
                        .disabled(item.origin != .owned || item.root.path != desk.layout.game.path)
                }.disabled(!desk.canChange)
            }
            if !item.problem.isEmpty {LFCard{Text(item.problem).foregroundStyle(Palette(light:desk.isLight).warning)}}
            ComponentList(item:item)
        }
    }
    func shortcut(_ key:String,_ name:String,_ folder:String)->some View {
        LFButton(height:34,action:{
            desk.orReport{desk.openFolder(folder.isEmpty ? item.versionFolder:try item.game.confined(folder))}
        }){Text(classic.title(page,key,name))}
    }
    func selectImage(){
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png,.jpeg]
        if panel.runModal() == .OK,let url = panel.url,LFFrame.photo(url,maxSize:144) != nil {desk.prefs.instanceLogos[item.id] = url.path}
    }
}
private struct ComponentList:View {
    let item:Instance
    var body:some View {
        LFCard("已安装组件",padding:12){
            VStack(alignment:.leading,spacing:3){
                FieldLine(name:"Minecraft"){Text(item.base).textSelection(.enabled)}
                if item.loader != .vanilla {FieldLine(name:item.loader.rawValue){Text(item.loaderVersion).textSelection(.enabled)}}
                FieldLine(name:"Java"){Text("\(item.java)")}
            }
        }
    }
}
private struct InstanceComponents:View {
    @EnvironmentObject var desk:Desk
    let item:Instance
    var body:some View {
        LFScroll {
            ComponentList(item:item)
            LFCard("修改"){
                VStack(alignment:.leading,spacing:11) {
                    Text("在独立副本中测试版本和模组的修改。").foregroundStyle(.secondary)
                    HStack {
                        ActionButton("创建测试副本",primary:true){desk.switchInstance("ItemClone")}.disabled(item.origin != .owned)
                        ActionButton("下载游戏"){desk.downloads()}
                        ActionButton("补全文件"){desk.repair(item)}.disabled(item.origin == .prism)
                    }
                }
            }
        }
    }
}
private struct ClonePage:View {
    @EnvironmentObject private var desk:Desk
    let item:Instance
    @State private var name = ""
    @State private var flags = CopySelection()
    var body:some View {
        LFScroll {
            LFCard("创建测试副本"){
                VStack(alignment:.leading,spacing:12) {
                    Text("游戏本体、加载器、模组、配置、按键、资源包和光影包会复制到独立目录。")
                        .foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
                    FieldLine(name:"副本名称",width:90){SearchBox(prompt:"输入新的版本名称",text:$name)}
                    LFCheck(title:"复制存档",on:$flags.saves)
                    Text("用副本测试当前世界。副本中的世界进度不会自动迁移回原版本。").font(.system(size:12)).foregroundStyle(.secondary)
                    LFCheck(title:"复制截图",on:$flags.screenshots)
                    LFCheck(title:"复制服务器列表",on:$flags.servers)
                    ActionButton("创建测试副本",primary:true){desk.clone(item,name:name,selection:flags)}
                        .disabled(!desk.canChange || item.origin != .owned || name.trimmed.isEmpty)
                }
            }
        }.onAppear {if name.isEmpty {name = item.name+" - 测试副本"}}
    }
}
private struct ExportPage:View {
    @EnvironmentObject private var desk:Desk
    let item:Instance
    var body:some View {
        LFScroll {
            LFCard("整合包信息"){
                VStack(alignment:.leading,spacing:6){
                    FieldLine(name:"整合包名称"){Text(item.name)}
                    FieldLine(name:"游戏版本"){Text(item.base)}
                    if item.loader != .vanilla {FieldLine(name:"加载器"){Text(item.formattedLoader)}}
                }
            }
            LFCard(classic.title("PageInstanceExport","CardPackLauncher","打包设置")){
                VStack(alignment:.leading,spacing:12){
                    Text("MultiMC / Prism Launcher · ZIP").foregroundStyle(.secondary)
                    ActionButton("导出",primary:true){desk.export(item)}.disabled(!desk.canChange || ![Loader.vanilla,.fabric,.forge,.neo].contains(item.loader))
                }
            }
        }
    }
}
private struct PackUpdatePage:View {
    @EnvironmentObject var desk:Desk
    let item:Instance
    var body:some View {
        LFScroll {
            LFCard("整合包更新"){
                Text("此格式暂不支持原地更新。可将新版整合包导入为独立实例。").padding(.bottom,12)
                ActionButton("导入整合包"){desk.choosePack()}
            }
            ComponentList(item:item)
        }
    }
}
private struct RestorePoints:View {
    @EnvironmentObject var desk:Desk
    let item:Instance
    @State private var result:EnvironmentList?
    @State private var error = ""
    @State private var search = ""
    @State private var counter = 0
    var filtered:[EnvironmentRecord] {
        (result?.points ?? []).filter{search.isEmpty || ($0.created+$0.description+$0.label).localizedCaseInsensitiveContains(search)}
    }
    var body:some View {
        LFScroll {
            LFCard(padding:12){
                HStack(spacing:8){
                    SearchBox(prompt:"搜索还原点 / 版本 / 时间",text:$search)
                    ActionButton("创建还原点",primary:true){
                        if let text = desk.input("创建还原点","",placeholder:"还原点描述"){action("capture",description:text)}
                    }.disabled(!desk.canChange || item.origin != .owned)
                    GlyphButton("folder","打开文件夹"){if let result {desk.openFolder(URL(fileURLWithPath:result.store))}}.disabled(result == nil)
                    GlyphButton("arrow.clockwise","刷新"){counter += 1}
                }
            }
            ClassicGroup("还原点设置"){
                VStack(alignment:.leading,spacing:8){
                    FieldLine(name:"配置来源"){Text("跟随全局设置")}
                    HistorySettings()
                }.padding(.horizontal,15).padding(.bottom,7)
            }
            LFCard("还原点 (\(filtered.count))",padding:10){
                if !error.isEmpty {Text(error).foregroundStyle(Palette(light:desk.isLight).warning).padding(8)}
                else if result == nil {ProgressView().controlSize(.small).padding()}
                else if filtered.isEmpty {Text("暂无还原点").foregroundStyle(.secondary).padding(7)}
                else {
                    ForEach(filtered){row in
                        HStack {
                            VStack(alignment:.leading,spacing:6) {
                                Text(row.description.word ?? row.label).lineLimit(1)
                                Text(row.created + " · \(row.count) 个文件").font(.system(size:12)).foregroundStyle(.secondary)
                            }
                            Spacer()
                            ActionButton("还原"){
                                if desk.confirm("还原游戏环境","还原会替换模组、启动文件和游戏设置。恢复前会自动创建还原点，不会改动世界存档。",ok:"还原"){action("restore",id:row.id)}
                            }
                            GlyphButton("trash","删除还原点"){
                                if desk.confirm("删除还原点","删除后无法恢复该还原点。",ok:"删除"){action("delete",id:row.id)}
                            }
                        }.padding(7).disabled(!desk.canChange || item.origin != .owned)
                    }
                }
            }
        }.task(id:counter){
            do {error = "";result = try await EnvironmentList.request(item,layout:desk.layout)}
            catch {if !Task.isCancelled {self.error = localError(error)}}
        }
    }
    func action(_ operation:String,id:String = "",description:String = "") {
        desk.perform("正在处理还原点"){_ in
            result = try await EnvironmentList.request(item,layout:desk.layout,action:operation,id:id,description:description)
            error = ""
            if operation == "restore" {desk.rescan(prefer:item.id)}
            return operation == "capture" ? "已创建还原点":operation == "restore" ? "已还原游戏环境":"已删除还原点"
        }
    }
}
struct HistorySettings:View {
    @EnvironmentObject var desk:Desk
    var body:some View {
        LFCheck(title:"启动游戏前创建还原点",on:$desk.prefs.autoHistory)
        FieldLine(name:"保留策略"){
            Picker("保留策略",selection:Binding(get:{desk.prefs.historyLimit>0},set:{desk.prefs.historyLimit = $0 ? 10:0})){
                Text("全部保留").tag(false);Text("保留最近若干份").tag(true)
            }.labelsHidden()
            if desk.prefs.historyLimit>0 {
                Stepper("\(desk.prefs.historyLimit) 个自动还原点",value:$desk.prefs.historyLimit,in:1...1000).fixedSize()
            }
        }
    }
}
