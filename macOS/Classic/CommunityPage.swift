// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct CommunityPage:View {
    @EnvironmentObject var model:Desk
    var favorites = false
    @State private var keywords = ""
    @State private var version = ""
    @State private var source = "全部"
    @State private var loader = ""
    @State private var tag = ""
    @State private var results = [ProjectHit]()
    @State private var request:Task<Void,Never>?
    @State private var page = 0
    @State private var busy = false
    @State private var message = ""
    @State private var showNotes = true
    private var section:String {favorites ? model.areaFavorites:model.areaDownload}
    private var name:String {classic.title("PageDownloadLeft",section,"Mod")}
    private var p:Palette {Palette(light:model.isLight)}
    private var tags:[XamlElement] {
        let path = "PageDownload"+String(section.dropFirst(4))
        return (classic.pages[path] ?? []).filter{$0["Kind"] == "MyComboBoxItem"}
    }
    private var hits:[ProjectHit] {
        if !favorites {return results}
        return model.savedProjects.filter {
            $0.group == section && (source == "全部" || source == $0.platform) && (version.isEmpty || $0.versions.contains(version)) &&
            ($0.title.has(keywords) || $0.author.has(keywords) || $0.summary.has(keywords) || (model.notes[$0.key] ?? "").has(keywords))
        }
    }
    var body:some View {
        LFScroll {
            searchCard
            if busy {LFCard{HStack{Spacer();ProgressView("正在获取"+name+"列表");Spacer()}}}
            else if !message.isEmpty {
                LFCard {
                    Text(message).foregroundStyle(p.muted)
                    if source == "CurseForge" || section == "ItemMap" || tag.hasSuffix("/") {
                        ActionButton("打开 CurseForge"){model.openLink(cursePage)}.padding(.top,10)
                    }
                }
            } else {
                LFCard((favorites ? "收藏的":"") + name + " (\(hits.count))",padding:8){
                    if hits.isEmpty {
                        Text(favorites ? "暂无收藏":"没有找到符合条件的资源。").foregroundStyle(p.muted).padding(15)
                    } else {
                        LazyVStack(spacing:0){ ForEach(hits,id:\.key){item in CommunityRow(item:item,showNotes:showNotes)} }
                    }
                }
                if !favorites && (page>0 || hits.count==20) {
                    LFCard(padding:8){
                        HStack {
                            Spacer()
                            ActionButton("上一页"){load(page-1)}.disabled(page==0)
                            Text("\(page+1)").padding(.horizontal,15)
                            ActionButton("下一页"){load(page+1)}.disabled(hits.count<20)
                            Spacer()
                        }
                    }
                }
            }
        }.onAppear{
            if !favorites && section != "ItemPack" {
                version = model.current?.base ?? ""
                if section == "ItemMod",let current = model.current,current.loader != .vanilla {loader = current.loader.rawValue}
            }
            load(0)
        }.onDisappear{request?.cancel()}
    }
    var searchCard:some View {
        LFCard("搜索"+(favorites ? "收藏的":"")+name) {
            VStack(alignment:.leading,spacing:10){
                HStack(spacing:12){
                    Text("名称").frame(width:36,alignment:.leading)
                    SearchBox(prompt:"",text:$keywords,onSearch:{load(0)})
                    Text("来源")
                    Picker("",selection:$source){
                        ForEach(["全部","CurseForge","Modrinth"],id:\.self){ Text($0).tag($0) }
                    }.labelsHidden().frame(width:130)
                }
                HStack(spacing:12) {
                    Text("版本").frame(width:36,alignment:.leading)
                    SearchBox(prompt:"全部 (也可自行输入)",text:$version,onSearch:{load(0)})
                    if section == "ItemMod" && !favorites {
                        Picker("",selection:$loader){
                            Text("任意 Mod 加载器").tag("")
                            ForEach(["Forge","NeoForge","Fabric","LiteLoader"],id:\.self){Text($0).tag($0)}
                        }.labelsHidden().frame(width:152)
                    }
                    if !favorites && !tags.isEmpty {
                        Text("类型")
                        Picker("",selection:$tag){
                            ForEach(Array(tags.enumerated()),id:\.offset){_,row in
                                Text(row["Content"] ?? "").tag(row["Tag"] ?? "")
                            }
                        }.labelsHidden().frame(width:130)
                    }
                }
                HStack(spacing:10){
                    Spacer()
                    ActionButton(classic.title("PageResource","BtnSearchRun"),primary:true){load(0)}.disabled(busy)
                    ActionButton(classic.title("PageResource","BtnSearchReset")){keywords="";tag="";loader="";source="全部";version="";load(0)}
                    if favorites {ActionButton(showNotes ? "收起备注":"展开备注"){showNotes.toggle()}}
                    else if section=="ItemPack" {ActionButton(classic.title("PageResource","BtnSearchInstallModPack")){model.choosePack()}}
                }
            }.padding(.top,6)
        }
    }
    private var cursePage:String {
        let route = ["ItemMap":"worlds","ItemPack":"modpacks","ItemDataPack":"data-packs","ItemResourcePack":"texture-packs","ItemShader":"shaders"][section] ?? "mc-mods"
        var url = URLComponents(string:"https://www.curseforge.com/minecraft/search")!
        url.queryItems = [URLQueryItem(name:"class",value:route),URLQueryItem(name:"search",value:keywords)]
        return url.url?.absoluteString ?? "https://www.curseforge.com/minecraft/"
    }
    func load(_ number:Int) {
        request?.cancel()
        guard !favorites && !model.preview else {return}
        busy = false; message = ""
        if source=="CurseForge" || section == "ItemMap" || tag.hasSuffix("/") {
            message = "当前构建未配置 CurseForge 服务，可前往项目网站查看。"
            return
        }
        busy = true
        request = Task {
            do {
                let list = try await Modrinth.browse(section,query:keywords,version:version.trimmed,loader:loader,tag:tag,offset:number*20)
                guard !Task.isCancelled else {return}
                results = list;page = number;busy = false
            } catch { if !Task.isCancelled {message = localError(error);busy = false} }
        }
    }
}
struct CommunityRow:View {
    @EnvironmentObject var model:Desk
    var item:ProjectHit
    var showNotes:Bool
    @State private var hover = false
    var p:Palette {Palette(light:model.isLight)}
    var body:some View {
        let saved = model.savedProjects.contains{$0.key == item.key}
        HStack(spacing:10) {
            Button {model.projectDetail = item} label:{
                HStack(spacing:12) {
                    RemoteArtwork(item:item)
                    VStack(alignment:.leading,spacing:5){
                        Text(item.title).font(.system(size:14,weight:.medium)).lineLimit(1)
                        Text(item.summary).font(.system(size:12)).foregroundStyle(p.muted).lineLimit(2)
                        Text([item.platform,item.author,item.downloads.formatted()+" 次下载"].filter{!$0.isEmpty}.joined(separator:"  ·  "))
                            .font(.system(size:11)).foregroundStyle(p.muted).lineLimit(1)
                        if showNotes,let note = model.notes[item.key] {Text(note).foregroundStyle(p.tint).lineLimit(2)}
                    }
                    Spacer(minLength:0)
                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
            }.buttonStyle(PressStyle())
            if hover || saved {
                GlyphButton(saved ? "heart.fill":"heart",saved ? "移出收藏":"加入收藏",active:saved){model.selectProject(item)}
                    .disabled(model.savingFavorites)
            }
        }.padding(.horizontal,12).padding(.vertical,10)
            .background(hover ? p.selected:Color.clear,in:RoundedRectangle(cornerRadius:6)).onHover{hover = $0}
    }
}
struct ProjectDetail:View {
    @EnvironmentObject var model:Desk
    let project:ProjectHit
    @State var note = ""
    var p:Palette {Palette(light:model.isLight)}
    var body:some View {
        let saved = model.savedProjects.contains{$0.key == project.key}
        VStack(alignment:.leading,spacing:15){
            HStack{
                RemoteArtwork(item:project)
                VStack(alignment:.leading,spacing:4){
                    Text(project.title).font(.system(size:17,weight:.semibold)).lineLimit(2)
                    Text(project.author+" · "+project.platform).foregroundStyle(p.muted)
                }
                Spacer()
                GlyphButton(saved ? "heart.fill":"heart",saved ? "移出收藏":"加入收藏",active:saved){model.selectProject(project)}.disabled(model.savingFavorites)
            }
            Text(project.summary).lineSpacing(4).fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
            if let item = model.current { Text("当前实例    "+item.name).foregroundStyle(p.muted) }
            Divider()
            Text("个人备注").font(.system(size:13,weight:.semibold))
            TextEditor(text:$note).font(.system(size:13)).frame(height:70)
            HStack {
                ActionButton("保存备注"){model.orReport{model.notes = try ProjectNotes.set(model.layout,key:project.key,value:note);model.projectDetail=nil}}
                ActionButton("项目主页"){model.openLink(project.link)}
                Spacer()
                ActionButton("下载",primary:true){
                    model.projectDetail=nil
                    model.downloadResource(project,version:project.group=="ItemPack" ? "":model.current?.base ?? "")
                }.disabled(!model.canChange)
                ActionButton("返回"){model.projectDetail=nil}.keyboardShortcut(.cancelAction)
            }
        }.padding(24).frame(width:560).onAppear{note = model.notes[project.key] ?? ""}
    }
}
