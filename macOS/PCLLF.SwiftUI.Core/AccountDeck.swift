// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

// GlassAccountWorkspace.LayoutDeck. The outer layers converge on a fixed
// edge as the number of accounts grows, leaving both arrow columns clear.
struct DeckMetrics {
    let width,height,spread,nearStrip,step:CGFloat
    static func scale(_ depth:CGFloat)->CGFloat {0.6 + 0.4 * pow(0.65,depth)}
    init(_ size:CGSize) {
        let available = max(0,size.width - 100)
        width = min(available,min(380,max(192,(available - 12)/2.5)))
        height = min(max(1,size.height - 24),min(540,max(388,width*1.45)))
        spread = min(width*1.2,max(0,(available - width)/2 - 6))
        let first = spread * 0.6 / (1-pow(0.4,4.0))
        nearStrip = min(spread,max(first,Self.scale(1)*(width+84)/2+8))
        step = min(266,max(92,width/2 + nearStrip - Self.scale(1)*width/2))
    }
    func shift(_ distance:CGFloat)->CGFloat {
        let depth = min(4,distance)
        let edge = depth <= 1 ? nearStrip*(1-pow(0.4,depth))/0.6 :
            nearStrip+(spread-nearStrip)*(1-pow(0.4,depth-1))/(1-pow(0.4,3))
        return width/2 + edge - Self.scale(depth)*width/2
    }
}

private struct DeckPose:AnimatableModifier {
    let metrics:DeckMetrics
    var animatableData:CGFloat
    func body(content:Content)->some View {
        let rank = animatableData
        let depth = min(4,abs(rank))
        content
            .overlay(RoundedRectangle(cornerRadius:18).fill(.black.opacity(0.06*min(depth,3))).allowsHitTesting(false))
            .shadow(color:.black.opacity(0.22),radius:12,y:6)
            .scaleEffect(DeckMetrics.scale(depth))
            .offset(x:(rank < 0 ? -1:1)*metrics.shift(abs(rank)))
            .opacity(max(0,min(1,5-abs(rank))))
    }
}

