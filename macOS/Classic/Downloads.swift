// SPDX-License-Identifier: MPL-2.0
// PageDownloadInstall.xaml with the version groups from the LF download controller.
import SwiftUI
import AppKit

struct DownloadPage:View {
    @EnvironmentObject var model:Desk
    var body:some View {
        if model.areaDownload != "ItemInstall" {
            CommunityPage().id(model.areaDownload)
        } else if let version = model.selectedDownload {
            InstallOptions(release:version).id(version.id)
        } else if model.catalog.isEmpty {
            VStack(spacing:14) {
                if model.refreshingCatalog {ProgressView(classic.title("PageDownloadInstall","LoadMinecraft"))}
                else {
                    Text(model.catalogState.word ?? "正在获取版本列表")
                    ActionButton("刷新",primary:true){model.refreshCatalog()}
                }
            }.padding(22).tile(Palette(light:model.isLight))
        } else {
            let groups = Dictionary(grouping:model.catalog,by:\.group)
            let latest = model.catalog.filter(\.pinned)
            LFScroll {
                ClassicGroup("最新版本",expanded:true) {
                    VStack(spacing:0) {
                        ForEach(latest.isEmpty ? Array(model.catalog.prefix(1)):latest){row in MinecraftRow(version:row,top:true)}
                    }.padding(.horizontal,9)
                }
                ForEach(["正式版","预览版","远古版","愚人节版"],id:\.self) { name in
                    if let items = groups[name],!items.isEmpty {
                        ClassicGroup("\(name) (\(items.count))") {
                            LazyVStack(spacing:0) {
                                ForEach(items){row in MinecraftRow(version:row)}
                            }.padding(.horizontal,9)
                        }
                    }
                }
            }.contextMenu { Button("刷新"){ model.refreshCatalog() }.disabled(model.refreshingCatalog) }
        }
    }
}
struct MinecraftRow:View {
    @EnvironmentObject var model:Desk
    let version:Release
    var top:Bool = false
    @State var hover = false
    private var p:Palette {Palette(light:model.isLight)}
    private var logo:String {version.type == "release" ? "Blocks/Grass.png":version.type == "special" ? "Blocks/GoldBlock.png":version.group == "远古版" ? "Blocks/CobbleStone.png":"Blocks/CommandBlock.png"}
    var body:some View {
        Button {
            if version.compatible && identifier(version.id) {model.selectedDownload = version}
            else {model.notify("此版本没有原生的 macOS arm64 游戏组件。",error:true)}
        } label:{
            HStack(spacing:12) {
                ClassicItemImage(key:logo)
                VStack(alignment:.leading,spacing:4) {
                    Text(version.id).font(.system(size:14)).foregroundStyle(hover ? p.tint:p.title)
                    Text((top || version.group == "愚人节版") && !version.lore.isEmpty ? version.lore:version.date.replacingOccurrences(of:"-",with:"/"))
                        .font(.system(size:12)).foregroundStyle(p.muted).lineLimit(1)
                }
                Spacer()
            }.padding(.horizontal,12).frame(height:54).background(hover ? p.selected:Color.clear,in:RoundedRectangle(cornerRadius:6))
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).onHover{hover = $0}
    }
}
struct InstallOptions:View {
    @EnvironmentObject var model:Desk
    let release:Release
    @State var name = ""
    @State var fabric = ""
    @State var fabricVersions:[String] = []
    @State var fabricApi = false
    @State var forgeType = Loader.vanilla
    @State var forge = ""
    @State var forgeChoices:[Loader:[ForgeChoice]] = [:]
    @State var loaderProblem = ""
    @State var changed = false
    @State var fetching = true
    @State var problem = ""
    @State var expanded = ""
    let page = "PageDownloadInstall"
    var p:Palette {Palette(light:model.isLight)}
    var loader:Loader {forgeType.forgelike ? forgeType:(fabric.isEmpty ? .vanilla:.fabric)}
    var standardName:String {
        if forgeType.forgelike {return release.id+"-"+forgeType.rawValue+"-"+forge}
        return release.id+(fabric.isEmpty ? "":"-Fabric-\(fabric)")
    }
    var image:String {
        switch loader {
        case .forge:return "Blocks/Anvil.png"
        case .neo:return "Blocks/NeoForge.png"
        case .fabric:return "Blocks/Fabric.png"
        default:return "Blocks/Grass.png"
        }
    }
    func forgeOption(_ key:String)->Loader {
        switch key {case "CardForge":return .forge;case "CardNeoForge":return .neo;default:return .vanilla}
    }
    var valid:Bool { safeName(name.trimmed) && name.utf16.count<=70 && !name.hasPrefix(".") && !model.installLayout.game.plus("versions").plus(name.trimmed).exists }
    var options:[XamlElement] {
        let names = ["CardForge","CardNeoForge","CardFabric","CardFabricApi","CardOptiFine","CardOptiFabric","CardLiteLoader"]
        return names.compactMap { key in
            if key == "CardFabricApi" && fabric.isEmpty {return nil}
            if key == "CardOptiFabric" {return nil}
            return classic.node(page,key)
        }
    }
    var body:some View {
        ZStack(alignment:.bottom){
            LFScroll {
                LFCard {
                    HStack(spacing:12) {
                        LFIconButton(data:classic.node(page,"BtnBack").logo,label:"返回",width:26,glyph:15){model.selectedDownload = nil}
                        ClassicItemImage(key:image)
                        SearchBox(prompt:release.id,text:Binding(get:{name},set:{name=$0;changed=true}))
                    }
                    if !valid && !name.isEmpty {Text("版本名称无效或已存在。").foregroundStyle(p.warning).padding(.top,5)}
                }
                if !fabric.isEmpty && !fabricApi {
                    Text(classic.title(page,"HintFabricAPI")).foregroundStyle(p.warning)
                        .padding(10).frame(maxWidth:.infinity,alignment:.leading).tile(p)
                }
                ForEach(options,id:\.controlName){ item in component(item) }
                Color.clear.frame(height:44)
            }
            Button {
                model.install(release,loader:loader,fabric:fabric,forge:forge,name:name.trimmed,api:fabricApi)
            } label:{
                HStack(spacing:10) {
                    LFIcon(classic.node(page,"BtnStart").logo,16)
                    Text(classic.title(page,"BtnStart")).font(.system(size:15))
                }.padding(.horizontal,18).frame(height:40).foregroundStyle(p.tone("OnAccent")).background(p.tint,in:Capsule()).shadow(color:.black.opacity(0.15),radius:6)
            }.buttonStyle(PressStyle()).disabled(!model.canChange || !valid).padding(.bottom,16)
        }.task(id:release.id) {
            name = release.id
            defer {fetching = false}
            if model.preview {
                fabricVersions = ["0.20.1","0.20.0"]
                #if CAPTURE
                if release.id=="1.20.1",let path = ProcessInfo.processInfo.environment["PCLLF_TEST_FORGE"],
                   let xml = try? Data(contentsOf:URL(fileURLWithPath:path)),
                   let rows = try? await ForgeRelease.versions(.forge,release.id,metadata:xml) {
                    forgeChoices[.forge] = rows
                    expanded = "CardForge"
                }
                #endif
                return
            }
            do {fabricVersions = try await Installer.fabricVersions(release.id)}
            catch {problem = localError(error)}
        }.task(id:expanded) {
            let type = forgeOption(expanded)
            loaderProblem = ""
            guard type.forgelike,forgeChoices[type]==nil else {return}
            do {
                let rows = model.preview ? []:try await ForgeRelease.versions(type,release.id)
                try Task.checkCancellation()
                forgeChoices[type] = rows
            } catch {if !Task.isCancelled {loaderProblem = localError(error)}}
        }
    }
    @ViewBuilder func component(_ item:XamlElement)->some View {
        let key = item.controlName
        let type = forgeOption(key)
        let choice = type.forgelike && type == forgeType ? forge:(key == "CardFabric" ? fabric:(key == "CardFabricApi" && fabricApi ? "自动选择":""))
        VStack(alignment:.leading,spacing:0) {
            Button{expanded = expanded == key ? "":key} label:{
                HStack(spacing:10){
                    Text(item.caption).font(.system(size:13,weight:.semibold)).frame(width:118,alignment:.leading)
                    Text(choice.word ?? (fetching && key=="CardFabric" ? "正在加载":"未选择")).foregroundStyle(p.muted)
                    Spacer()
                    LFIcon(expanded == key ? "IconButtonArrowUp":"IconButtonArrowDown",12)
                }.padding(.horizontal,15).frame(height:item.units("Height",40)).contentShape(Rectangle())
            }.buttonStyle(PressStyle())
            if expanded == key {
                if type.forgelike {
                    forgeList(type)
                } else if key == "CardFabric" {
                    if !problem.isEmpty {Text(problem).padding(12).foregroundStyle(p.warning)}
                    else {
                        LFListRow(label:"无",selected:fabric.isEmpty){pick("")}
                        ForEach(fabricVersions,id:\.self) { version in LFListRow(label:version,selected:version == fabric){pick(version)} }
                    }
                } else if key == "CardFabricApi" {
                    LFListRow(label:"无",selected:!fabricApi){fabricApi=false;expanded=""}
                    LFListRow(label:"自动选择",detail:"Fabric API · \(release.id)",selected:fabricApi,height:48){fabricApi=true;expanded=""}
                } else {
                    Text("当前 macOS arm64 构建暂不支持安装 \(item.caption)。").foregroundStyle(p.muted).padding(.horizontal,15).padding(.bottom,15)
                }
            }
        }.tile(p)
    }
    @ViewBuilder func forgeList(_ type:Loader)->some View {
        if let choices = forgeChoices[type] {
            LFListRow(label:"无",selected:forgeType != type){if forgeType == type {choose(.vanilla,"")}else{expanded=""}}
            if choices.isEmpty {Text("没有可用版本").foregroundStyle(p.muted).padding(12)}
            LazyVStack(spacing:0) {
                ForEach(choices) { row in
                    LFListRow(label:row.version,detail:row.beta ? "测试版":"",selected:type==forgeType && forge==row.version,
                              height:row.beta ? 48:36){choose(type,row.version)}
                }
            }
        } else if !loaderProblem.isEmpty {
            Text(loaderProblem).foregroundStyle(p.warning).padding(12)
        } else {
            ProgressView("正在加载").controlSize(.small).padding(12)
        }
    }
    func choose(_ type:Loader,_ version:String) {
        forgeType=type
        forge=version
        fabric=""
        fabricApi=false
        if !changed {name=standardName}
        expanded=""
    }
    func pick(_ version:String){
        if !version.isEmpty {forgeType = .vanilla;forge=""}
        fabric = version
        if version.isEmpty {fabricApi=false}
        if !changed {name=standardName}
        expanded = ""
    }
}
