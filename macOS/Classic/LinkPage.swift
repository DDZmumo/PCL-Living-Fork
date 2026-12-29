// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct LinkPage:View {
    @EnvironmentObject private var desk:Desk
    var body:some View {LobbyView(lobby:desk.lobby)}
}
struct LinkSettings:View {
    @EnvironmentObject private var desk:Desk
    var body:some View {
        LFScroll {
            LFCard(classic.title("PageSetupLink","CardArgument","连接选项")){
                VStack(alignment:.leading,spacing:10) {
                    FieldLine(name:"陶瓦联机"){Text("Terracotta 0.4.2 · macOS arm64")}
                    ActionButton("返回联机大厅",primary:true){desk.lobby.updates = false;desk.change(.link)}
                    ActionButton("组件更新"){desk.lobby.updates = true;desk.change(.link)}
                }
            }
        }
    }
}
private struct LobbyView:View {
    @EnvironmentObject private var desk:Desk
    @ObservedObject var lobby:LinkLobby
    var p:Palette {Palette(light:desk.isLight)}
    var player:String {desk.accountLabel == "未登录" ? "":desk.accountLabel}
    var caption:String {
        if !lobby.active {return "未启用"}
        if lobby.waiting {return "陶瓦联机已就绪"}
        if lobby.connected {return "已连接"}
        return lobby.state == "exception" ? "已中断":"连接中"
    }
    var body:some View {
        LFScroll {
            if lobby.updates {updates}
            else {
                LFCard("陶瓦联机",padding:18){
                    VStack(alignment:.leading,spacing:14){
                        HStack(alignment:.top){
                            VStack(alignment:.leading,spacing:8){
                                Text(lobby.title).font(.system(size:20,weight:.semibold)).foregroundStyle(p.tone("2"))
                                Text(lobby.message).lineSpacing(3).fixedSize(horizontal:false,vertical:true)
                            }
                            Spacer()
                            HStack(spacing:7){
                                Circle().fill(lobby.active ? p.success:p.muted).frame(width:7,height:7)
                                Text(caption).font(.system(size:12)).foregroundStyle(p.muted)
                            }
                        }
                        if !lobby.isIdle {ProgressView().controlSize(.small)}
                        actions.disabled(!lobby.isIdle)
                    }
                }
                if lobby.waiting {guide}
                if lobby.connected {members}
            }
            if !lobby.problem.isEmpty {
                LFCard{Text(lobby.problem).foregroundStyle(p.warning).lineSpacing(4).textSelection(.enabled)}
            }
            HStack(spacing:10) {
                Button("联机帮助"){desk.openLink("https://docs.hmcl.net/multiplayer/help.html")}
                Text("·")
                Button("项目与许可"){desk.openLink(LinkLobby.upstream+"#许可")}
                if lobby.installed && lobby.isIdle && !lobby.connected {
                    Text("·")
                    Button("卸载组件"){uninstall()}
                }
                Spacer()
                Text("Terracotta | 陶瓦联机 © Burning_TNT 与贡献者").foregroundStyle(p.muted)
            }.buttonStyle(.plain).foregroundStyle(p.tint).font(.system(size:12)).padding(.horizontal,8)
        }.onAppear{lobby.checkLocal(desk.layout)}
    }
    @ViewBuilder var actions:some View {
        if !lobby.active {
            HStack(spacing:10){
                ActionButton(lobby.installed ? "启用陶瓦联机":"下载并启用",primary:true){lobby.component(desk)}
                ActionButton("组件更新"){lobby.updates = true}
            }
        } else if lobby.waiting {
            HStack {
                ActionButton("创建房间",primary:!lobby.join){lobby.join = false}
                ActionButton("加入房间",primary:lobby.join){lobby.join = true}
                Spacer()
                ActionButton("组件更新"){lobby.updates = true}
            }
        } else if lobby.connected {
            HStack(spacing:12) {
                Text(lobby.share).font(.system(size:19,design:.monospaced)).textSelection(.enabled)
                ActionButton("复制"){
                    NSPasteboard.general.clearContents();NSPasteboard.general.setString(lobby.share,forType:.string)
                    desk.notify("已复制。")
                }
                Spacer()
                if !lobby.host {ActionButton("启动游戏",primary:true){desk.launch()}}
                ActionButton("退出房间"){lobby.command("leave",player:player)}
            }
        } else {
            ActionButton(lobby.state == "exception" ? "返回大厅":"取消连接"){lobby.command("leave",player:player)}
        }
    }
    var updates:some View {
        LFCard("组件更新"){
            VStack(alignment:.leading,spacing:12){
                Text("陶瓦联机 0.4.2").font(.system(size:16,weight:.semibold)).foregroundStyle(p.tint)
                Text(lobby.installed ? "已安装 · macOS arm64":"未安装").foregroundStyle(p.muted)
                HStack{
                    ActionButton("查看发布页"){desk.openLink(LinkLobby.upstream+"/releases/tag/v0.4.2")}
                    ActionButton("安装并使用"){chooseArchive()}
                    ActionButton("校验文件"){lobby.component(desk,verify:true)}.disabled(!lobby.installed)
                }
                HStack {
                    ActionButton("修复组件",primary:true){lobby.component(desk,repair:true)}
                    ActionButton("返回联机大厅"){lobby.updates = false}
                }
                if !lobby.isIdle {Text(lobby.progress)}
            }.disabled(!lobby.isIdle || (lobby.active && !lobby.waiting))
        }
    }
    var guide:some View {
        LFCard(lobby.join ? "加入好友的房间":"开房准备"){
            VStack(alignment:.leading,spacing:14){
                Text(lobby.join ? "支持独立陶瓦、HMCL 与 PCL CE 创建的标准 U/ 房间码。":"按顺序完成，陶瓦会自动找到你对局域网开放的世界。")
                    .foregroundStyle(p.muted)
                HStack {
                    Text("1   选择游戏实例")
                    Text(desk.current?.name ?? "尚未选择游戏版本").lineLimit(1).foregroundStyle(p.muted)
                    Spacer()
                    ActionButton("选择实例"){desk.change(.library)}
                }
                if lobby.join {
                    HStack {
                        Text("2   房间码")
                        SearchBox(prompt:"粘贴房主分享的 U/ 开头房间码",text:$lobby.code)
                        ActionButton("粘贴"){lobby.code = String((NSPasteboard.general.string(forType:.string) ?? "").trimmed.prefix(512))}
                        ActionButton("加入房间",primary:true){lobby.command("join",player:player)}.disabled(lobby.code.trimmed.isEmpty)
                    }
                    HStack {Text("3   进入多人游戏");Spacer();ActionButton("启动游戏"){desk.launch()}}
                } else {
                    HStack {Text("2   进入存档并对局域网开放");Spacer();ActionButton("启动游戏"){desk.launch()}}
                    HStack {Text("3   创建房间");Spacer();ActionButton("创建房间",primary:true){lobby.command("create",player:player)}}
                }
            }.disabled(!lobby.isIdle)
        }
    }
    var members:some View {
        let users = lobby.room.list("profiles")
        return LFCard("房间成员"){
            ForEach(users.indices,id:\.self){i in
                HStack {
                    LFIcon("PersonLogo",20)
                    Text(users[i].str("name"))
                    Spacer()
                    Text(users[i].str("vendor")).foregroundStyle(p.muted)
                }.frame(height:38)
            }
        }
    }
    func chooseArchive(){
        let panel = NSOpenPanel()
        panel.title = "安装并使用";panel.message = "terracotta-0.4.2-macos-arm64-pkg.tar.gz"
        if panel.runModal() == .OK,let url = panel.url {lobby.component(desk,repair:true,archive:url)}
    }
    func uninstall(){
        guard desk.confirm("卸载陶瓦组件","卸载组件会退出当前联机房间。",ok:"卸载") else {return}
        Task {
            await lobby.shutdown()
            desk.orReport {
                let url = try lobby.folder(desk.layout).confined(LinkLobby.file)
                if url.exists {try fs.trashItem(at:url,resultingItemURL:nil)}
                lobby.checkLocal(desk.layout);lobby.problem = ""
            }
        }
    }
}