struct AccountDeck:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let mode:AccountMode
    let accounts:[GameAccount]
    @Binding var configuration:Bool
    var site:LoginSite?
    @Binding var choosingAccount:String?
    @State private var index = 0
    @State private var drag:CGFloat = 0
    @State private var entry = false
    @State private var editing:GameAccount?
    @State private var remove:GameAccount?
    @State private var newID = ""
    @State private var removingSiteAccount:ExternalProfile?
    private var count:Int {max(1,accounts.count+(choosingAccount == nil ? 1:0))}
    private var front:Int {min(index,count-1)}
    private var spring:Animation? {style.motion ? .spring(response:0.42,dampingFraction:0.82):nil}
    var body:some View {
        VStack(spacing:0) {
            ZStack {
                HStack {
                    Text(choosingAccount != nil ? "选择角色":mode == .external ? "切换角色":store.nav.accountTarget == nil ? "切换账号":"选择账号")
                        .font(.system(size:22,weight:.semibold))
                        .background {CaptionFrost().padding(-8).blur(radius:7)}
                        .padding(.leading,4)
                    Spacer()
                }
                let start = min(max(0,front-5),max(0,count-11))
                HStack(spacing:0) {
                    ForEach(start..<min(start+11,count),id:\.self) {i in
                        Button {select(i)} label:{
                            Circle().fill(style.ink.opacity(i == front ? 1:0.36)).frame(width:6,height:6)
                                .frame(width:12,height:10).contentShape(Rectangle())
                        }.buttonStyle(.plain).accessibilityLabel("第 \(i+1) 张")
                    }
                }.padding(.horizontal,8).padding(.vertical,5).frosted(radius:11)
            }.frame(height:30).padding(.top,6).padding(.bottom,18)
            GeometryReader {box in
                let metrics = DeckMetrics(box.size)
                let position = CGFloat(front)+drag
                ZStack {
                    ForEach(max(0,front-5)..<min(count,front+6),id:\.self) {i in
                        let rank = CGFloat(i)-position
                        let active = i == Int(position.rounded())
                        let identity = i < accounts.count ? accounts[i]:nil
                        let focus = min(1,max(0,1-abs(rank)*2))
                        let room = min(1,max(0,(metrics.shift(1)-metrics.width/2)/42))
                        let visibility = min(1,max(0,3-2*abs(rank))) * (1-min(1,abs(rank))*(1-room))
                        ZStack {
                            if let identity {
                                CardPicture(account:identity)
                                body(for:identity,rank:rank,focus:focus,visibility:visibility)
                            } else if mode == .external,let site {
                                ExternalLoginCard(site:site,choosingAccount:$choosingAccount).id(site.id).opacity(visibility)
                            } else {
                                AddAccountCard(mode:mode,focus:focus,configuration:$configuration)
                                    .opacity(visibility)
                            }
                        }.frame(width:metrics.width,height:metrics.height)
                            .allowsHitTesting(active && i == front)
                            .frosted(radius:18)
                            .overlay {
                                if !active {
                                    Button {select(i)} label:{Color.clear.contentShape(Rectangle())}
                                        .buttonStyle(.plain).accessibilityLabel(identity?.name ?? NativeText.localized("添加账号"))
                                }
                            }
                            .modifier(DeckPose(metrics:metrics,animatableData:rank))
                            .zIndex(1001-Double(abs(i-Int(position.rounded()))))
                            .offset(y:entry ? 0:120)
                            .opacity(entry ? 1:0)
                            .animation(style.motion ? .spring(response:0.42,dampingFraction:0.82).delay(Double(abs(i-front))*0.045):nil,value:entry)
                            .accessibilityHidden(!active)
                    }
                }
                .frame(width:box.size.width,height:box.size.height)
                .contentShape(Rectangle())
                .simultaneousGesture(DragGesture(minimumDistance:8).onChanged {value in
                    guard abs(value.translation.width) > abs(value.translation.height),editing == nil else {return}
                    let proposed = -value.translation.width/metrics.step
                    drag = min(CGFloat(count-1-front),max(CGFloat(-front),proposed))
                }.onEnded {value in
                    let intent = -value.predictedEndTranslation.width/metrics.step
                    let delta = abs(drag) < 0.02 ? 0 : Int((drag + min(0.5,max(-0.5,intent-drag))).rounded())
                    select(front+delta)
                })
                .background(DeckScroll {delta in select(front+delta)})
                .overlay {
                    HStack {
                        arrow(previous:true)
                        Spacer()
                        arrow(previous:false)
                    }.padding(.horizontal,5)
                }
            }.frame(maxHeight:564)
        }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.top)
            .id(mode)
            .onAppear {current();entry = true}
            .onChange(of:mode) {_ in
                editing = nil
                current()
                entry = false
                DispatchQueue.main.async {entry = true}
            }
            .onChange(of:store.workspacePlayerID) {_ in
                if let selected = store.resolvePlayer(store.workspacePlayerID) {store.accountMode = selected.mode}
                withAnimation(spring) {current()}
            }
            .onChange(of:accounts.map(\.id)) {_ in withAnimation(spring) {current()}}
            .onChange(of:site?.id) {_ in withAnimation(spring) {current()}}
            .confirmationDialog("退出这个站点账号？",isPresented:Binding(get:{removingSiteAccount != nil},set:{if !$0 {removingSiteAccount = nil}}),
                                titleVisibility:.visible,presenting:removingSiteAccount) { profile in
                Button("注销会话并移除",role:.destructive) {store.removeExternal(profile,revoke:true)}
                Button("仅从本机移除") {store.removeExternal(profile,revoke:false)}
                Button("取消",role:.cancel){}
            } message:{ profile in
                Text(NativeText.localized("该账号下的所有角色都会从本机移除。注销会话会将此站点的会话令牌发至\n")+profile.server)
            }
            .alert(item:$remove) {account in
                Alert(title:Text("删除账号「\(account.name)」？"),message:Text("从本机列表移除，不会删除游戏文件。"),
                      primaryButton:.destructive(Text("确认删除")) {
                          if account.mode == .offline {store.deleteLocal(account)} else {store.removePlayer(account)}
                      },secondaryButton:.cancel(Text("取消")))
            }
    }
    private func current() {
        index = accounts.firstIndex(where:{$0.id == store.workspacePlayerID}) ?? 0
        drag = 0
    }
    private func select(_ target:Int) {
        guard !store.authorizing else {return}
        editing = nil
        withAnimation(spring) {
            index = min(count-1,max(0,target))
            drag = 0
        }
    }
    private func arrow(previous:Bool)->some View {
        let enabled = previous ? front > 0:front+1<count
        return Button {select(front + (previous ? -1:1))} label:{
            LauncherGlyph(symbol:"chevron.left",size:21).rotationEffect(.degrees(previous ? 0:180))
                .frame(width:40,height:40).frosted(radius:21)
        }.buttonStyle(Feedback()).disabled(!enabled || store.authorizing)
            .accessibilityLabel(previous ? "上一个":"下一个")
    }
    private func body(for person:GameAccount,rank:CGFloat,focus:CGFloat,visibility:CGFloat)->some View {
        let active = person.id == store.workspacePlayerID && store.nav.accountTarget == nil && choosingAccount == nil
        let background = store.settings.cardImages?[person.id] != nil
        let external = store.externalProfiles.first{$0.id == person.id}
        return ZStack {
            VStack(spacing:0) {
                if person.mode != .microsoft || active {
                    PlayerHead(account:person,size:84,square:true).shadow(color:.black.opacity(0.28),radius:12,y:4)
                } else {
                    Text(String(person.name.prefix(1)).uppercased()).font(.system(size:30,weight:.semibold))
                        .frame(width:84,height:84).background(style.selection,in:RoundedRectangle(cornerRadius:14))
                }
                Text(person.name).font(.system(size:19,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.7).padding(.top,16)
                Text(external == nil ? NativeText.localized(person.isDemo ? "离线账号":"正版账号"):site?.name ?? NativeText.localized("外置登录"))
                    .font(.system(size:12.5)).opacity(0.84).padding(.top,4).lineLimit(1)
                if let profile = external {
                    SiteLicensePicker(profile:profile).padding(.top,10).opacity(focus)
                }
                AccountPill(text:active ? "正在使用":external == nil ? "使用此账号":"使用此角色",primary:!active,selected:active) {
                    guard !active,!store.locked else {return}
                    if let external {store.selectExternal(external){choosingAccount=nil}} else {store.usePlayer(person.id)}
                }.disabled(active || store.locked || store.readingAccounts).padding(.top,external == nil ? 22:12).opacity(focus)
            }.padding(.horizontal,15).opacity(visibility)
            VStack {
                HStack(spacing:6) {
                    AccountIcon(icon:"photo",title:"自定义卡片背景",size:32,primary:background) {store.choosePicture(for:person)}
                    if background {
                        AccountIcon(icon:"photo.badge.minus",title:"去掉自定义背景",size:32) {store.settings.cardImages?[person.id] = nil}
                    }
                    Spacer(minLength:0)
                    if let external,choosingAccount == nil {
                        AccountIcon(icon:"arrow.clockwise",title:"重新登录此站点",size:32) {
                            select(accounts.count)
                        }.disabled(store.locked || store.preview)
                        AccountIcon(icon:"rectangle.portrait.and.arrow.right",title:"退出此站点账号",size:32) {
                            removingSiteAccount = external
                        }.disabled(store.locked || store.preview)
                    } else if external == nil && person != .demo && (!active || person.isDemo) {
                        AccountIcon(icon:"trash",title:"删除账号",size:32) {remove = person}.disabled(store.locked)
                    }
                }.opacity(focus)
                Spacer()
                HStack(spacing:4) {
                    if rank > 0 {Spacer(minLength:0)}
                    if person != .demo {
                        Button {copyText(person.gameUUID);store.show("已复制完整 UUID")} label:{
                            Text("UUID  "+person.gameUUID.prefix(4)+"…"+person.gameUUID.suffix(4))
                                .font(.system(size:11,design:.monospaced)).lineLimit(1)
                        }.buttonStyle(Feedback()).help(NativeText.localized("复制完整 UUID\n")+person.gameUUID)
                        if person.mode == .offline {
                            IconAction(symbol:"pencil",help:"编辑离线 UUID",size:24) {editing = person;newID = person.id}
                        }
                    }
                    if rank <= 0 {Spacer(minLength:0)}
                }.opacity(visibility)
            }.padding(.horizontal,14).padding(.top,15).padding(.bottom,9)
            if editing == person {
                VStack(alignment:.leading,spacing:12) {
                    Text("编辑离线 UUID").fontWeight(.semibold)
                    TextField("留空恢复默认值",text:$newID).glassInput()
                    HStack {
                        AccountPill(text:"取消"){editing = nil}
                        AccountPill(text:"保存",primary:true) {
                            Task {
                                do {try await store.saveLocal(person.name,editing:person,uuid:newID);editing = nil}
                                catch {store.failure = Message(text:error.localizedDescription)}
                            }
                        }
                    }
                }.padding(12).background(style.paper,in:RoundedRectangle(cornerRadius:12)).padding(8)
            }
        }.foregroundStyle(background ? Color.white:style.ink)
    }
}

