// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

enum AccountMode:String,CaseIterable {
    case microsoft = "正版", offline = "离线", external = "外置登录"
}
struct LocalPlayer:Codable,Equatable {
    let id,name:String
    var account:GameAccount {GameAccount(id:id,name:name,isDemo:true)}
}
struct LoginSite:Identifiable,Codable,Equatable {
    let name,address:String
    var id:String {address}
}

extension WorkbenchStore {
    var localPlayers:[LocalPlayer] {settings.offlineProfiles ?? []}
    var offlineChoices:[GameAccount] {[GameAccount.demo] + localPlayers.map(\.account)}
    func openAccounts(_ mode:AccountMode? = nil,for instance:String? = nil) {
        guard panel == nil else {return}
        skinLibraryOpen = false
        nav.accountTarget = instance
        accountMode = mode ?? (authorizing ? .microsoft:needsAccount ?
            (workspacePlayerID.hasPrefix("external:") ? .external:.microsoft):player.mode)
        nav.accountsVisible = true
    }
    func toggleAccounts() {
        if nav.accountsVisible {nav.accountsVisible = false}
        else {openAccounts()}
    }
    func goBack() {
        if nav.accountsVisible && skinLibraryOpen {skinLibraryOpen = false}
        else {nav.back()}
    }
    func saveLocal(_ name:String,editing:GameAccount? = nil,uuid:String = "") async throws {
        guard !locked else {return}
        let value:LocalPlayer = try await Core.call(.identity,["name":name,"uuid":uuid])
        guard !locked else {return}
        var all = localPlayers
        let others = all.filter {$0.id != editing?.id}
        guard !players.contains(where:{$0.id == value.id}),
              !others.contains(where:{$0.id == value.id || $0.name.caseInsensitiveCompare(value.name) == .orderedSame}),
              value.name.caseInsensitiveCompare(GameAccount.demo.name) != .orderedSame || editing == GameAccount.demo
        else {throw WorkbenchError("此玩家名或 UUID 已在使用。")}
        var updated = settings
        if let editing,let i = all.firstIndex(where:{$0.id == editing.id}) {
            all[i] = value
            if let picture = updated.cardImages?.removeValue(forKey:editing.id) {updated.cardImages?[value.id] = picture}
            if updated.playerID == editing.id {updated.playerID = value.id}
        } else {
            all.append(value)
        }
        updated.offlineProfiles = all
        if let editing {
            for (key,entry) in updated.overrides where entry.playerID == editing.id {updated.overrides[key]?.playerID = value.id}
        }
        settings = updated
        if editing == nil {usePlayer(value.id)}
    }
    func deleteLocal(_ account:GameAccount) {
        guard account.mode == .offline,account != .demo,!locked else {return}
        var updated = settings
        updated.offlineProfiles?.removeAll {$0.id == account.id}
        updated.cardImages?[account.id] = nil
        if updated.playerID == account.id {updated.playerID = GameAccount.demo.id}
        settings = updated
    }
    func choosePicture(for account:GameAccount) {
        let picker = NSOpenPanel()
        picker.allowedContentTypes = [.png,.jpeg,.heic]
        picker.title = NativeText.localized("自定义卡片背景")
        guard picker.runModal() == .OK,let url = picker.url else {return}
        guard let length = try? url.resourceValues(forKeys:[.fileSizeKey]).fileSize,length <= 32*1024*1024,
              NSImage(contentsOf:url) != nil else {failure = Message(text:"请选择不超过 32 MB 的图片。");return}
        var images = settings.cardImages ?? [:]
        images[account.id] = url.path
        settings.cardImages = images
    }
}

