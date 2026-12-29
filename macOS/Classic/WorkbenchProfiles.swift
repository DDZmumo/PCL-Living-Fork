// SPDX-License-Identifier: MPL-2.0
// Native views for the two surfaces in GlassAccountWorkspace and GlassSkinLibrary.
import SwiftUI

struct ProfileSplit<Sidebar:View,Scene:View>:View {
    @EnvironmentObject private var desk:Desk
    @ViewBuilder var sidebar:()->Sidebar
    @ViewBuilder var scene:()->Scene
    var body:some View {
        GeometryReader {proxy in
            let factor=GlassLayout.factor(proxy.size.width+86)
            let pad=16+8*factor
            let palette=GlassColors(light:desk.isLight)
            HStack(spacing:pad) {
                sidebar()
                    .frame(width:GlassLayout.width(home:false,progress:factor)-pad)
                    .frame(maxHeight:.infinity)
                    .modifier(GlassShape(fill:palette.card.opacity(max(0.38,desk.prefs.uiPanelOpacity/1150))))
                    .glassRegion()
                scene()
                    .frame(maxWidth:.infinity,maxHeight:.infinity)
            }.padding(pad)
        }
    }
}
struct ProfileHeader:View {
    let text:String
    var back:()->Void
    var body:some View {
        HStack(spacing:9) {
            GlassTool("返回",size:32,action:back){LFIcon("GlassBack",16)}
            Text(text).font(.system(size:20,weight:.semibold))
            Spacer(minLength:0)
        }.padding(.top,17).padding(.leading,12).padding(.trailing,12)
    }
}
struct ProfilePill:ButtonStyle {
    @Environment(\.colorScheme) private var scheme
    @Environment(\.isEnabled) private var enabled
    var active=true
    func makeBody(configuration:Configuration)->some View {
        let color=GlassColors(light:scheme == .light)
        return configuration.label.font(.system(size:13,weight:.medium)).lineLimit(1)
            .padding(.horizontal,13).frame(height:32)
            .foregroundStyle(active ? color.onAccent:color.ink)
            .background(active ? color.accent:color.selection,in:Capsule())
            .contentShape(Capsule()).opacity(!enabled ? 0.45:configuration.isPressed ? 0.68:1)
    }
}

struct ProfileDeckLayout {
    let width:CGFloat
    let height:CGFloat
    let spread:CGFloat
    let first:CGFloat
    init(_ size:CGSize) {
        let available=max(1,size.width)
        let w=min(available,min(380,max(192,(available-12)/2.5)))
        width=w
        height=min(max(0,size.height-24),min(540,max(330,w*1.45)))
        spread=min(w*1.2,max(0,(available-w)/2-6))
        first=min(spread,max(spread*0.6/(1-pow(0.4,4)),0.86*(w+84)/2+8))
    }
    func scale(_ n:Int) -> CGFloat {0.6+0.4*pow(0.65,CGFloat(min(4,abs(n))))}
    func offset(_ n:Int) -> CGFloat {
        guard n != 0 else {return 0}
        let edge=first+(spread-first)*(1-pow(0.4,CGFloat(min(4,abs(n))-1)))/(1-pow(0.4,3))
        return (n<0 ? -1:1)*(edge+width*(1-scale(n))/2)
    }
}

