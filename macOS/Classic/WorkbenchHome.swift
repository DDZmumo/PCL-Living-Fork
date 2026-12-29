// SPDX-License-Identifier: MPL-2.0
// Home identity, instance launch and account switcher from the LF workbench.
import SwiftUI

struct WorkbenchAccounts:View {
    @EnvironmentObject var desk:Desk
    @Binding var shown:Bool
    private func perform(_ action:()->Void) {shown=false;action()}
    var body:some View {
        VStack(alignment:.leading,spacing:7) {
            HStack(spacing:12) {
                AccountPortrait(size:38)
                VStack(alignment:.leading,spacing:4){
                    Text(desk.accountLabel).font(.system(size:17,weight:.semibold))
                    Text(desk.accountHint).font(.system(size:12)).foregroundStyle(.secondary)
                }
                Spacer()
                GlassTool("关闭",size:28,action:{shown=false}){LFIcon("GlassClose",12)}
            }.padding(.horizontal,6).padding(.vertical,7)
            Divider()
            if !desk.prefs.accounts.isEmpty || !desk.prefs.loginLegacyName.isEmpty {
                ScrollView {
                    VStack(spacing:0) {
                        ForEach(desk.prefs.accounts) {person in
                            LFListRow(label:person.name,icon:"GlassAccount",detail:"正版登录",selected:desk.account==person,height:44) {
                                perform {desk.prefs.profile=person.id;desk.chooseMethod(5)}
                            }
                        }
                        ForEach(desk.prefs.loginLegacyName,id:\.self) {person in
                            LFListRow(label:person,icon:"PersonLogo",detail:"离线登录",selected:desk.prefs.loginType==0 && desk.accountLabel==person,height:44) {
                                perform {desk.useOffline(person)}
                            }
                        }
                    }
                }.frame(height:min(210,CGFloat(desk.prefs.accounts.count+desk.prefs.loginLegacyName.count)*44))
                    .disabled(!desk.canChange)
                Divider()
            }
            VStack(spacing:0) {
                LFListRow(label:"添加正版账号",icon:"GlassPlus"){perform {desk.addAccount()}}
                LFListRow(label:"添加离线账号",icon:"GlassPlus"){perform {desk.addingOffline=true}}
            }.disabled(!desk.canChange)
            LFListRow(label:"账号与皮肤库",icon:"WardrobeLogo"){perform {desk.goToAccount()}}
        }.padding(16).frame(width:GlassLayout.element("AccountPopover").units("Width",320))
    }
}

