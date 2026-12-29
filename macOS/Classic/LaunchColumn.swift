// macOS rendering of PageLaunchLeft, ClassicAccountPanel and ClassicLaunchOptions.
import SwiftUI
import AppKit

struct AccountPortrait:View {
    @Environment(\.workbench) private var workbench
    @EnvironmentObject private var model:Desk
    let size:CGFloat
    var body:some View {
        Group {
            if model.accountLabel != "未登录",let image=face() {
                if workbench {WorkbenchPixels(image:image)}
                else {Image(decorative:image,scale:1).interpolation(.none).resizable()}
            } else {
                LFIcon("PersonLogo",size*0.72).foregroundStyle(Palette(light:model.isLight).tone("2")).opacity(0.7)
            }
        }.frame(width:size,height:size)
    }
    func face() -> CGImage? {
        if model.prefs.loginType==5,model.portraitID==model.account?.id,let face=model.portrait {return face}
        let custom = model.prefs.loginType == 0 && safeName(model.prefs.offlineHeadFile) ? NSImage(contentsOf:model.layout.home.plus("PCL/Skins").plus(model.prefs.offlineHeadFile)) : nil
        guard let data=(custom ?? classic.image("Skins/Steve.png"))?.tiffRepresentation,let raw=NSBitmapImageRep(data:data)?.cgImage else {return nil}
        return ProfileSkin.face(raw)
    }
}

struct LFAccountHead:View {
    @EnvironmentObject var model:Desk
    var p:Palette {Palette(light:model.isLight)}
    var body:some View {
        let size = classic.property("headSize",64)
        Button { model.goToAccount() } label:{
            AccountPortrait(size:classic.property("avatarSize",56)).frame(width:size,height:size).contentShape(Rectangle())
                .shadow(color:p.tone("2").opacity(0.2),radius:5)
        }.buttonStyle(PressStyle()).keyboardHelp("管理账号")
    }
}

struct ClassicAccountPanel:View {
    @EnvironmentObject var model:Desk
    @State private var menuVisible = false
    @State private var skinMenuVisible = false
    var p:Palette {Palette(light:model.isLight)}
    var method:String { model.prefs.loginType == 5 ? "Microsoft":model.prefs.loginType == 0 ? "Offline":"External" }
    var body:some View {
        VStack(spacing:0) {
            LFAccountHead()
            Text(model.accountLabel).font(.system(size:classic.property("displayNameSize",17))).lineLimit(1).padding(.top,12)
            HStack(spacing:0) {
                LFIconButton(data:"WardrobeLogo",label:"皮肤与披风",width:28,glyph:14) {skinMenuVisible.toggle()}
                    .popover(isPresented:$skinMenuVisible) {
                        VStack(spacing:0) {
                            LFListRow(label:"皮肤库",icon:"WardrobeLogo"){skinMenuVisible = false;model.goToAccount("Skins")}
                            LFListRow(label:"披风",icon:"CapeLogo"){skinMenuVisible = false;model.goToAccount("Capes")}
                        }.frame(width:155).padding(.vertical,4)
                    }
                if model.account != nil {
                    LFIconButton(data:"IconButtonEdit",label:"修改信息",width:28) {model.goToAccount("Microsoft")}
                }
                LFIconButton(data:"SwitchLogo",label:"切换账号",width:28,glyph:14){menuVisible.toggle()}
                    .popover(isPresented:$menuVisible){
                        VStack(spacing:0){
                            if model.prefs.loginType == 3 {
                                LFListRow(label:"管理外置登录…"){menuVisible = false;model.goToAccount("External")}
                            } else if model.prefs.loginType == 0 {
                                ForEach(model.prefs.loginLegacyName,id:\.self){name in
                                    LFListRow(label:name,selected:model.accountLabel==name){model.useOffline(name);menuVisible = false}
                                }
                                LFListRow(label:"添加离线账号…",icon:"PlusIcon"){menuVisible = false;model.addingOffline = true}
                                LFListRow(label:"管理离线账号…"){menuVisible = false;model.goToAccount("Offline")}
                            } else {
                                ForEach(model.prefs.accounts){user in
                                    LFListRow(label:user.name,selected:model.account == user){model.prefs.profile = user.id;menuVisible = false}
                                }
                                LFListRow(label:"添加正版账号",icon:"PlusIcon"){menuVisible = false;model.addAccount()}
                                LFListRow(label:"管理正版账号…"){menuVisible = false;model.goToAccount("Microsoft")}
                            }
                        }.frame(width:190).padding(.vertical,6)
                    }
            }.padding(.horizontal,6).padding(.vertical,3).background(p.tone("8"),in:RoundedRectangle(cornerRadius:5)).padding(.top,10)
            Text(model.accountHint).font(.system(size:12)).foregroundStyle(p.muted).lineLimit(1).padding(.top,8)
            if model.accountLabel == "未登录" && model.ticket == nil {
                LFButton(emphasize:true,height:classic.property("accountActionHeight",32),action:primary) {
                    Text(classic.accounts[method] ?? "")
                }.frame(width:classic.property("accountActionWidth",150)).padding(.top,14).disabled(!model.canChange)
            }
        }.frame(width:260)
    }
    func primary() {
        switch method {
        case "Microsoft":model.addAccount()
        case "Offline":model.addingOffline = true
        default:model.goToAccount("External")
        }
    }
}