struct WorkbenchProfiles:View {
    @EnvironmentObject private var desk:Desk
    @Environment(\.accessibilityReduceMotion) private var reduced
    @State private var selection=""
    @State private var name=""
    private struct Profile:Identifiable {
        var id:String
        var title:String
        var user:Identity?
        var active=false
        var add=false
    }
    private var online:Bool {desk.areaAccount == "Microsoft"}
    private var external:Bool {desk.areaAccount == "External"}
    private var palette:GlassColors {GlassColors(light:desk.isLight)}
    private var cards:[Profile] {
        var result:[Profile]
        if online {
            result=desk.prefs.accounts.map {user in
                Profile(id:"ms/"+user.id,title:user.name,user:user,active:desk.account==user)
            }
        } else {
            result=desk.prefs.loginLegacyName.map {text in
                Profile(id:"local/"+text,title:text,active:desk.prefs.loginType==0 && text==desk.accountLabel)
            }
        }
        result.append(Profile(id:"add",title:online ? "添加正版账号":"添加离线账号",add:true))
        return result
    }
    var body:some View {
        ProfileSplit {
            VStack(spacing:12) {
                ProfileHeader(text:"游戏账号",back:desk.back)
                Picker("账号类型",selection:$desk.areaAccount) {
                    Text("正版").tag("Microsoft")
                    Text("离线").tag("Offline")
                    Text("外置").tag("External")
                }.labelsHidden().pickerStyle(.segmented).padding(.horizontal,14)
                Spacer(minLength:0)
                AccountPortrait(size:68).clipShape(RoundedRectangle(cornerRadius:12))
                VStack(spacing:5) {
                    Text(desk.accountLabel).font(.system(size:18,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.7)
                    Text(desk.accountHint).font(.system(size:12)).opacity(0.8)
                }.padding(.horizontal,10)
                if desk.account != nil {
                    HStack(spacing:2) {
                        GlassTool("刷新皮肤",size:32,action:{desk.syncPortrait(force:true,manual:true)}) {Image(systemName:"arrow.clockwise")}
                        GlassTool("皮肤与披风",size:32,action:{desk.openLink("https://www.minecraft.net/zh-hans/msaprofile/mygames/editskin")}) {LFIcon("WardrobeLogo",16)}
                        GlassTool("修改信息",size:32,action:{desk.openLink("https://www.minecraft.net/zh-hans/msaprofile")}) {Image(systemName:"pencil")}
                        GlassTool("退出登录",size:32,action:{desk.prefs.profile=""}) {Image(systemName:"rectangle.portrait.and.arrow.right")}
                    }.disabled(!desk.canChange)
                }
                Spacer(minLength:0)
                Button {desk.goToAccount("Skins")} label:{Label("皮肤库",systemImage:"tshirt")}.buttonStyle(ProfilePill())
                HStack(spacing:16){
                    Button("购买正版"){desk.openLink(Product.website)}
                    Button("前往官网"){desk.openLink("https://www.minecraft.net/zh-hans")}
                }.buttonStyle(.plain).font(.system(size:12)).opacity(0.86).padding(.bottom,17)
            }
        } scene:{
            if external {
                LFCard("外置登录") {Text("此 macOS 构建尚未接入外置登录，暂不接收账号和密码。")}
            } else {
                let people=cards
                let focused=people.firstIndex{$0.id==selection} ?? people.firstIndex{$0.active} ?? 0
                VStack(spacing:0) {
                    HStack {
                        Text(online ? "正版账号":"离线账号").font(.system(size:22,weight:.semibold)).shadow(radius:5)
                        Spacer()
                    }.padding(.trailing,110).frame(height:43)
                    deck(people,focused)
                    HStack(spacing:6) {
                        ForEach(people.indices.filter{abs($0-focused)<6},id:\.self) {n in
                            Button {selection=people[n].id} label:{
                                Circle().fill(palette.ink.opacity(focused==n ? 1:0.38)).frame(width:6,height:6)
                                    .padding(3).contentShape(Rectangle())
                            }.buttonStyle(.plain).keyboardHelp(people[n].title)
                        }
                    }.padding(.horizontal,9).padding(.vertical,5).background(palette.card.opacity(0.65),in:Capsule())
                }
            }
        }
        .onChange(of:desk.areaAccount){_ in selection="";desk.offlineError=""}
        .onChange(of:desk.prefs.loginLegacyName){_ in if !online {selection="";name=""}}
        .onChange(of:desk.prefs.accounts){_ in if online {selection=""}}
    }
    private func deck(_ people:[Profile],_ focused:Int)->some View {
        HStack(spacing:4) {
            arrow(-1,people,focused)
            GeometryReader {proxy in
                let layout=ProfileDeckLayout(proxy.size)
                ZStack {
                    ForEach(people.indices.filter{abs($0-focused)<=4}.sorted{abs($0-focused)>abs($1-focused)},id:\.self) {n in
                        let d=n-focused
                        let scale=layout.scale(d)
                        let size=CGSize(width:layout.width*scale,height:layout.height*scale)
                        let textWidth=d==0 ? size.width-28:max(1,2*(abs(layout.offset(d))-layout.width/2-5))
                        card(people[n],depth:abs(d),scale:scale,textWidth:textWidth)
                            .frame(width:size.width,height:size.height)
                            .background {
                                ZStack {
                                    palette.chrome
                                    // Use separate sections of the same cached wallpaper.
                                    let field=CGSize(width:size.height*1.78,height:size.height)
                                    ClassicBackdrop(size:field,frosted:true)
                                        .frame(width:size.width,height:size.height,alignment:n%3==0 ? .leading:n%3==1 ? .trailing:.center)
                                        .clipped().opacity(d==0 ? 0.88:0.64)
                                    LinearGradient(colors:[palette.chrome.opacity(0.12),palette.card.opacity(0.5),palette.card.opacity(0.88)],
                                                   startPoint:.top,endPoint:.bottom)
                                }
                            }
                            .modifier(GlassShape(fill:.clear,radius:19*scale))
                            .shadow(color:.black.opacity(0.26),radius:12,y:7)
                            .overlay {
                                if d != 0 {
                                    Button {selection=people[n].id} label:{
                                        Color.clear.contentShape(Rectangle())
                                    }.buttonStyle(.plain).keyboardHelp(people[n].title)
                                }
                            }
                            .opacity(d==0 ? 1:0.9)
                            .offset(x:layout.offset(d)).zIndex(Double(5-abs(d)))
                    }
                }.frame(width:proxy.size.width,height:proxy.size.height)
                    .animation(reduced || !desk.prefs.uiAnimation ? nil:.easeOut(duration:0.24),value:focused)
            }
            arrow(1,people,focused)
        }
    }
    private func arrow(_ direction:Int,_ people:[Profile],_ focused:Int)->some View {
        let next=focused+direction
        return GlassTool(direction<0 ? "上一个":"下一个",size:36,action:{
            if people.indices.contains(next) {selection=people[next].id}
        }) {Image(systemName:direction<0 ? "chevron.left":"chevron.right")}
            .background(palette.card.opacity(0.68),in:Circle()).disabled(!people.indices.contains(next))
            .opacity(people.indices.contains(next) ? 1:0.3)
    }
    @ViewBuilder private func card(_ person:Profile,depth:Int,scale:CGFloat,textWidth:CGFloat)->some View {
        let front=depth==0
        VStack(spacing:12*scale) {
            HStack {
                Spacer()
                if front && !person.add {
                    GlassTool("移除账号",size:30,action:{remove(person)}) {Image(systemName:"trash")}
                        .disabled(!desk.canChange)
                }
            }.frame(height:30)
            Spacer(minLength:0)
            if person.add {
                Image(systemName:"plus").font(.system(size:32,weight:.light)).frame(width:64,height:64)
                    .background(palette.selection,in:Circle())
            } else if person.active {
                AccountPortrait(size:84*scale).clipShape(RoundedRectangle(cornerRadius:12))
            } else {
                SavedFace(person:person.user,size:84*scale)
            }
            Text(person.title).font(.system(size:18*scale,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.64)
                .frame(maxWidth:textWidth)
            if !person.add {
                Text(online ? "Microsoft":"离线账号").font(.system(size:12.5*scale)).opacity(0.78)
            }
            if front {actions(person).padding(.top,10).disabled(!desk.canChange)}
            Spacer(minLength:0)
            Spacer().frame(height:22)
        }.padding(14*scale).frame(maxWidth:.infinity,maxHeight:.infinity)
            .opacity(depth>1 ? 0:1).allowsHitTesting(front).accessibilityHidden(!front)
    }
    @ViewBuilder private func actions(_ person:Profile)->some View {
        if person.add && !online {
            SearchBox(prompt:"游戏用户名",text:$name,onSearch:addOffline).onChange(of:name){value in
                if value.count>16 {name=String(value.prefix(16))}
                desk.offlineError=""
            }
            if !desk.offlineError.isEmpty {Text(desk.offlineError).font(.system(size:11)).lineLimit(2)}
            Button("添加并使用",action:addOffline).buttonStyle(ProfilePill()).disabled(desk.loadingUser)
        } else if person.add {
            Button("登录正版账号"){desk.addAccount()}.buttonStyle(ProfilePill()).disabled(!Product.hasClient)
            if !Product.hasClient {Text("尚未配置 Microsoft 应用 ID").font(.system(size:12))}
        } else if person.active {
            Text("正在使用").font(.system(size:13,weight:.medium))
                .padding(.horizontal,15).frame(height:32).background(palette.selection,in:Capsule())
        } else {
            Button("使用此账号") {
                if let user=person.user {desk.prefs.profile=user.id;desk.chooseMethod(5)}
                else {desk.useOffline(person.title)}
            }.buttonStyle(ProfilePill())
        }
    }
    private func addOffline(){if desk.canChange {desk.validateAndAdd(name)}}
    private func remove(_ person:Profile) {
        if let user=person.user {desk.forget(user)}
        else if desk.confirm("删除账号","要从启动器中删除离线账号 \(person.title) 吗？",ok:"删除"){
            desk.prefs.loginLegacyName.removeAll{$0==person.title};desk.refreshFace()
        }
    }
}
private struct SavedFace:View {
    @EnvironmentObject private var desk:Desk
    let person:Identity?
    let size:CGFloat
    @State private var face:CGImage?
    var body:some View {
        Group {
            if let face {WorkbenchPixels(image:face)}
            else {LFIcon("PersonLogo",52).opacity(0.8)}
        }.frame(width:size,height:size).clipShape(RoundedRectangle(cornerRadius:12))
            .task(id:person?.id) {
                face=nil
                if let person {face=ProfileSkin.cached(desk.layout,person.id)}
                else if let image=classic.image("Skins/Steve.png")?.cgImage(forProposedRect:nil,context:nil,hints:nil) {
                    face=ProfileSkin.face(image)
                }
            }
    }
}
