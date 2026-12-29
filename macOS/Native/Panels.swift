// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct WorkbenchPanel:View {
    @EnvironmentObject private var store:WorkbenchStore
    let panel:Panel
    var title:String {
        switch panel {
        case .accounts:return "账号管理"
        case .install:return "安装游戏"
        case .project:return "资源详情"
        case .server:return "添加服务器"
        }
    }
    private var authorizing:Bool {panel.id == "accounts" && store.work != nil && store.work?.canCancel == true && store.authorizing}
    var body:some View {
        VStack(alignment:.leading,spacing:18) {
            HStack {
                Text(title).font(.system(size:20,weight:.semibold))
                Spacer()
                Button {
                    if authorizing {store.cancel()}
                    store.panel = nil
                } label:{Image(systemName:"xmark.circle.fill").font(.title2).foregroundStyle(.secondary)}
                .buttonStyle(.plain).keyboardShortcut(.cancelAction).accessibilityLabel("关闭")
            }
            switch panel {
            case .accounts:AccountPanel()
            case .install(let version):InstallForm(release:version)
            case .project(let project):ResourceForm(project:project)
            case .server:ServerForm()
            }
        }.frame(width:460,alignment:.leading).padding(24)
        .interactiveDismissDisabled(authorizing)
        .alert(item:$store.failure){Alert(title:Text("无法完成操作"),message:Text($0.text),dismissButton:.default(Text("知道了")))}
    }
}

private struct AccountPanel:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var removing:GameAccount?
    var body:some View {
        if store.authorizing {
            if let code = store.loginCode {
                Text("用浏览器打开 Microsoft 授权页，输入下方代码。完成授权后回到这里。")
                    .fixedSize(horizontal:false,vertical:true)
                HStack {
                    Text(code.userCode).font(.system(size:24,weight:.semibold,design:.monospaced)).textSelection(.enabled)
                    Spacer()
                    Action(title:"复制",symbol:"doc.on.doc"){copyText(code.userCode)}
                }
                Text("代码在 \(code.expiresAt.formatted(date:.omitted,time:.shortened)) 之前有效。请勿将它发给他人。").foregroundStyle(.secondary)
                HStack {
                    Action(title:"取消登录"){store.cancel()}
                    Spacer()
                    Action(title:"打开授权页",symbol:"safari",prominent:true){NSWorkspace.shared.open(code.verificationURL)}
                }
            } else {
                ProgressView("正在连接 Microsoft…").frame(maxWidth:.infinity)
            }
        } else {
            ScrollView {
                VStack(spacing:4) {
                    ForEach(store.players+[.demo]) {account in
                        HoverRow(selected:store.player.id == account.id) {
                            Button {
                                store.settings.playerID = account.id
                                store.panel = nil
                            } label:{
                                HStack(spacing:12) {
                                    Head(size:32)
                                    VStack(alignment:.leading,spacing:3) {
                                        Text(account.name).fontWeight(.semibold)
                                        Text(account.isDemo ? "试玩模式 · 无法联机":"Microsoft 账号").font(.caption).foregroundStyle(.secondary)
                                    }
                                    Spacer()
                                    if store.player.id == account.id {Image(systemName:"checkmark")}
                                }
                            }.buttonStyle(Feedback())
                            if !account.isDemo {IconAction(symbol:"minus.circle",help:"移除账号"){removing = account}}
                        }
                    }
                }
            }.frame(height:min(256,64*CGFloat(1+store.players.count))).disabled(store.locked)
            if store.accounts.isConfigured {
                Action(title:"登录 Microsoft 账号",symbol:"plus",prominent:true){store.signIn()}.disabled(store.locked)
            } else {
                ClientConfiguration()
            }
        }
        Color.clear.frame(height:0).alert(item:$removing) {account in
            Alert(title:Text("移除 \(account.name)？"),message:Text("这会从本机钥匙串移除该账号的登录信息。"),
                  primaryButton:.destructive(Text("移除")){store.removePlayer(account)},secondaryButton:.cancel(Text("取消")))
        }
    }
}

