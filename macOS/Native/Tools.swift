// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct ToolsPage:View {
    let tool:Tool
    var body:some View {
        switch tool {
        case .schematics:MoreResources(worlds:false)
        case .explorer:MoreResources(worlds:true)
        case .toolbox:ToolboxPage()
        case .tasks:StackPage {TaskList()}
        case .console:StackPage {LogCards()}
        case .help:WorkbenchHelp()
        case .links:ToolsLinks()
        case .about:StackPage {ToolsAbout()}
        }
    }
}

private struct TaskBar:View {
    @Environment(\.workbench) private var style
    let value:Double
    var body:some View {
        GeometryReader {box in
            Capsule().fill(style.border).overlay(alignment:.leading) {
                Capsule().fill(style.ink).frame(width:box.size.width*min(1,max(0,value)))
            }.animation(style.spring,value:value)
        }.frame(height:4)
            .accessibilityLabel("总进度").accessibilityValue(value.formatted(.percent))
    }
}

struct TaskMeter:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    private var value:Double {store.work?.fraction ?? 0}
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            Text("总进度").font(.system(size:12.5)).opacity(0.85)
            Text(value >= 1 ? "100 %" : String(format:"%.2f %%",value*100))
                .font(.system(size:28,weight:.semibold)).monospacedDigit().padding(.top,2)
            TaskBar(value:value).padding(.top,10).padding(.bottom,14)
            HStack(spacing:8) {
                metric("进行中",store.work == nil ? 0:1)
                metric("历史记录",store.taskHistory.count)
            }
        }.padding(.horizontal,12).padding(.top,4)
    }
    private func metric(_ title:String,_ value:Int)->some View {
        VStack(alignment:.leading,spacing:2) {
            Text(title).font(.system(size:12.5)).opacity(0.85)
            Text(String(value)).font(.system(size:20,weight:.semibold)).monospacedDigit()
        }.frame(maxWidth:.infinity,alignment:.leading).padding(.horizontal,10).padding(.vertical,6)
            .background(style.selection,in:RoundedRectangle(cornerRadius:10))
    }
}

private struct TaskList:View {
    @EnvironmentObject private var store:WorkbenchStore
    var body:some View {
        if let task = store.work {
            VStack(alignment:.leading,spacing:12) {
                HStack(spacing:10) {
                    Text(task.title).font(.system(size:16,weight:.semibold)).lineLimit(2)
                    Text(task.stopping ? "取消中":"进行中").font(.system(size:12)).opacity(0.84).fixedSize()
                    Spacer()
                    Text(task.fraction.formatted(.percent.precision(.fractionLength(0...1))))
                        .font(.system(size:13,weight:.semibold)).monospacedDigit()
                    if task.canCancel {
                        Action(title:"取消") {store.cancel()}.disabled(task.stopping)
                    }
                }
                TaskBar(value:task.fraction)
            }.padding(20).frosted()
        } else {
            Text("当前没有进行中的任务").font(.system(size:14))
                .padding(.vertical,4).padding(.horizontal,10).background {CaptionFrost()}
                .frame(maxWidth:.infinity).padding(.top,24)
        }
        if !store.taskHistory.isEmpty {
            SettingsGroup(title:"本次运行") {
                ForEach(Array(store.taskHistory.enumerated()),id:\.offset) {i,line in
                    if i > 0 {Divider()}
                    HStack {
                        Text(line).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                        Spacer()
                        IconAction(symbol:"doc.on.doc",help:"复制详情") {
                            copyText(line)
                            store.show("已复制任务详情")
                        }
                    }.padding(.vertical,6)
                }
            }
        }
    }
}