private struct AddAccountCard:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let mode:AccountMode
    let focus:CGFloat
    @Binding var configuration:Bool
    @State private var name = ""
    @State private var saving = false
    private var heading:String {
        switch mode {
        case .microsoft:return "添加正版账号"
        case .offline:return "添加离线账号"
        case .external:return "外置登录"
        }
    }
    private var hint:String {
        switch mode {
        case .microsoft:return "使用 Microsoft 账号登录，登录完成后会出现在这里。"
        case .offline:return "输入游戏用户名，建议只使用英文、数字和下划线。"
        case .external:return "请先在左侧添加验证服务器，再登录并选择游戏角色。"
        }
    }
    var body:some View {
        VStack(spacing:0) {
            LauncherGlyph(symbol:"plus",size:28).frame(width:72,height:72)
                .overlay(Circle().strokeBorder(style.border,lineWidth:1.4))
            Text(heading).font(.system(size:18,weight:.semibold)).padding(.top,16).lineLimit(1).minimumScaleFactor(0.78)
            Group {
                Text(hint).font(.system(size:12.5)).multilineTextAlignment(.center).opacity(0.84)
                    .fixedSize(horizontal:false,vertical:true).padding(.top,6)
                switch mode {
                case .microsoft:
                    AccountPill(text:store.authorizing ? "登录中…":"登录 Microsoft",primary:true) {
                        if store.accounts.isConfigured {store.signIn()} else {configuration = true}
                    }.padding(.top,22).disabled(store.locked || store.readingAccounts)
                case .offline:
                    TextField("游戏用户名",text:$name).glassInput().onSubmit {add()}.padding(.top,18)
                    AccountPill(text:"登录",primary:true) {add()}.padding(.top,16)
                        .disabled(store.locked || saving || name.isEmpty)
                case .external:EmptyView()
                }
            }.opacity(focus)
        }.padding(.horizontal,22)
    }
    private func add() {
        guard !saving,!store.locked,!name.isEmpty else {return}
        saving = true
        Task {
            defer {saving = false}
            do {try await store.saveLocal(name);name = ""}
            catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
}

// The deck consumes only wheel events inside its own window rectangle. An
// inertial trackpad gesture advances one card, just like a wheel detent.
private struct DeckScroll:NSViewRepresentable {
    final class Wheel:NSView {
        var action:((Int)->Void)?
        private var monitor:Any?
        private var last:TimeInterval = 0
        private var sent = false
        override func hitTest(_ point:NSPoint)->NSView? {nil}
        override func viewDidMoveToWindow() {
            if let monitor {NSEvent.removeMonitor(monitor);self.monitor = nil}
            guard window != nil else {return}
            monitor = NSEvent.addLocalMonitorForEvents(matching:.scrollWheel) { [weak self] event in
                guard let self,let window = self.window,event.window === window,window.attachedSheet == nil,
                      self.bounds.contains(self.convert(event.locationInWindow,from:nil)) else {return event}
                if !event.momentumPhase.isEmpty {return nil}
                if event.phase.contains(.began) {self.sent = false}
                let delta = abs(event.scrollingDeltaX)>abs(event.scrollingDeltaY) ? event.scrollingDeltaX:event.scrollingDeltaY
                if delta != 0 && (event.phase.isEmpty ? event.timestamp-self.last > 0.13 : !self.sent) {
                    self.sent = true
                    self.last = event.timestamp
                    self.action?(delta > 0 ? -1:1)
                }
                return nil
            }
        }
        deinit {if let monitor {NSEvent.removeMonitor(monitor)}}
    }
    let action:(Int)->Void
    func makeNSView(context:Context)->Wheel {Wheel()}
    func updateNSView(_ view:Wheel,context:Context) {view.action = action}
}
