// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import Network
import AppKit

enum LobbySection:String, CaseIterable {
    case create = "创建房间", join = "加入房间", updates = "组件更新"
}

// Geometry from the three GlassTerracottaPage.SidebarItems, in a 24-unit viewbox.
private struct LobbyIcon:Shape {
    let section:LobbySection
    func path(in rect:CGRect)->Path {
        var p = Path()
        func contour(_ values:[CGFloat]) {
            p.move(to:CGPoint(x:values[0],y:values[1]))
            for i in stride(from:2,to:values.count,by:2) {
                p.addLine(to:CGPoint(x:values[i],y:values[i+1]))
            }
            p.closeSubpath()
        }
        switch section {
        case .create:
            contour([3,3,21,3,21,21,3,21])
            contour([5,5,5,19,19,19,19,5])
            contour([11,7,13,7,13,11,17,11,17,13,13,13,13,17,11,17,11,13,7,13,7,11,11,11])
        case .join:
            contour([11,3,21,3,21,21,11,21,11,19,19,19,19,5,11,5])
            contour([2,11,12,11,8.5,7.5,10,6,16,12,10,18,8.5,16.5,12,13,2,13])
        case .updates:
            contour([11,3,13,3,13,13.2,16.6,9.6,18,11,12,17,6,11,7.4,9.6,11,13.2])
            contour([4,19,20,19,20,21,4,21])
        }
        return p.applying(.init(scaleX:rect.width/24,y:rect.height/24))
    }
}

struct LobbySidebar:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Namespace private var track
    @State private var hover:LobbySection?
    var body:some View {
        VStack(alignment:.leading,spacing:2) {
            ForEach(LobbySection.allCases,id:\.self) {item in
                let active = store.lobbyPage == item
                Button {store.lobbyPage = item} label:{
                    HStack(spacing:10) {
                        LobbyIcon(section:item).fill(style.ink,style:FillStyle(eoFill:true))
                            .frame(width:18,height:18)
                        Text(NativeText.localized(item.rawValue)).font(.system(size:14))
                        Spacer()
                    }.padding(.horizontal,11).frame(height:33)
                        .background {
                            if active {
                                RoundedRectangle(cornerRadius:8).fill(style.selection)
                                    .matchedGeometryEffect(id:"flow",in:track)
                            } else if hover == item {
                                RoundedRectangle(cornerRadius:8).fill(style.ink.opacity(0.07))
                            }
                        }
                }.buttonStyle(Feedback()).accessibilityAddTraits(active ? .isSelected:[])
                    .onHover {hover = $0 ? item:nil}
            }
        }.animation(style.spring,value:store.lobbyPage).animation(style.fade,value:hover)
    }
}

private struct NetworkMark:Shape {
    func path(in rect:CGRect)->Path {
        let nodes = [CGPoint(x:12,y:5.5),CGPoint(x:5,y:17.5),CGPoint(x:19,y:17.5)]
        var p = Path()
        for i in nodes.indices {
            let a = nodes[i], b = nodes[(i+1)%3]
            let dx = b.x-a.x, dy = b.y-a.y
            let gap = 4.5/hypot(dx,dy)
            p.addEllipse(in:CGRect(x:a.x-2.9,y:a.y-2.9,width:5.8,height:5.8))
            p.move(to:CGPoint(x:a.x+gap*dx,y:a.y+gap*dy))
            p.addLine(to:CGPoint(x:b.x-gap*dx,y:b.y-gap*dy))
        }
        return p.applying(.init(scaleX:rect.width/24,y:rect.height/24))
    }
}

// Read reachability of the current local route. No rooms or remote servers are contacted.
private struct RouteReport {
    let ready,ipv4,ipv6,dns:Bool
    let interface:String
    init(_ path:NWPath) {
        ready = path.status == .satisfied
        ipv4 = path.supportsIPv4
        ipv6 = path.supportsIPv6
        dns = path.supportsDNS
        interface = !ready ? "无可用路径":path.usesInterfaceType(.wifi) ? "Wi-Fi":
            path.usesInterfaceType(.wiredEthernet) ? "以太网":path.usesInterfaceType(.cellular) ? "蜂窝网络":"其他网络"
    }

    static func current() async -> Self? {
        let reports = AsyncStream<RouteReport> {continuation in
            let monitor = NWPathMonitor()
            monitor.pathUpdateHandler = {path in
                continuation.yield(RouteReport(path))
                continuation.finish()
            }
            continuation.onTermination = {_ in monitor.cancel()}
            monitor.start(queue:DispatchQueue(label:"org.pcllf.workbench.path"))
        }
        for await report in reports {return report}
        return nil
    }
}

