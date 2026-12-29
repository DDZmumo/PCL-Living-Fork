// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct GuideProgress:Codable,Equatable {
    enum Step:String,Codable {case offer,intro,account,install,tour,farewell,complete,skipped}
    var step = Step.offer
    var index = 0
    var pending:Bool {step != .complete && step != .skipped}
    var position:Int {min(max(0,index),TourStop.stops.count-1)}
}

enum GuideTarget:Hashable {case launch,options,instances,account,rail(SectionID)}
struct TourStop {
    let target:GuideTarget
    let page:Page
    let title,hint:String
    init(_ target:GuideTarget,_ page:Page,_ title:String,_ hint:String) {
        self.target=target;self.page=page;self.title=title;self.hint=hint
    }
    static let stops:[Self]=[
        Self(.launch,.home,"主页","这里显示当前实例和启动进度。点击主按钮即可开始游戏。"),
        Self(.options,.home,"更多启动选项","点击加号可检查模组依赖、补全前置并显示启动日志。"),
        Self(.instances,.home,"切换实例","在这里选择实例，旁边的齿轮用于管理它的设置、存档和模组。"),
        Self(.account,.home,"你的账号","点击头像或名字切换账号、添加离线角色或打开皮肤库。"),
        Self(.rail(.download),.download(.game),"下载","查找游戏版本、整合包、模组、资源包和光影包。"),
        Self(.rail(.saved),.favorites,"收藏","保存喜欢的项目，再按收藏夹管理、分享和安装。"),
        Self(.rail(.online),.servers,"联机","创建陶瓦房间，或在这里输入好友的房间码。"),
        Self(.rail(.preferences),.settings(.launch),"设置","选择 Java、调整内存、管理游戏目录和个性化界面。"),
        Self(.rail(.tools),.tools(.help),"更多","帮助、任务、游戏日志、种子探索器和工具都在这里。")
    ]
}

struct GuideTargets:PreferenceKey {
    static var defaultValue:[GuideTarget:Anchor<CGRect>] {[:]}
    static func reduce(value:inout [GuideTarget:Anchor<CGRect>],nextValue:()->[GuideTarget:Anchor<CGRect>]) {
        value.merge(nextValue()){_,new in new}
    }
}
extension View {
    func guideAnchor(_ target:GuideTarget)->some View {
        anchorPreference(key:GuideTargets.self,value:.bounds){[target:$0]}
    }
}

extension WorkbenchStore {
    var guiding:Bool {settings.guide?.pending==true && !guidePaused}
    func goGuide(_ step:GuideProgress.Step,index:Int=0) {
        let progress=GuideProgress(step:step,index:index)
        guidePaused=false
        settings.guide=progress
        nav.visit(step == .tour ? TourStop.stops[progress.position].page:.home)
    }
    func continueGuide() {
        guard let step=settings.guide?.step else {return}
        goGuide(step == .account ? .install:.tour)
    }
}

