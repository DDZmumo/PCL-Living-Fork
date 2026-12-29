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
                AuthoredHelp()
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