private struct LobbyDiagnostics:View {
    @Environment(\.workbench) private var style
    @State private var busy = false
    @State private var report:RouteReport?
    private func row(_ title:String,_ result:String,_ passed:Bool)->some View {
        HStack(spacing:7) {
            Image(systemName:passed ? "checkmark":"minus")
                .font(.system(size:9,weight:.semibold)).foregroundStyle(.white)
                .frame(width:17,height:17).background(passed ? Color(red:0.18,green:0.55,blue:0.34):.gray,in:Circle())
            Text(title)
            Spacer()
            Text(result).fontWeight(.medium).opacity(0.84)
        }.font(.system(size:12.5)).frame(minHeight:19).padding(.vertical,5)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            HStack(spacing:8) {
                Image(systemName:"waveform.path.ecg").font(.system(size:17))
                Text("网络诊断").font(.system(size:16,weight:.semibold))
                Spacer()
                Action(title:busy ? "检测中…":report == nil ? "开始检测":"重新检测") {busy = true}
                    .disabled(busy)
            }
            if let report {
                Text(report.ready ? "本机网络路径可用":"本机暂无可用网络路径")
                    .font(.system(size:14,weight:.semibold)).padding(.top,10)
            }
            Text("检查本机网络接口和协议支持情况，不测试房间或服务器的连通性。")
                .font(.system(size:12.5)).opacity(0.84).fixedSize(horizontal:false,vertical:true)
                .padding(.top,5).padding(.bottom,4)
            if let report {
                VStack(spacing:0) {
                    row("网络接口",report.interface,report.ready)
                    row("IPv4",report.ipv4 ? "可用":"不可用",report.ipv4)
                    row("IPv6",report.ipv6 ? "可用":"不可用",report.ipv6)
                    row("DNS",report.dns ? "已配置":"未配置",report.dns)
                }.padding(.horizontal,12).padding(.vertical,5)
                    .background(style.paper.opacity(0.44),in:RoundedRectangle(cornerRadius:10))
                    .padding(.top,9).transition(style.motion ? .opacity.combined(with:.offset(y:6)):.identity)
            }
        }.frame(maxWidth:.infinity,alignment:.leading)
            .task(id:busy) {
                guard busy else {return}
                let reading = await RouteReport.current()
                guard !Task.isCancelled else {return}
                withAnimation(style.spring) {report = reading;busy = false}
            }
    }
}

