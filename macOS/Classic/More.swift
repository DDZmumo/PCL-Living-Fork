// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct MorePage:View {
    @EnvironmentObject private var desk:Desk
    var body:some View {
        Group {
            switch desk.areaOther {
            case "ItemAbout":AboutPage()
            case "ItemLogs":GameLog()
            case "ItemExplorer":ClassicMap(world:nil)
            case "ItemTest":Toolbox()
            case "ItemAgent":LFScroll{
                LFCard("LivingAgent"){
                    VStack(alignment:.leading,spacing:12){
                        Text("此 macOS 构建尚未接入 LivingAgent。").foregroundStyle(.secondary)
                        ActionButton("项目仓库"){desk.openLink("https://github.com/DDZmumo/PCL-Living-Fork")}
                    }
                }
            }
            default:HelpList()
            }
        }.id(desk.areaOther)
    }
}

struct LFHelp:Decodable,Identifiable {
    struct Card:Decodable {
        let title:String,expanded:Bool,lines:[Line]
    }
    struct Line:Decodable {
        let kind:String,text:String,info:String,warning:Bool,event:String,target:String
    }
    let id:String,title:String,description:String,keywords:String,tags:[String],author:String,event:String,target:String,groups:[Card]
    static let all:[LFHelp] = {
        #if PCLLF_TESTS
        let resources = URL(fileURLWithPath:CommandLine.arguments[1]).plus("Resources")
        #else
        let resources = Bundle.main.resourceURL!
        #endif
        guard let data = try? Data(contentsOf:resources.plus("Help.json")) else {return []}
        return (try? JSONDecoder().decode([LFHelp].self,from:data)) ?? []
    }()
}
private struct HelpList:View {
    @EnvironmentObject var desk:Desk
    @State private var query = ""
    @State private var chosen:LFHelp?
    @State private var alert = ""
    var areas:[String] {["Minecraft","启动器","个性化","指南","百科","其他"]}
    var results:[LFHelp] {
        let text = query.trimmed
        return LFHelp.all.filter {
            text.isEmpty || [$0.title,$0.description,$0.keywords,$0.author,$0.tags.joined(separator:" ")].joined(separator:" ").localizedCaseInsensitiveContains(text)
        }
    }
    var body:some View {
        Group {
            if let chosen {article(chosen)}
            else {
                LFScroll {
                    SearchBox(prompt:"搜索帮助",text:$query)
                    if results.isEmpty {LFCard{Text("没有找到符合条件的帮助条目。").foregroundStyle(.secondary)}}
                    else if !query.isEmpty {
                        LFCard("搜索结果 (\(results.count))",padding:8){rows(results)}
                    } else {
                        ForEach(areas,id:\.self){tag in
                            let list = results.filter{tag == "其他" ? $0.tags.isEmpty:$0.tags.contains(tag)}
                            if !list.isEmpty {
                                ClassicGroup(tag+" (\(list.count))",expanded:tag=="Minecraft"){
                                    rows(list).padding(.horizontal,8)
                                }
                            }
                        }
                    }
                }
            }
        }.sheet(isPresented:Binding(get:{!alert.isEmpty},set:{if !$0 {alert = ""}})){
            LFTextPanel(title:alert.components(separatedBy:"|").first ?? "帮助",text:alert.components(separatedBy:"|").dropFirst().joined(separator:"\n"))
        }
    }
    func rows(_ items:[LFHelp])->some View {
        LazyVStack(spacing:1){
            ForEach(items){topic in
                LFListRow(label:topic.title,icon:topic.event=="打开网页" ? "IconButtonOpen":"IconButtonHelp",detail:topic.description,height:49){
                    switch topic.event {
                    case "打开网页":desk.openLink(topic.target)
                    case "弹出窗口":alert = topic.target
                    default:chosen = topic
                    }
                }
            }
        }
    }
    func article(_ topic:LFHelp)->some View {
        LFScroll {
            HStack {
                GlyphButton("chevron.left","返回帮助"){chosen = nil}
                Text(topic.title).font(.system(size:16,weight:.semibold))
                Spacer()
                if !topic.author.isEmpty {Text(topic.author).font(.system(size:12)).foregroundStyle(.secondary)}
            }
            ForEach(topic.groups.indices,id:\.self){i in
                let card = topic.groups[i]
                if card.title.isEmpty {
                    LFCard{lines(card)}
                } else {
                    ClassicGroup(card.title,expanded:card.expanded || topic.groups.count == 1){
                        lines(card).padding(.horizontal,15)
                    }
                }
            }
        }.id(topic.id)
    }
    func lines(_ card:LFHelp.Card)->some View {
        VStack(alignment:.leading,spacing:12){
            ForEach(card.lines.indices,id:\.self){n in
                let line = card.lines[n]
                if line.kind == "MyImage" {
                    if line.target.hasPrefix("https://") {
                        Button("查看原图 ↗"){desk.openLink(line.target)}.buttonStyle(.plain).foregroundStyle(Palette(light:desk.isLight).tint)
                    }
                } else if line.event == "打开网页" && line.target.hasPrefix("https://") {
                    ActionButton(line.text){desk.openLink(line.target)}
                } else if line.event == "弹出窗口" {
                    ActionButton(line.text){alert = line.target}
                } else {
                    Text([line.text,line.info].filter{!$0.isEmpty}.joined(separator:"\n"))
                        .lineSpacing(5).foregroundStyle(line.warning ? Palette(light:desk.isLight).warning:Color.primary)
                        .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
                }
            }
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
}
private struct Toolbox:View {
    @EnvironmentObject var desk:Desk
    @State private var result = ""
    @State private var address = ""
    @State private var destination = ""
    @State private var name = ""
    let page = "PageOtherTest"
    var body:some View {
        LFScroll {
            LFCard("工具百宝箱"){
                LazyVGrid(columns:[GridItem(.adaptive(minimum:126),spacing:10)],alignment:.leading,spacing:10){
                    LFButton(height:35,action:luck){Text(classic.title(page,"BtnJrrp","今日人品"))}
                    LFButton(height:35,action:{}){Text(classic.title(page,"BtnMemory","内存优化"))}.disabled(true)
                        .help("Windows 内存优化接口在 macOS 上不可用。")
                    LFButton(height:35,action:clean){Text(classic.title(page,"BtnClear","清理游戏垃圾"))}.disabled(!desk.canChange)
                    LFButton(height:35,action:surprise){Text(classic.title(page,"BtnSurprise","千万别点"))}
                }
            }
            LFCard("下载自定义文件"){
                VStack(alignment:.leading,spacing:10){
                    FieldLine(name:"下载地址"){SearchBox(prompt:"https://",text:$address)}
                    FieldLine(name:"保存到"){
                        SearchBox(prompt:"",text:$destination)
                        ActionButton("选择"){if let chosen = desk.chooseFolder("保存到"){destination = chosen.path}}
                    }
                    FieldLine(name:"文件名"){SearchBox(prompt:"",text:$name)}
                    HStack(spacing:10){
                        ActionButton("开始下载",primary:true){download()}.disabled(desk.busy || address.trimmed.isEmpty)
                        ActionButton("打开文件夹"){
                            if destination.hasPrefix("/") {desk.openFolder(URL(fileURLWithPath:destination),create:false)}
                        }.disabled(destination.isEmpty)
                    }
                }
            }.onAppear{if destination.isEmpty {destination = desk.layout.home.plus("Downloads").path}}
        }.sheet(isPresented:Binding(get:{!result.isEmpty},set:{if !$0 {result = ""}})){
            LFTextPanel(title:"今日人品",text:result)
        }
    }
    func luck(){
        Task {
            do {
                let reply = try await CoreBridge.call(.luck,["installation":desk.prefs.installationID])
                result = "今天的人品值是 \(reply.num("score"))！\n\n"+reply.str("description")
            } catch {desk.notify(localError(error),error:true)}
        }
    }
    func surprise(){
        if desk.confirm("千万别点","PCL Symbio Edition 提供的是 Windows 程序。是否查看项目发布页？",ok:"打开"){
            desk.openLink("https://github.com/Hydrogen-Peroxide/PCL-Symbio-Edition/releases")
        }
    }
    func clean(){
        desk.orReport {
            let logs = try desk.layout.home.confined("logs")
            let files = logs.children().filter{file in
                !file.folder && !file.isLink && file.leaf.hasPrefix("launch-") && file.pathExtension == "log" && file.modified < Date().addingTimeInterval(-30*86400)
            }
            if files.isEmpty {desk.notify("没有可清理的旧日志。");return}
            guard desk.confirm("清理游戏垃圾","将 \(files.count) 份超过 30 天的 PCLLF 启动日志移到废纸篓。",ok:"清理") else {return}
            for file in files {try fs.trashItem(at:file,resultingItemURL:nil)}
            desk.notify("清理完成。")
        }
    }
    func download(){
        guard let source = URL(string:address.trimmed),let host = source.host,!host.isEmpty,
              OriginPolicy.valid(source,hosts:[host.lowercased()]),destination.hasPrefix("/") else {
            desk.notify("请填写 HTTPS 下载地址与保存目录。",error:true);return
        }
        let folder = URL(fileURLWithPath:destination)
        let leaf = name.trimmed.word ?? source.lastPathComponent
        guard safeName(leaf),!leaf.hasPrefix("."),!folder.isLink else {desk.notify("文件名或保存路径无效。",error:true);return}
        guard desk.confirm("下载自定义文件","将从 \(host) 下载 \(leaf)。请确认来源可信。",ok:"开始下载") else {return}
        desk.perform("下载自定义文件"){report in
            let target = try folder.confined(leaf)
            guard !target.exists else {throw Issue("目标文件已存在。")}
            try folder.makeDir()
            report("正在下载 \(leaf)",0.1)
            let (temp,reply) = try await HTTP.session.download(from:source)
            guard let response = reply as? HTTPURLResponse,response.statusCode == 200,temp.bytes > 0 else {throw Issue("下载失败，请检查文件直链。")}
            try Task.checkCancellation()
            let staged = try folder.confined(".download-"+UUID().uuidString)
            defer{if staged.exists{try? fs.removeItem(at:staged)}}
            try fs.copyItem(at:temp,to:staged)
            try fs.setAttributes([.posixPermissions:0o600],ofItemAtPath:staged.path)
            try staged.commit(to:target)
            desk.reveal(target);return "已下载 \(leaf)"
        }
    }
}