struct LaunchColumn:View {
    @EnvironmentObject var model:Desk
    var p:Palette {Palette(light:model.isLight)}
    private let left = "PageLaunchLeft"
    private let right = "PageLaunchRight"
    var hasRecent:Bool {model.recent != nil && !model.inGame}
    var showPrimary:Bool {model.accountLabel == "未登录" && model.ticket == nil}
    var body:some View {
        if model.loadingGame, let job = model.activity {
            VStack(spacing:13){
                ProgressView().controlSize(.large)
                Text("正在启动游戏").font(.system(size:20)).foregroundStyle(p.tint)
                Text(model.current?.name ?? "").foregroundStyle(p.muted)
                ProgressView(value:job.progress).padding(.vertical,18)
                Text(job.title).lineLimit(2).multilineTextAlignment(.center)
                Text(job.progress.formatted(.percent.precision(.fractionLength(0)))).monospacedDigit()
                ActionButton("取消"){model.cancel()}.padding(.top,24)
            }.padding(.horizontal,20)
        } else {
            GeometryReader { geometry in
                let h = geometry.size.height
                let viewHeight = CGFloat(showPrimary ? 222:176)
                let optionsHeight:CGFloat = model.optionsVisible ? (model.prefs.launchModDependencyCheck ? 143:112):0
                let reserved:CGFloat = 20+35+10+54+(model.inGame ? 0:hasRecent ? 72:46)+optionsHeight
                let fit = min(1,max(0.48,(h-reserved-60)/viewHeight))
                let mid = min(h-reserved-6-viewHeight*fit/2,h/2)
                ZStack(alignment:.top) {
                    HStack(spacing:8) {
                        LFTab(element:classic.node(left,"RadioLoginType5"),selected:model.prefs.loginType == 5,login:true){model.chooseMethod(5)}
                        LFTab(element:classic.node(left,"RadioLoginType0"),selected:model.prefs.loginType == 0,login:true){model.chooseMethod(0)}
                        LFTab(element:["Text":"外置","Logo":classic.icons["IconButtonServer"] ?? "","LogoScale":"0.95"],selected:model.prefs.loginType == 3,login:true){model.chooseMethod(3)}
                    }.padding(.top,22).disabled(!model.canChange)
                    ClassicAccountPanel().fixedSize().scaleEffect(fit)
                        .position(x:geometry.size.width/2,y:max(52+viewHeight*fit/2,mid))
                    VStack(spacing:0){
                        Spacer(minLength:0)
                        if !model.inGame {
                            if model.optionsVisible {launchOptions.padding(.bottom,10).transition(.scale(scale:0.01,anchor:.bottom).combined(with:.opacity))}
                            HStack(spacing:10) {
                                if let last = model.recent {
                                    Button {
                                        if model.account == nil || model.current?.origin == .prism {model.openInstance("ItemSaves")}
                                        else if model.confirm("继续游玩这个世界？",last.name,ok:"启动游戏"){model.launch(world:last.folder.leaf)}
                                    } label:{
                                        VStack(alignment:.leading,spacing:2){
                                            Text("继续游玩").font(.system(size:12)).opacity(0.60).padding(.leading,4)
                                            HStack(spacing:8) {
                                                SmallArtwork(data:last.icon,symbol:"globe",size:33)
                                                VStack(alignment:.leading,spacing:2) {
                                                    Text(last.name).lineLimit(1)
                                                    Text(last.version).font(.system(size:12)).foregroundStyle(p.muted)
                                                }
                                                Spacer()
                                            }.frame(height:44)
                                        }
                                    }.buttonStyle(PressStyle())
                                }
                                Spacer(minLength:0)
                                LFIconButton(data:"PlusLogo",label:model.optionsVisible ? "收起启动选项":"启动选项",width:28,glyph:13){
                                    withAnimation(model.prefs.uiAnimation ? .easeInOut(duration:0.20):nil) {model.optionsVisible.toggle()}
                                }.rotationEffect(.degrees(model.optionsVisible ? 45:0)).padding(.bottom,8)
                            }.padding(.bottom,10)
                        }
                        LFButton(emphasize:true,height:classic.node(left,"BtnLaunch").units("Height",54),action:{model.launch()}) {
                            VStack(spacing:2) {
                                Text(model.actionLabel).font(.system(size:13))
                                Text(model.launchDetail).font(.system(size:11)).foregroundStyle(p.muted).lineLimit(1)
                            }.padding(.horizontal,12)
                        }.disabled(model.busy || model.scanning || model.launchState == "1")
                        HStack(spacing:10) {
                            LFButton(action:{model.change(.library)}) {Text(classic.title(left,"BtnVersion"))}
                            if model.launchState == "3" {
                                LFButton(action:{model.openInstance()}) {Text(classic.title(left,"BtnMore"))}.frame(width:89)
                            }
                        }.padding(.top,10).disabled(!model.canChange || model.scanning)
                    }.padding(.horizontal,20).padding(.bottom,20)
                }.frame(width:geometry.size.width,height:h)
            }
        }
    }
    private var launchOptions:some View {
        VStack(alignment:.leading,spacing:9) {
            Text("启动前检查").font(.system(size:13,weight:.semibold)).foregroundStyle(p.tone("2"))
            LFCheck(title:classic.title(right,"CheckModDependencies"),on:$model.prefs.launchModDependencyCheck)
            if model.prefs.launchModDependencyCheck {
                LFCheck(title:classic.title(right,"CheckAutoFillDependencies"),on:$model.prefs.launchModDependencyAutoFill)
            }
            LFCheck(title:classic.title(right,"CheckLaunchLog"),on:$model.prefs.launchShowLog)
        }.padding(.horizontal,14).padding(.vertical,12).frame(maxWidth:.infinity,alignment:.leading)
            .background(p.tone("8"),in:RoundedRectangle(cornerRadius:8))
            .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(p.tone("6")))
    }
}

struct OfflineInput:View {
    @EnvironmentObject var model:Desk
    @State private var value = ""
    @FocusState private var typing:Bool
    var body:some View {
        VStack(alignment:.leading,spacing:14) {
            Text("添加离线账号").font(.system(size:17,weight:.semibold))
            Divider()
            Text("输入游戏用户名。建议只使用英文、数字和下划线，最长 16 个字符。").font(.system(size:13))
            TextField("游戏用户名",text:$value).textFieldStyle(.roundedBorder).focused($typing).onSubmit{commit()}
            if !model.offlineError.isEmpty {Text(model.offlineError).foregroundStyle(.red)}
            HStack(spacing:10) {
                Spacer()
                ActionButton("确定",primary:true){commit()}.keyboardShortcut(.defaultAction).disabled(value.trimmed.isEmpty || value.trimmed.utf16.count>16)
                ActionButton("取消"){model.addingOffline = false}.keyboardShortcut(.cancelAction)
            }
        }.padding(24).frame(width:435).onAppear{typing = true}
    }
    private func commit() {
        guard !value.trimmed.isEmpty,value.trimmed.utf16.count <= 16 else {return}
        model.validateAndAdd(value)
    }
}