private struct LogCards:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var stopping = false
    @State private var pulse = false
    private var run:GameRunRecord? {store.lastRun}
    private var title:String {
        guard let run else {return "暂无记录"}
        if let code = run.code {return code == 0 ? "正常关闭":"非正常关闭"}
        return "正在运行"
    }
    private var tone:Color {
        guard let run else {return .gray}
        if let code = run.code {return code == 0 ? .green:.orange}
        return .blue
    }
    private var symbol:String {
        guard let run else {return "minus"}
        if let code = run.code {return code == 0 ? "checkmark":"exclamationmark"}
        return "play.fill"
    }
    private var duration:String? {
        guard let run else {return nil}
        let seconds = (run.ended ?? Date()).timeIntervalSince(run.started)
        if seconds < 60 {return "\(max(1,Int(seconds))) 秒"}
        return seconds < 3600 ? "\(Int(seconds/60)) 分钟" : "\(Int(seconds/3600)) 小时 \(Int(seconds/60)%60) 分钟"
    }
    private func stop(_ title:String,_ moment:Date?)->some View {
        VStack(alignment:.leading,spacing:2) {
            Text(title).font(.system(size:11)).opacity(0.82)
            Text(moment?.formatted(date:.omitted,time:.standard) ?? "—").font(.system(size:13,weight:.semibold))
        }
    }
    private var indicator:some View {
        ZStack {
            Circle().fill(tone.opacity(0.18)).scaleEffect(pulse ? 1.22:1)
            Circle().fill(tone.gradient).frame(width:44,height:44)
            Image(systemName:symbol).font(.system(size:17,weight:.semibold)).foregroundStyle(.white)
        }.frame(width:58,height:58).task(id:style.motion && store.running != nil) {
            if !style.motion || store.running == nil {pulse = false;return}
            withAnimation(.easeInOut(duration:1.4).repeatForever(autoreverses:true)) {pulse = true}
        }
    }
    private func timeline(_ run:GameRunRecord)->some View {
        HStack(spacing:14) {
            stop("启动",run.started)
            Capsule().fill(tone.opacity(0.56)).frame(height:2)
                .overlay(alignment:.leading) {Circle().fill(tone).frame(width:10,height:10)}
                .overlay(alignment:.trailing) {if run.ended != nil {Circle().fill(tone).frame(width:10,height:10)}}
            stop(run.ended == nil ? "仍在运行":"结束",run.ended)
            if let code = run.code {
                Text("退出码 \(code)").font(.system(size:12)).padding(.horizontal,9).padding(.vertical,4)
                    .background(tone.opacity(0.15),in:Capsule())
            }
        }
    }
    private var gameActions:some View {
        HStack(spacing:8) {
            Action(title:"导出游戏日志",prominent:true) {export(store.output,name:"Minecraft")}
                .disabled(store.output.isEmpty)
            Action(title:"打开日志文件夹") {
                guard let folder = run?.folder.appendingPathComponent("logs"),
                      FileManager.default.fileExists(atPath:folder.path),
                      NSWorkspace.shared.open(folder) else {
                    store.show("游戏尚未创建日志文件夹，或该实例已移走。")
                    return
                }
            }.disabled(run == nil)
            if store.running != nil {
                Action(title:"停止游戏",symbol:"stop.fill") {stopping = true}
            }
        }
    }
    private func export(_ entries:[String],name:String) {
        guard !entries.isEmpty else {return}
        let panel = NSSavePanel()
        panel.nameFieldStringValue = name+"-"+Date.now.formatted(.iso8601.year().month().day())+".txt"
        panel.allowedContentTypes = [.plainText]
        guard panel.runModal() == .OK,let url = panel.url else {return}
        // Export the same filtered text shown on screen, never the raw game log.
        let text = entries.joined(separator:"\n")
            .replacingOccurrences(of:NSHomeDirectory(),with:"~")
            .replacingOccurrences(of:"/Users/"+NSUserName()+"/",with:"~/")
        do {
            try text.write(to:url,atomically:true,encoding:.utf8)
            store.show("日志已导出")
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private var game:some View {
        VStack(alignment:.leading,spacing:16) {
            HStack(spacing:16) {
                indicator
                VStack(alignment:.leading,spacing:1) {
                    Text("上一次游戏运行").font(.system(size:12)).opacity(0.82)
                    Text(title).font(.system(size:20,weight:.semibold))
                    Text(run.map{$0.id == $0.version ? $0.id:$0.id+" · "+$0.version} ?? "启动一次游戏后，这里会记录它的结局与日志。")
                        .font(.system(size:12.5)).opacity(0.82)
                }
                Spacer(minLength:0)
                if let duration {
                    Text(duration).font(.system(size:12)).padding(.horizontal,9).padding(.vertical,4)
                        .background(tone.opacity(0.18),in:Capsule())
                }
            }
            if let run {timeline(run)}
            gameActions
            if !store.output.isEmpty {
                Text(store.output.joined(separator:"\n")).textSelection(.enabled)
                    .font(.system(size:12,design:.monospaced)).fixedSize(horizontal:false,vertical:true)
                    .padding(12).frame(maxWidth:.infinity,alignment:.leading)
                    .background(style.paper.opacity(0.5),in:RoundedRectangle(cornerRadius:10))
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
        .alert("强制停止游戏？",isPresented:$stopping) {
            Button("取消",role:.cancel){}
            Button("停止",role:.destructive){store.stopGame()}
        } message:{Text("未保存的世界进度可能丢失。建议先从游戏菜单退出。")}
    }
    var body:some View {
        game
        VStack(alignment:.leading,spacing:14) {
            HStack(spacing:14) {
                Image(systemName:"doc.text").font(.system(size:22)).frame(width:44,height:44)
                    .background(style.selection,in:RoundedRectangle(cornerRadius:12))
                VStack(alignment:.leading,spacing:3) {
                    Text("PCLLF 启动器日志").font(.system(size:16,weight:.semibold))
                    Text("本次运行的任务记录 · \(store.taskHistory.count) 条").font(.system(size:12.5)).opacity(0.82)
                }
            }
            Text("仅导出本次运行记录。分享前请核对日志中的用户名、路径和服务器地址。")
                .font(.system(size:12)).opacity(0.82)
            HStack {
                Action(title:"导出启动器日志",prominent:true) {export(store.taskHistory,name:"PCLLF")}.disabled(store.taskHistory.isEmpty)
                Action(title:"查看任务记录") {store.nav.replace(.tools(.tasks))}
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
    }
}

private struct WorkbenchHelp:View {
    private struct Entry {
        let title,body,symbol:String
        let destination:Page
    }
    private let entries = [
        Entry(title:"第一次启动游戏",body:"在「下载 → \(ContentType.game.rawValue)」选择游戏版本和加载器。Forge 和 NeoForge 需先配置匹配的 Java，再确认运行官方安装器。",symbol:"arrow.down.to.line",destination:.download(.game)),
        Entry(title:"怎么更换实例？",body:"单击启动页左下角的四格按钮，选用需要的实例。齿轮只打开设置，查看详情不会改变启动目标。",symbol:"square.grid.2x2",destination:.library),
        Entry(title:"如何备份或恢复世界？",body:"请先退出游戏。选择实例后进入「存档」，备份或恢复世界。恢复将创建新的存档目录并保留原世界。",symbol:"externaldrive",destination:.settings(.backup)),
        Entry(title:"怎么选择 Java？",body:"可以按实例自动匹配 Java，或者在本机 Java 列表导入 JDK，也可以下载适用的 Apple Silicon 运行环境。",symbol:"cup.and.saucer",destination:.settings(.java)),
        Entry(title:"安装失败或游戏闪退",body:"在任务管理查看失败原因。启动日志会记录游戏输出和退出码。请检查实例选用的 Java，必要时在实例概览修复游戏文件。",symbol:"doc.text",destination:.tools(.console))
    ]
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var search = ""
    @State private var expanded = true
    @State private var selection:String?
    private var matches:[Entry] {
        let query = search.trimmingCharacters(in:.whitespacesAndNewlines)
        return entries.filter {query.isEmpty || ($0.title+$0.body).localizedCaseInsensitiveContains(query)}
    }
    private func row(_ entry:Entry)->some View {
        VStack(alignment:.leading,spacing:10) {
            Button {
                withAnimation(style.spring) {selection = selection == entry.title ? nil:entry.title}
            } label:{
                HStack(spacing:12) {
                    LauncherGlyph(symbol:entry.symbol,size:22)
                    Text(entry.title).font(.system(size:14,weight:.medium))
                    Spacer()
                    Image(systemName:"chevron.right").rotationEffect(.degrees(selection == entry.title ? 90:0))
                }.frame(minHeight:42)
            }.buttonStyle(Feedback())
            if selection == entry.title {
                Text(entry.body).font(.system(size:13)).opacity(0.86).fixedSize(horizontal:false,vertical:true)
                Action(title:"打开相关页面",symbol:"arrow.right") {store.nav.push(entry.destination)}
            }
        }.padding(.vertical,3)
    }
    var body:some View {
        VStack(spacing:7) {
            SettingsSearch(text:$search,prompt:"搜索帮助").frosted(radius:9)
                .padding(.top,12).padding(.leading,24).padding(.trailing,32)
            StackPage {
                VStack(alignment:.leading,spacing:5) {
                    Button {withAnimation(style.spring) {expanded.toggle()}} label:{
                        HStack {
                            Text(search.isEmpty ? "指南":"搜索结果").font(.system(size:15,weight:.semibold))
                            Spacer()
                            Image(systemName:"chevron.down").rotationEffect(.degrees(expanded ? 180:0))
                        }.frame(minHeight:36)
                    }.buttonStyle(Feedback())
                    if expanded {
                        if matches.isEmpty {Text("无搜索结果").opacity(0.8)}
                        ForEach(matches,id:\.title) {entry in row(entry)}
                    }
                }.padding(.horizontal,18).padding(.vertical,10).frosted(radius:14)
                DisclosureCard(title:"键盘快捷键") {
                    Setting(title:"切换主导航"){Text("⌘ 1 – 6")}
                    Setting(title:"执行启动操作"){Text("⌘ Return")}
                    Setting(title:"选择实例"){Text("⌘ O")}
                    Setting(title:"切换深浅色"){Text("⌘ ⇧ D")}
                }
            }
        }.onChange(of:search) {_ in expanded = true}
    }
}