func copyText(_ text:String) {
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(text,forType:.string)
}

struct ServerPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var remove:SavedServer?
    @State private var join:SavedServer?
    var body:some View {
        StackPage {
            Surface(title:"服务器") {
                Setting(title:"地址簿",note:"使用当前实例直连支持 Quick Play 的服务器。") {
                    Action(title:"添加服务器",symbol:"plus",prominent:true){store.panel = .server}
                }
                if store.player.isDemo {
                    Divider()
                    Setting(title:"联机需要正版账号",note:"你可以先收藏或复制服务器地址。") {
                        Action(title:"账号管理"){store.panel = .accounts}
                    }
                } else if store.current?.ready != true {
                    Text("请先选择一个可启动的实例。").opacity(0.75)
                }
                ForEach(store.settings.servers) { server in
                    HoverRow {
                        Image(systemName:"network").font(.title2)
                        VStack(alignment:.leading,spacing:4) {
                            Text(server.name).fontWeight(.semibold).lineLimit(1)
                            Text(server.address).font(.caption).lineLimit(1).textSelection(.enabled)
                        }
                        Spacer()
                        IconAction(symbol:"doc.on.doc",help:"复制地址") {copyText(server.address);store.show("已复制服务器地址")}
                        IconAction(symbol:"trash",help:"移除服务器"){remove = server}
                        Action(title:"加入"){join = server}
                            .disabled(store.locked || store.scanning || store.player.isDemo || store.current?.ready != true)
                    }
                }
            }
            if store.settings.servers.isEmpty {
                EmptyViewHint(symbol:"network",title:"还没有服务器",note:"添加地址后，就可以从这里加入游戏。")
            }
        }
        .confirmationDialog("移除该服务器？",isPresented:Binding(get:{remove != nil},set:{if !$0 {remove = nil}}),presenting:remove) {server in
            Button("移除 "+server.name,role:.destructive){store.settings.servers.removeAll{$0.id == server.id}}
        }
        .alert(item:$join) {server in
            Alert(title:Text("加入 \(server.name)？"),message:Text("使用 \(store.current?.id ?? "") 连接 \(server.address)"),
                  primaryButton:.default(Text("启动并加入")){store.launch(server:server.address)}, secondaryButton:.cancel(Text("取消")))
        }
    }
}

private struct ServerForm:View {
    @EnvironmentObject var store:WorkbenchStore
    @State private var name = ""
    @State private var address = ""
    @State private var validating = false
    var body:some View {
        TextField("服务器名称（可选）",text:$name).textFieldStyle(.roundedBorder)
        TextField("域名或 IP，例如 play.example.org:25565",text:$address).textFieldStyle(.roundedBorder)
        HStack {
            Spacer()
            Action(title:"保存",prominent:true) {
                validating = true
                Task {
                    defer {validating = false}
                    do {try await store.saveServer(name.trimmingCharacters(in:.whitespaces),address)}
                    catch {store.failure = Message(text:error.localizedDescription)}
                }
            }.disabled(validating || address.isEmpty || name.count>80)
        }
    }
}

struct ClientConfiguration:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var value = ""
    var body:some View {
        VStack(alignment:.leading,spacing:8) {
            Text("Microsoft 登录").fontWeight(.semibold)
            Text("使用你已获 Minecraft 授权且支持设备代码流的公开客户端 ID。不要输入密码、密钥或令牌。更换 ID 会切回试玩账号。")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            HStack {
                TextField("应用程序（客户端）ID",text:$value).textFieldStyle(.roundedBorder)
                Action(title:"应用") {store.useClient(value)}.disabled(store.locked || store.readingAccounts || store.preview || value == (store.settings.microsoftClientID ?? ""))
            }
        }.onAppear {value = store.settings.microsoftClientID ?? ""}
    }
}