struct FirstRun:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let anchors:[GuideTarget:Anchor<CGRect>]
    let value:GuideProgress

    var body:some View {
        if store.guidePaused {
            VStack {
                HStack {
                    Spacer()
                    Button {store.continueGuide()} label:{
                        Label("继续引导",systemImage:"arrow.right.circle").padding(.horizontal,11).padding(.vertical,7)
                    }.buttonStyle(Feedback()).frosted(radius:9).padding(.trailing,154).padding(.top,7)
                }
                Spacer()
            }
        } else if value.step == .tour {
            tour
        } else {
            ZStack {
                Color.black.opacity(0.35)
                VStack(spacing:18) {
                    if value.step == .offer || value.step == .farewell {
                        Image(nsImage:Artwork.logo).renderingMode(.template).resizable().scaledToFit().frame(width:66,height:66)
                    }
                    Text(NativeText.localized(title)).font(.system(size:25,weight:.semibold))
                    Text(NativeText.localized(explanation)).font(.system(size:14)).opacity(0.87)
                        .multilineTextAlignment(.center).fixedSize(horizontal:false,vertical:true)
                    if value.step == .account {account}
                    if value.step == .install {installation}
                    HStack {
                        if value.step != .farewell {
                            Button("跳过引导"){store.goGuide(.skipped)}.buttonStyle(Feedback())
                        }
                        Spacer()
                        actions
                    }.padding(.top,12)
                }.padding(28).frame(width:546)
                    .background(style.paper.opacity(0.66),in:RoundedRectangle(cornerRadius:18))
                    .frosted(radius:18).shadow(color:.black.opacity(0.22),radius:18,y:8)
                    .id(value.step).transition(style.motion ? .opacity.combined(with:.scale(scale:0.96)):.identity)
            }.animation(style.spring,value:value.step)
        }
    }
    private var title:String {
        switch value.step {
        case .offer:return "第一次使用 PCL-LF？"
        case .intro:return "欢迎使用 PCL Living Fork"
        case .account:return "选择登录方式"
        case .install:return "安装游戏"
        default:return NativeText.localized("准备就绪，")+store.player.name
        }
    }
    private var explanation:String {
        switch value.step {
        case .offer:return "需要帮忙设置账号、安装游戏并熟悉工作台吗？随时可以在帮助页面重新开始。"
        case .intro:return "工作台可以管理多个游戏目录。每个实例都能单独选择 Java、内存和游戏资源。"
        case .account:return NativeText.localized("登录后点击右上方「继续引导」。当前为 ")+NativeText.localized(store.player.methodTitle)+" · "+store.player.name
        case .install:return "选择游戏或整合包，在下载页核对组件后安装。已有游戏也可以直接选择它所在的文件夹。"
        default:return "可以从左侧启动游戏。遇到问题时，按 ⌘L 查看游戏日志。"
        }
    }
    @ViewBuilder private var actions:some View {
        switch value.step {
        case .offer:
            Action(title:"开始引导",prominent:true){store.goGuide(.intro)}
        case .intro:
            Action(title:"上一步"){store.goGuide(.offer)}
            Action(title:"下一步",prominent:true){store.goGuide(.account)}
        case .account:
            Action(title:"上一步"){store.goGuide(.intro)}
            Action(title:store.player == .demo ? "跳过登录":"下一步",prominent:true){store.goGuide(.install)}
        case .install:
            Action(title:"上一步"){store.goGuide(.account)}
            Action(title:"浏览工作台",prominent:true){store.goGuide(.tour)}
        default:
            Action(title:"开始使用",prominent:true){store.goGuide(.complete)}
        }
    }
    private var account:some View {
        HStack(spacing:10) {
            ForEach(AccountMode.allCases,id:\.self){method in
                Action(title:method == .microsoft ? "Microsoft 正版":method.rawValue,
                       symbol:method == .external ? "globe":"person",prominent:method == .microsoft) {
                    store.guidePaused=true
                    store.openAccounts(method)
                }
            }
        }
    }
    private var installation:some View {
        HStack(spacing:10) {
            Action(title:"下载游戏",symbol:"arrow.down.to.line",prominent:true){route(.download(.game))}
            Action(title:"安装整合包",symbol:"shippingbox"){route(.download(.modpack))}
            Action(title:"选择目录",symbol:"folder"){route(.settings(.storage))}
        }
    }
    private func route(_ page:Page){store.guidePaused=true;store.nav.visit(page)}

    private var tour:some View {
        let index=value.position
        let item=TourStop.stops[index]
        return GeometryReader {proxy in
            let box=(anchors[item.target].map{proxy[$0]} ?? CGRect(x:15,y:64,width:44,height:44)).insetBy(dx:-6,dy:-6)
            ZStack(alignment:.topLeading) {
                Path {p in
                    p.addRect(CGRect(origin:.zero,size:proxy.size))
                    p.addRoundedRect(in:box,cornerSize:CGSize(width:13,height:13))
                }.fill(.black.opacity(0.55),style:FillStyle(eoFill:true))
                RoundedRectangle(cornerRadius:13).strokeBorder(.white.opacity(0.94),lineWidth:2)
                    .frame(width:box.width,height:box.height).position(x:box.midX,y:box.midY)
                    .shadow(color:.white.opacity(0.34),radius:8)
                VStack(alignment:.leading,spacing:11) {
                    HStack {
                        Text(NativeText.localized(item.title)).font(.system(size:18,weight:.semibold))
                        Spacer()
                        Text("\(index+1) / \(TourStop.stops.count)").font(.callout).opacity(0.8)
                    }
                    Text(NativeText.localized(item.hint)).fixedSize(horizontal:false,vertical:true).frame(minHeight:46,alignment:.leading)
                    HStack {
                        Button("跳过引导"){store.goGuide(.skipped)}.buttonStyle(Feedback())
                        Spacer()
                        Action(title:"上一步"){store.goGuide(index==0 ? .install:.tour,index:index-1)}
                        Action(title:index==TourStop.stops.count-1 ? "完成":"下一步",prominent:true){
                            store.goGuide(index+1==TourStop.stops.count ? .farewell:.tour,index:index+1)
                        }
                    }
                }.padding(17).frame(width:375).background(style.paper,in:RoundedRectangle(cornerRadius:14))
                    .shadow(color:.black.opacity(0.3),radius:16,y:5)
                    .position(x:min(proxy.size.width-200,box.maxX+218),y:min(proxy.size.height-105,max(110,box.midY)))
            }
            .frame(width:proxy.size.width,height:proxy.size.height)
            .contentShape(Rectangle()).animation(style.spring,value:box)
        }
    }
}