struct LobbyPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var visible = false
    @ObservedObject var live:LobbyController
    @State private var confirm:ComponentAction?
    @State private var hostWarning=false
    @State private var leaving=false
    private enum ComponentAction:String,Identifiable {
        case install="安装并启用",repair="重新安装",upgrade="安装并使用",rollback="恢复内置版本",remove="卸载组件"
        var id:Self {self}
    }
    @State private var previous = LobbySection.create
    private static let source = "https://github.com/burningtnt/Terracotta"
    private var join:Bool {store.lobbyPage == .join}
    private var unavailable:Bool {store.player.isDemo || store.needsAccount}

    var body:some View {
        GeometryReader {box in
            // GlassLauncherView reserves the floating action lane even when no task is active.
            let right:CGFloat = box.size.width >= 630 ? 67:32
            let width = min(920,box.size.width-24-right)
            ScrollView {
                VStack(spacing:14) {
                    if let issue=live.message {
                        HStack {
                            Text(issue).fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
                            Spacer()
                            IconAction(symbol:"xmark",help:"关闭"){live.message=nil}
                        }.padding(12).frosted()
                    }
                    if store.lobbyPage == .updates {updates}
                    else {
                        hero(width:width-48)
                        if let room=live.room,room.connected {members(room)}
                        else {guide}
                        if join && live.room?.active != true {ServerPage()}
                    }
                    footer
                }.frame(maxWidth:920).padding(.top,6).padding(.bottom,36)
                    .padding(.leading,24).padding(.trailing,right)
            }.id(store.lobbyPage)
                .transition(style.motion ? WorkbenchMotion.swap(direction:join ? 1:-1):.identity)
        }.animation(style.motion ? WorkbenchMotion.page:nil,value:store.lobbyPage)
            .animation(style.motion ? WorkbenchMotion.selection:nil,value:live.room?.state)
            .task {
                guard !store.preview else {return}
                await live.load(store.storage)
            }
            .alert(item:$confirm) {action in
                let removing=action == .remove
                let label=action == .upgrade ? live.latest?.available:live.component?.bundled
                let note=removing ? "将删除本工作台下载的陶瓦程序。已安装的独立客户端不会改变。":
                    "将从 burningtnt/Terracotta 官方发行页下载 Apple Silicon 组件 "+(label ?? "")+" 并校验 SHA-256。启用后，原版程序将在独立目录运行，使用本地接口与启动器通信。不会安装系统服务。"
                let run:()->Void = {
                    let command = action == .upgrade ? "upgrade":action == .rollback ? "rollback":removing ? "remove":"install"
                    live.modify(command,store:store,enable:action == .install)
                }
                return Alert(title:Text(NativeText.localized(action.rawValue)+(NativeText.active == "en" ? "?":"？")),message:Text(note),
                    primaryButton:removing ? .destructive(Text(NativeText.localized(action.rawValue)),action:run):.default(Text(NativeText.localized(action.rawValue)),action:run),
                    secondaryButton:.cancel(Text("取消")))
            }
            .alert("创建陶瓦房间？",isPresented:$hostWarning) {
                Button("取消",role:.cancel){}
                Button("开始创建"){live.change("host",player:store.player.name)}
            } message:{Text("陶瓦会查找已对局域网开放的 Minecraft 世界，并为持有邀请码的玩家提供连接。只把房间码分享给信任的好友。")}
            .alert("退出当前房间？",isPresented:$leaving) {
                Button("取消",role:.cancel){}
                Button("退出",role:.destructive){live.change("leave")}
            } message:{Text("此操作将断开当前联机通道。")}
            .onChange(of:store.lobbyPage) {page in
                if page != .updates {previous = page}
            }
            .onAppear {
                previous = join ? .join:.create
                withAnimation(style.motion ? .spring(response:0.6,dampingFraction:0.62):nil) {visible = true}
            }
    }

    private func hero(width:CGFloat)->some View {
        Group {
            if width >= 640 {
                HStack(spacing:19.5) {
                    room
                    Divider()
                    LobbyDiagnostics().frame(width:min(390,(width-40)*0.47))
                }
            } else {
                VStack(spacing:19.5) {room;Divider();LobbyDiagnostics()}
            }
        }.padding(.horizontal,24).padding(.top,20).padding(.bottom,26)
            .frame(maxWidth:.infinity).frosted(radius:20)
    }
    private var room:some View {
        VStack(spacing:0) {
            ZStack {
                Circle().fill(RadialGradient(colors:[style.ink.opacity(0.25),style.ink.opacity(0.09),.clear],
                                              center:.center,startRadius:0,endRadius:68))
                Circle().stroke(style.ink.opacity(0.12),lineWidth:3.5).frame(width:112,height:112)
                NetworkMark().stroke(style:StrokeStyle(lineWidth:2.2,lineCap:.round))
                    .frame(width:54,height:54).scaleEffect(visible || !style.motion ? 1:0.6)
            }.frame(width:136,height:136).accessibilityHidden(true)
            Text(headline).font(.system(size:22,weight:.semibold)).padding(.top,12)
            Text(live.activity ?? note).multilineTextAlignment(.center).font(.system(size:13.5)).opacity(0.85)
                .fixedSize(horizontal:false,vertical:true).padding(.horizontal,16).frame(maxWidth:520).padding(.top,6)
            if let value=live.room?.share {
                HStack {
                    Text(value).font(.system(size:17,weight:.semibold,design:.monospaced))
                        .lineLimit(2).truncationMode(.middle).textSelection(.enabled)
                    Spacer()
                    Action(title:"复制",symbol:"doc.on.doc"){copyText(value);store.show("已复制")}
                }.frame(maxWidth:460).padding(12).background(style.selection,in:RoundedRectangle(cornerRadius:11)).padding(.top,15)
            }
            if live.room?.state=="waiting" && join {
                HStack(spacing:8) {
                    TextField("输入 U/ 房间码",text:$live.code).glassInput()
                        .onSubmit {if !live.busy {live.change("join",player:store.player.name)}}
                    Action(title:"粘贴"){
                        if let text=NSPasteboard.general.string(forType:.string) {live.code=String(text.prefix(512))}
                    }
                }.frame(maxWidth:490).disabled(live.busy).padding(.top,16)
            }
            buttons.padding(.top,18)
        }.padding(.top,14).padding(.bottom,6).frame(maxWidth:.infinity)
    }
    private var headline:String {
        guard let room=live.room else {return "陶瓦联机"}
        if room.state=="waiting" {return join ? "加入好友的世界":"邀请好友来你的世界"}
        if room.connected {return room.hosting ? "房间已就绪":"已加入房间"}
        if room.state=="exception" {return "连接未完成"}
        return room.hosting ? "正在开设房间":"正在连接房主"
    }
    private var note:String {
        guard let room=live.room else {
            return live.component?.ready==true ? "启用本机组件后可创建或加入房间。":"首次启用需要下载陶瓦联机组件，支持 Apple Silicon。"
        }
        guard room.state=="waiting" else {return room.description}
        return join ? "粘贴房主分享的房间码，即可加入对方的世界。":"在游戏中对局域网开放存档后创建房间，再把房间码发给好友。"
    }
    private func primary(_ title:String,_ action:@escaping()->Void)->some View {
        Button(action:action) {
            Text(NativeText.localized(title)).font(.system(size:14.5,weight:.semibold)).foregroundStyle(style.paper)
                .padding(.horizontal,16).frame(minWidth:148,minHeight:42).background(style.ink,in:Capsule())
        }.buttonStyle(Feedback())
    }
    @ViewBuilder private var buttons:some View {
        VStack(spacing:9) {
            if let room=live.room {
                switch room.state {
                case "waiting":
                    if join {
                        primary("加入房间"){live.change("join",player:store.player.name)}
                            .disabled(live.code.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty)
                    } else {primary("创建房间"){hostWarning=true}}
                    Button("关闭陶瓦联机"){Task {await live.disconnect()}}.buttonStyle(Feedback())
                case "exception":
                    primary("返回大厅"){live.change("leave")}
                    Button("重新连接"){Task {await live.disconnect();live.enable(store.storage)}}.buttonStyle(Feedback())
                case "host-ok","guest-ok":
                    if let address=room.localAddress,store.running==nil {
                        primary(unavailable ? "管理游戏账号":"启动并加入"){
                            if unavailable {store.openAccounts(.microsoft)}
                            else if store.homeAction == .play {store.launch(server:address)}
                            else {store.startButton()}
                        }.disabled(store.locked)
                    }
                    Action(title:"退出房间",tone:.danger){leaving=true}
                default:Action(title:"取消连接",tone:.caution){live.change("leave")}
                }
            } else {
                primary(live.component?.ready==true ? "启用陶瓦联机":"安装并启用") {
                    if live.component?.ready==true {live.enable(store.storage)}
                    else {confirm = .install}
                }
            }
        }.disabled(live.busy || store.preview || store.isDownloading("terracotta:install"))
    }
    private func members(_ room:LobbyRoom)->some View {
        Surface(title:"房间成员（\(room.players.count)）") {
            if room.players.isEmpty {Text("正在等待玩家加入…").opacity(0.8)}
            ForEach(Array(room.players.enumerated()),id:\.offset){_,member in
                HStack(spacing:10) {
                    Image(systemName:"person.crop.circle.fill").font(.title2)
                    Text(verbatim:member.name).lineLimit(1)
                    Spacer()
                    if let kind=member.kind {InstanceChip(title:kind)}
                    if let vendor=member.vendor {Text(verbatim:vendor).font(.caption).opacity(0.8)}
                }.frame(minHeight:34)
            }
        }
    }

    private func step(_ number:Int,_ title:String,_ note:String,done:Bool = false,
                      action:String? = nil,invoke:@escaping ()->Void = {})->some View {
        HStack(spacing:14) {
            ZStack {
                Circle().stroke(style.ink.opacity(done || number == 1 ? 1:0.32),lineWidth:1.6)
                if done {
                    Circle().fill(style.ink)
                    Image(systemName:"checkmark").font(.system(size:12,weight:.bold)).foregroundStyle(style.paper)
                } else {Text(String(number)).font(.system(size:13,weight:.semibold))}
            }.frame(width:28,height:28)
            VStack(alignment:.leading,spacing:2) {
                Text(NativeText.localized(title)).font(.system(size:14,weight:done ? .regular:.medium))
                Text(NativeText.localized(note)).font(.system(size:12)).opacity(0.84).fixedSize(horizontal:false,vertical:true)
            }.frame(maxWidth:.infinity,alignment:.leading).padding(.vertical,10)
            if let action {Action(title:action,run:invoke).disabled(store.locked || store.scanning)}
        }.frame(minHeight:62)
    }

    private var guide:some View {
        VStack(alignment:.leading,spacing:0) {
            Text(join ? "加入好友的房间":"开房准备").font(.system(size:16,weight:.semibold))
            Text(join ? "支持独立陶瓦、HMCL 和 PCL CE 创建的标准 U/ 房间码。":"按顺序完成，陶瓦会自动找到你对局域网开放的世界。")
                .font(.system(size:12.5)).opacity(0.85).fixedSize(horizontal:false,vertical:true)
                .padding(.top,3).padding(.bottom,8)
            step(1,"选择游戏实例",store.current.map{"当前实例 · "+$0.title} ?? "尚未选择游戏实例",
                 done:store.current != nil,action:"选择实例") {store.nav.push(.library)}
            Divider()
            step(2,"启动游戏",unavailable ? "联机前请登录正版账号。":
                    (store.running == nil ? "使用当前实例进入游戏。":"游戏正在运行。"),
                 done:store.running != nil,action:unavailable ? "账号管理":store.homeAction.title) {
                if unavailable {store.openAccounts(.microsoft)} else {store.startButton()}
            }
            Divider()
            if join {
                step(3,"进入多人游戏","在服务器地址簿中单击「加入」可使用 Quick Play 直连，也可以在游戏中输入服务器地址。")
            } else {
                step(3,"进入存档并对局域网开放","进入存档后按 Esc，选择「对局域网开放」，然后在这里点击「创建房间」。")
            }
        }.padding(.horizontal,22).padding(.top,18).padding(.bottom,12)
            .frame(maxWidth:.infinity,alignment:.leading).frosted(radius:20)
    }
    @ViewBuilder private var updates:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("陶瓦联机组件").font(.system(size:16,weight:.semibold))
            if let component=live.component {
                HStack {
                    Text("v"+component.version).font(.system(size:28,weight:.bold))
                    InstanceChip(title:component.version == component.bundled ? "内置版本":"上游版本")
                    InstanceChip(title:"macOS ARM64")
                }
                Label(component.ready ? "文件完整":component.health=="missing" ? "尚未下载":"文件损坏，请修复",
                      systemImage:component.ready ? "checkmark.circle":"exclamationmark.triangle")
                HStack {
                    Action(title:"校验文件"){Task {await live.load(store.storage)}}.disabled(live.busy)
                    Action(title:component.ready ? "重新安装":"安装或修复",prominent:true){confirm = .repair}
                    if component.bundled != component.version {Action(title:"改回 "+component.bundled){confirm = .rollback}}
                    if component.health != "missing" {Action(title:"卸载",tone:.danger){confirm = .remove}}
                }.disabled(!live.canManage || store.preview || store.isDownloading("terracotta:install"))
                if !live.canManage {Text(NativeText.message(live.activity ?? "请先退出房间。")).font(.callout)}
            } else {Text(NativeText.message(live.activity ?? "等待校验")).opacity(0.8)}
            Action(title:"返回联机大厅"){store.lobbyPage = previous}
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:16)
        VStack(alignment:.leading,spacing:10) {
            Text("上游更新").font(.system(size:16,weight:.semibold))
            if let latest=live.latest,let version=latest.available {
                let newer=(live.component?.version ?? "").compare(version,options:.numeric) == .orderedAscending
                Text((newer ? "发现新版本 v":"上游版本 v")+version)
                if let notes=latest.notes,!notes.isEmpty {
                    Text(verbatim:notes).textSelection(.enabled).lineLimit(18).fixedSize(horizontal:false,vertical:true)
                }
                if newer {Action(title:"安装并使用",prominent:true){confirm = .upgrade}.disabled(!live.canManage)}
            }
            HStack {
                Action(title:"检查更新",symbol:"arrow.clockwise"){Task {await live.load(store.storage,checking:true)}}
                    .disabled(live.busy || store.preview)
                Action(title:"查看发布页",symbol:"arrow.up.right"){open(Self.source+"/releases")}
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:16)
    }
    private func open(_ address:String) {
        if let url = URL(string:address) {NSWorkspace.shared.open(url)}
    }
    private var footer:some View {
        VStack(spacing:4) {
            Text("Terracotta | 陶瓦联机 © Burning_TNT 与贡献者").font(.system(size:12))
            HStack {
                Button("联机帮助"){open("https://docs.hmcl.net/multiplayer/help.html")}
                Text("·")
                Button("项目与许可"){open(Self.source+"#%E8%AE%B8%E5%8F%AF")}
            }.buttonStyle(Feedback()).font(.system(size:12.5))
        }.padding(.horizontal,16).padding(.vertical,8).frosted().padding(.top,6)
    }
}