struct PlayerHead:View {
    @EnvironmentObject private var store:WorkbenchStore
    let account:GameAccount
    let size:CGFloat
    var square = false
    @State private var picture:NSImage?
    var body:some View {
        Group {
            if let picture {
                Image(nsImage:picture).resizable().interpolation(.none)
                    .frame(width:size,height:size)
                    .clipShape(RoundedRectangle(cornerRadius:square ? 0:size/7))
            } else {Head(size:size,square:square)}
        }.task(id:account.id+"#"+String(store.appearanceRevision)) {
            picture = nil
            guard !store.preview else {return}
            guard account.mode == .offline else {picture = AccountPortrait.get(account);return}
            let folder = store.storage.directory.appendingPathComponent("SkinLibrary")
            guard FileManager.default.fileExists(atPath:folder.path) else {return}
            let skin:Wardrobe? = try? await Core.call(.skins,["root":store.storage.directory.path,"player":account.name])
            guard !Task.isCancelled,let skin,let id = skin.active,skin.entries.contains(where:{$0.id == id}) else {return}
            picture = SkinPreview.head(URL(fileURLWithPath:skin.folder).appendingPathComponent(id))
        }
    }
}

struct CardPicture:View {
    @EnvironmentObject private var store:WorkbenchStore
    let account:GameAccount
    @State private var image:NSImage?
    var body:some View {
        let path = store.settings.cardImages?[account.id]
        GeometryReader {bounds in
            if let image {
                Image(nsImage:image).resizable().scaledToFill()
                    .frame(width:bounds.size.width,height:bounds.size.height).clipped()
                    .overlay(LinearGradient(colors:[.black.opacity(0.19),.black.opacity(0.52)],startPoint:.top,endPoint:.bottom))
            }
        }.allowsHitTesting(false).task(id:path) {
            image = nil
            guard let path,path.hasPrefix("/") else {return}
            let bytes = await Task.detached { () -> Data? in
                let url = URL(fileURLWithPath:path)
                guard let size = try? url.resourceValues(forKeys:[.fileSizeKey]).fileSize,size <= 32*1024*1024 else {return nil}
                return try? Data(contentsOf:url,options:.mappedIfSafe)
            }.value
            guard !Task.isCancelled else {return}
            image = bytes.flatMap(NSImage.init(data:))
        }
    }
}

struct RailIdentity:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let expanded:Bool
    var body:some View {
        ZStack {
            if expanded {CardPicture(account:store.player)}
            VStack(alignment:.leading,spacing:0) {
                PlayerHead(account:store.player,size:32)
                if expanded {
                    Text(store.player.name).font(.system(size:14,weight:.semibold)).lineLimit(1).padding(.top,14)
                    Text(NativeText.localized(store.player.methodTitle)).font(.system(size:12)).lineLimit(1).opacity(0.82).padding(.top,3)
                }
            }.frame(maxWidth:.infinity,alignment:expanded ? .leading:.center)
                .padding(.horizontal,expanded ? 16:0)
                .foregroundStyle(expanded && store.settings.cardImages?[store.player.id] != nil ? Color.white:style.ink)
        }.frame(height:expanded ? 116:64).frosted(rail:true)
    }
}

struct AccountPill:View {
    @Environment(\.workbench) private var style
    @State private var over = false
    let text:String
    var primary = false
    var selected = false
    let action:()->Void
    var body:some View {
        Button(action:action) {
            Text(NativeText.localized(text)).font(.system(size:13.5,weight:primary ? .semibold:.regular)).lineLimit(1)
                .foregroundStyle(primary ? style.paper:style.ink)
                .padding(.horizontal,16).frame(height:34)
                .background(primary ? style.ink:style.ink.opacity(selected ? 0.17:0.09),in:Capsule())
                .overlay(Capsule().fill(style.ink.opacity(over ? 0.08:0)))
        }.buttonStyle(Feedback()).onHover{over = $0}.animation(style.fade,value:over)
    }
}