struct WorkbenchHome:View {
    @EnvironmentObject private var desk:Desk
    @State private var accounts=false
    @State private var options=false
    @State private var buttonHover=false
    var palette:GlassColors {GlassColors(light:desk.isLight)}
    private var identity:some View {
        HStack(spacing:6) {
            Button {accounts.toggle()} label:{
                HStack(spacing:11) {
                    AccountPortrait(size:38)
                    VStack(alignment:.leading,spacing:1) {
                        Text(desk.accountLabel).font(.system(size:18,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.74)
                        Text(desk.prefs.loginType==5 ? "正版登录":desk.prefs.loginType==0 ? "离线登录":"外置登录")
                            .font(.system(size:12)).opacity(0.84)
                    }
                    Spacer(minLength:0)
                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
            }.buttonStyle(PressStyle()).keyboardHelp("切换账号")
                .popover(isPresented:$accounts,arrowEdge:.bottom){WorkbenchAccounts(shown:$accounts)}
            GlassTool(options ? "收起启动选项":"启动选项",size:36,action:{options.toggle()}) {
                LFIcon("GlassPlus",16).rotationEffect(.degrees(options ? 45:0))
            }.popover(isPresented:$options,arrowEdge:.trailing) {
                VStack(alignment:.leading,spacing:12){
                    Text(GlassLayout.element("LaunchOptionsHeading").caption).font(.system(size:16,weight:.semibold))
                    LFCheck(title:"检查模组依赖",on:$desk.prefs.launchModDependencyCheck)
                    LFCheck(title:"自动补全依赖",on:$desk.prefs.launchModDependencyAutoFill).disabled(!desk.prefs.launchModDependencyCheck)
                    LFCheck(title:"显示启动日志",on:$desk.prefs.launchShowLog)
                }.padding(18).frame(width:238,alignment:.leading)
            }
        }.padding(.leading,21).padding(.trailing,13).padding(.top,18)
    }
    private var clientDescription:String {
        guard let item=desk.current else {return desk.scanning ? "正在加载中，请稍候":"未找到可用的游戏版本"}
        if !item.usable {return item.problem}
        if item.name != item.base {return "Minecraft \(item.base) · \(item.loader.rawValue)"}
        return item.formattedLoader+(item.java>0 ? " · Java \(item.java)":"")
    }
    private var launchTitle:String {
        if desk.loadingGame {return "取消启动"}
        if desk.inGame {return "启动日志"}
        if desk.launchState=="1" {return "选择实例"}
        return desk.actionLabel
    }
    private var launcher:some View {
        let launch=GlassLayout.element("LaunchButton")
        let image=GlassLayout.element("InstanceImage")
        let size=image.units("Width",64)
        let recent=desk.recent
        return VStack(spacing:0) {
            if let item=desk.current {
                ClassicItemImage(key:desk.prefs.instanceLogos[item.id] ?? item.logoPath,size:size)
            } else if desk.scanning {ProgressView().frame(width:size,height:size)}
            else {ClassicItemImage(key:"Blocks/Grass.png",size:size)}
            Text(desk.current?.title ?? (desk.scanning ? "正在加载":"Minecraft"))
                .font(.system(size:GlassLayout.element("InstanceNameText").units("FontSize",18),weight:.semibold))
                .lineLimit(1).minimumScaleFactor(0.68).padding(.top,14)
            Text(clientDescription).font(.system(size:GlassLayout.element("InstanceDescriptionText").units("FontSize",13)))
                .lineLimit(2).multilineTextAlignment(.center).opacity(0.74).padding(.top,5)
            Button {
                if desk.loadingGame {desk.cancel()}
                else {desk.launch()}
            } label:{
                HStack(spacing:10) {
                    if desk.loadingGame {RoundedRectangle(cornerRadius:2).frame(width:12,height:12)}
                    else {LFIcon("GlassPlayFilled",15)}
                    Text(launchTitle).font(.system(size:GlassLayout.element("LaunchButtonText").units("FontSize",17),weight:.semibold))
                }.frame(width:launch.units("Width",190),height:launch.units("Height",48))
                    .foregroundStyle(palette.onAccent)
                    .background(palette.accent.opacity(buttonHover ? 0.88:1),in:RoundedRectangle(cornerRadius:12,style:.continuous))
                    .contentShape(Rectangle())
            }.buttonStyle(PressStyle()).onHover{buttonHover=$0}
                .disabled((desk.busy && !desk.loadingGame) || desk.scanning)
                .padding(.top,launch.inset(1))
            if desk.loadingGame,let status=desk.activity {
                Text(status.title).lineLimit(2).font(.system(size:11)).multilineTextAlignment(.center).padding(.top,8)
                ProgressView(value:status.progress).progressViewStyle(.linear).frame(maxWidth:190).padding(.top,5)
            } else if let last=recent,desk.prefs.showRecentWorlds,!desk.inGame {
                Button {
                    if desk.account==nil || desk.current?.origin == .prism {desk.openInstance("ItemSaves")}
                    else if desk.confirm("继续游玩这个世界？",last.name,ok:"启动游戏"){desk.launch(world:last.folder.leaf)}
                } label:{
                    RecentWorldBanner(world:last)
                }.buttonStyle(PressStyle()).padding(.top,18).disabled(!desk.canChange)
                    .keyboardHelp("继续游玩")
            }
        }.padding(.horizontal,16)
    }
    private var controls:some View {
        HStack {
            GlassTool("实例选择",size:38,action:{desk.change(.library)}){LFIcon("GlassGrid",18)}
            Spacer()
            GlassTool("实例设置",size:38,action:{desk.openInstance()}){LFIcon("GlassSettings",19)}
                .disabled(desk.current==nil)
        }.disabled(!desk.canChange || desk.scanning)
            .padding(.horizontal,13).padding(.bottom,8)
    }
    var body:some View {
        VStack(spacing:0) {
            identity
            Spacer(minLength:5)
            launcher
            Spacer(minLength:5)
            controls
        }.foregroundStyle(palette.ink).frame(maxWidth:.infinity,maxHeight:.infinity)
    }
}

// The image comes from the selected world's own icon. Launch behaviour is
// shared with the existing home card, including the offline account path.
private struct RecentWorldBanner:View {
    var world:World
    var body:some View {
        HStack(spacing:9) {
            VStack(alignment:.leading,spacing:2) {
                Text(world.played.timeIntervalSince1970>0 ? "继续游玩 · "+world.played.formatted(.dateTime.month().day()):"继续游玩")
                    .font(.system(size:11.5)).lineLimit(1).minimumScaleFactor(0.83).opacity(0.85)
                Text(world.name).font(.system(size:16,weight:.semibold)).lineLimit(1)
            }.foregroundStyle(.white).shadow(color:.black.opacity(0.55),radius:4)
            Spacer(minLength:0)
            HStack(spacing:6) {
                LFIcon("GlassPlayFilled",9)
                Text("进入").font(.system(size:12.5,weight:.semibold))
            }.foregroundStyle(Color(0x15191D)).padding(.horizontal,12).frame(height:30)
                .background(.white.opacity(0.95),in:Capsule())
        }.padding(.leading,15).padding(.trailing,12).frame(maxWidth:252).frame(height:64)
            .background {
                GeometryReader {proxy in
                    if let data=world.icon,let image=NSImage(data:data) {
                        Image(nsImage:image).resizable().scaledToFill()
                            .frame(width:proxy.size.width,height:proxy.size.height).clipped().blur(radius:2,opaque:true)
                    } else {Color(0x31435E)}
                }
                LinearGradient(colors:[.black.opacity(0.66),.black.opacity(0.38),.black.opacity(0.12)],
                               startPoint:.leading,endPoint:.trailing)
            }
            .clipShape(RoundedRectangle(cornerRadius:14))
            .overlay(RoundedRectangle(cornerRadius:14).strokeBorder(.white.opacity(0.2)))
            .contentShape(Rectangle())
    }
}