struct AccountIcon:View {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    @State private var over = false
    let icon:String
    let title:String
    var size:CGFloat = 38
    var primary = false
    let action:()->Void
    var body:some View {
        let hover = over && enabled
        Button(action:action) {
            LauncherGlyph(symbol:icon,size:size*0.45)
                .foregroundStyle(primary ? style.paper:style.ink)
                .frame(width:size,height:size)
                .background(style.ink.opacity(primary ? (hover ? 0.86:1):(hover ? 0.18:0.09)),in:Circle())
                .contentShape(Circle())
        }.buttonStyle(Feedback()).help(NativeText.localized(title)).accessibilityLabel(NativeText.localized(title))
            .onHover {over = $0}.animation(style.fade,value:hover)
    }
}

struct AccountWorkspace:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var configuration = false
    @State private var visible = false
    @State private var addingSite = false
    @State private var server = ""
    @State private var siteName = ""
    @State private var selectedSite:LoginSite?
    @State private var choosingAccount:String?
    @State private var removing:LoginSite?
    private var mode:AccountMode {store.accountMode}
    private var focusedSite:LoginSite? {
        let active = store.externalProfiles.first{$0.id == store.workspacePlayerID}
        let sites = store.settings.verificationSites ?? []
        return selectedSite.flatMap{sites.contains($0) ? $0:nil} ?? sites.first{$0.id == active?.site} ?? sites.first
    }
    private var choices:[GameAccount] {
        switch mode {
        case .microsoft:return store.players
        case .offline:return store.offlineChoices
        case .external:
            let address = focusedSite?.id
            return store.externalProfiles.filter{$0.site == address && (choosingAccount == nil || $0.accountID == choosingAccount)}.map(\.player)
        }
    }
    private func focusSite() {
        let active = store.externalProfiles.first{$0.id == store.workspacePlayerID}
        let sites = store.settings.verificationSites ?? []
        selectedSite = sites.first{$0.id == active?.site} ?? sites.first
    }
    private var identity:GameAccount? {choices.first(where:{$0.id == store.workspacePlayerID})}
    private var showSetup:Bool {configuration && mode == .microsoft && !store.accounts.isConfigured}
    var body:some View {
        GeometryReader {box in
            let t = max(0,min(1,(box.size.width+86-900)/60))
            let inset = 16+8*t
            let width = 284+20*t-inset
            ZStack {
                if store.skinLibraryOpen {
                    SkinLibraryPage(side:width,inset:inset)
                        .transition(style.motion ? .opacity.combined(with:.scale(scale:1.04)):.identity)
                } else {
                    HStack(spacing:inset) {
                        side.frame(width:width).frosted()
                            .modifier(WorkbenchMotion.AccountLayer(animatableData:visible ? 1:0,side:true))
                        AccountDeck(mode:mode,accounts:choices,configuration:$configuration,site:focusedSite,choosingAccount:$choosingAccount)
                            .id(choosingAccount)
                            .modifier(WorkbenchMotion.AccountLayer(animatableData:visible ? 1:0,side:false))
                    }.padding(inset)
                        .transition(style.motion ? .opacity.combined(with:.scale(scale:0.94)):.identity)
                }
            }.frame(width:box.size.width,height:box.size.height)
        }
        .animation(style.motion ? WorkbenchMotion.side:nil,value:store.skinLibraryOpen)
        .onAppear {focusSite();withAnimation(style.motion ? WorkbenchMotion.side:nil) {visible = true}}
        .onChange(of:mode) {_ in configuration = false;addingSite = false;choosingAccount=nil;if mode == .external {focusSite()}}
        .animation(style.motion ? WorkbenchMotion.side:nil,value:choosingAccount)
        .onChange(of:store.accounts.isConfigured) {_ in configuration = false}
        .alert(item:$removing) { site in
            Alert(title:Text(NativeText.format("移除 {0}？",site.name)),message:Text("同时移除此站点在本机保存的角色和会话。网站账号不受影响。"),
                  primaryButton:.destructive(Text("移除")) {
                store.perform("移除验证服务器",cancellable:false) { _ in
                    for profile in store.externalProfiles.filter({$0.site == site.id}) {
                        guard store.externalProfiles.contains(profile) else {continue}
                        try await store.externalAccounts.remove(profile,revoke:false)
                        store.forgetExternal(accountID:profile.accountID)
                    }
                    store.settings.verificationSites?.removeAll{$0.id == site.id}
                    if selectedSite == site {focusSite()}
                    return "已移除验证服务器"
                }
            },secondaryButton:.cancel(Text("取消")))
        }
    }
    private var side:some View {
        VStack(alignment:.leading,spacing:0) {
            Text("游戏账号").font(.system(size:20,weight:.semibold))
            HStack(spacing:6) {
                ForEach(AccountMode.allCases,id:\.self) {method in
                    AccountPill(text:method.rawValue,primary:mode == method) {
                        guard !store.authorizing else {return}
                        store.accountMode = method
                    }.accessibilityAddTraits(mode == method ? .isSelected:[])
                }
            }.padding(.top,14)
            ZStack {
                if mode == .external && choosingAccount != nil {
                    VStack(spacing:12) {
                        Image(systemName:"person.2").font(.system(size:29,weight:.medium))
                            .frame(width:84,height:84).background(style.selection,in:RoundedRectangle(cornerRadius:14))
                        Text("等待选择角色").font(.system(size:19,weight:.semibold))
                        Text((focusedSite?.name ?? "")+NativeText.format(" · {0} 个角色",choices.count)).font(.callout).lineLimit(2)
                        Text("在右侧选择要使用的角色").font(.caption).opacity(0.8)
                        AccountPill(text:"返回外置登录"){choosingAccount=nil}.disabled(store.locked)
                    }.transition(style.motion ? .opacity.combined(with:.offset(y:12)):.identity)
                }
                else if mode == .external {sites.disabled(store.locked)}
                else if store.authorizing {authorization}
                else if showSetup {
                    VStack(alignment:.leading,spacing:16) {
                        AccountIcon(icon:"chevron.left",title:"返回",size:32){configuration = false}
                        ClientConfiguration()
                    }
                } else {
                    VStack(spacing:0) {
                        if let identity {
                            PlayerHead(account:identity,size:84,square:true).shadow(color:.black.opacity(0.28),radius:14,y:4)
                        } else {
                            Text("?").font(.system(size:30,weight:.semibold)).frame(width:84,height:84)
                                .background(style.selection,in:RoundedRectangle(cornerRadius:14))
                        }
                        Text(identity?.name ?? NativeText.localized("未登录")).font(.system(size:19,weight:.semibold)).lineLimit(1).padding(.top,14)
                        Text(mode == .offline ? "离线账号 · 试玩" : identity == nil ? "正版账号 · 未登录":"正版账号 · Microsoft")
                            .font(.system(size:12.5)).opacity(0.83).padding(.top,4)
                    }.id(identity?.id ?? "none")
                }
            }.frame(maxWidth:.infinity,maxHeight:.infinity)
                .id(mode).transition(style.motion ? .opacity.combined(with:.scale(scale:0.95)):.identity)
                .animation(style.motion ? WorkbenchMotion.side:nil,value:identity?.id)
            if mode != .external && !store.authorizing && !showSetup {
                HStack(spacing:10) {
                    Spacer(minLength:0)
                    AccountIcon(icon:"tshirt",title:"皮肤库") {store.skinLibraryOpen = true}
                    if mode == .microsoft && identity != nil {
                        AccountIcon(icon:"pencil",title:"修改信息") {NSWorkspace.shared.open(URL(string:"https://www.minecraft.net/msaprofile")!)}
                    }
                    Spacer(minLength:0)
                    if mode == .microsoft && identity != nil {
                        AccountIcon(icon:"rectangle.portrait.and.arrow.right",title:"切换账号") {
                            store.usePlayer(GameAccount.demo.id)
                        }.disabled(store.locked)
                    }
                }
            }
        }.padding(.horizontal,16).padding(.top,18).padding(.bottom,14)
            .animation(style.motion ? WorkbenchMotion.side:nil,value:mode)
    }
    private var authorization:some View {
        VStack(spacing:15) {
            if let code = store.loginCode {
                Text("使用浏览器完成 Microsoft 登录").fontWeight(.medium)
                Text(code.userCode).font(.system(size:21,weight:.semibold,design:.monospaced)).textSelection(.enabled)
                HStack {
                    AccountPill(text:"复制代码"){copyText(code.userCode)}
                    AccountPill(text:"打开授权页",primary:true){NSWorkspace.shared.open(code.verificationURL)}
                }
                Text("请勿将授权码发给他人。").font(.caption)
            } else {ProgressView("正在连接 Microsoft…")}
            AccountPill(text:"取消登录"){store.cancel()}
        }
    }
    @ViewBuilder private var sites:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                if addingSite {AccountIcon(icon:"chevron.left",title:"返回",size:30){addingSite = false}}
                Text(addingSite ? "添加验证服务器":"外置登录").font(.system(size:16,weight:.semibold))
            }
            if addingSite {
                TextField("服务器名称",text:$siteName).glassInput()
                TextField("HTTPS 地址或站点登录链接",text:$server).glassInput()
                    .dropDestination(for:String.self) {values,_ in
                        guard let value = values.first,value.utf8.count < 8192 else {return false}
                        server = value
                        return true
                    }
                AccountPill(text:"添加",primary:true){addServer()}.disabled(server.isEmpty)
                Spacer()
            } else {
                let all = store.settings.verificationSites ?? []
                if all.isEmpty {
                    Spacer()
                    VStack(spacing:10) {
                        Image(systemName:"tray").font(.system(size:36,weight:.light))
                        Text("还没有添加验证服务器").font(.system(size:12))
                    }.frame(maxWidth:.infinity)
                    Spacer()
                } else {
                    ScrollView {
                        ForEach(all) {site in
                            HStack {
                                Button {withAnimation(style.spring) {selectedSite = site}} label:{
                                    VStack(alignment:.leading) {
                                        Text(site.name).fontWeight(.medium)
                                        Text(site.address).font(.caption).opacity(0.75).lineLimit(1)
                                    }.frame(maxWidth:.infinity,alignment:.leading)
                                }.buttonStyle(Feedback())
                                if selectedSite == site { Image(systemName:"checkmark") }
                                IconAction(symbol:"xmark",help:"移除",size:26){removing = site}.disabled(store.locked || store.preview)
                            }.padding(.vertical,5)
                        }
                    }
                }
                HStack(spacing:24) {
                    VStack(spacing:6) {
                        AccountIcon(icon:"plus",title:"添加验证服务器",size:42,primary:true){server = "";siteName = "";addingSite = true}
                        Text("添加验证服务器").font(.system(size:12))
                    }
                    if identity != nil {
                        VStack(spacing:6) {
                            AccountIcon(icon:"tshirt",title:"皮肤库",size:42){store.skinLibraryOpen = true}
                            Text("皮肤库").font(.system(size:12))
                        }
                    }
                }.frame(maxWidth:.infinity)
                if let site = selectedSite,let url = URL(string:site.address),url.scheme == "https",url.user == nil,url.password == nil {
                    AccountPill(text:"打开验证服务器"){NSWorkspace.shared.open(url)}.frame(maxWidth:.infinity)
                }
            }
        }.padding(.top,18)
    }
    private func addServer() {
        struct Validated:Decodable {let address,host:String}
        Task {
            do {
                let value:Validated = try await Core.call(.identity,["server":server])
                var sites = store.settings.verificationSites ?? []
                guard !sites.contains(where:{$0.address == value.address}) else {throw WorkbenchError("验证服务器已经添加。")}
                let name = siteName.trimmingCharacters(in:.whitespaces)
                guard name.count <= 60,!name.contains(where:\.isNewline) else {throw WorkbenchError("验证服务器名称不能换行，最多 60 个字符。")}
                let item = LoginSite(name:name.isEmpty ? value.host:name,address:value.address)
                sites.append(item)
                store.settings.verificationSites = sites
                selectedSite = item
                addingSite = false
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
}
