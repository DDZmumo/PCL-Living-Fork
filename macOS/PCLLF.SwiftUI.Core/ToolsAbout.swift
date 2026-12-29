// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct ToolsAbout:View {
    @Environment(\.workbench) private var style
    @State private var opened:Set<String> = []
    private func visit(_ url:String) {
        if let address = URL(string:url) {NSWorkspace.shared.open(address)}
    }
    private func person(_ name:String,_ caption:String,_ image:String,author:Bool = false)->some View {
        HStack(spacing:11) {
            if let avatar = NSImage(contentsOf:Package.resources.appendingPathComponent(image)) {
                Image(nsImage:avatar).resizable().scaledToFill().frame(width:author ? 36:32,height:author ? 36:32).clipShape(Circle())
            }
            VStack(alignment:.leading,spacing:2) {
                Text(name).font(.system(size:14,weight:.semibold))
                Text(NativeText.localized(caption)).font(.system(size:12)).opacity(0.85)
            }
            Spacer(minLength:0)
            if author {
                Action(title:"支持原作者",symbol:"heart") {visit("https://meloong.com/afd/a/LTCat")}
            } else if name == "DDZmumo" {
                IconAction(symbol:"arrow.up.right",help:"GitHub 主页"){visit("https://github.com/DDZmumo")}
            }
        }.padding(.vertical,10)
    }
    private var identity:some View {
        VStack(alignment:.leading,spacing:10) {
            HStack(spacing:14) {
                Image(nsImage:Artwork.logo).resizable().renderingMode(.template).scaledToFit().frame(width:56,height:56)
                VStack(alignment:.leading,spacing:4) {
                    Text("PCL Living Fork").font(.system(size:23,weight:.semibold))
                    HStack(spacing:8) {
                        Text("macOS").padding(.horizontal,8).padding(.vertical,2)
                            .background(style.selection,in:Capsule())
                        Text(NativeText.localized("基线版本 ")+Package.version).opacity(0.85)
                    }.font(.system(size:12))
                }
            }
            Text("基于 PCL 的第三方修改版").font(.system(size:13)).opacity(0.85)
            HStack(spacing:8) {
                Action(title:"发行记录",symbol:"arrow.up.right",prominent:true){visit("https://github.com/DDZmumo/PCL-Living-Fork/releases")}
                Action(title:"项目仓库",symbol:"arrow.up.right"){visit("https://github.com/DDZmumo/PCL-Living-Fork")}
            }
        }
    }
    private func detail<Content:View>(_ title:String,_ icon:String,@ViewBuilder body:()->Content)->some View {
        let expanded = opened.contains(title)
        return VStack(alignment:.leading,spacing:0) {
            Button {
                withAnimation(style.spring) {
                    if expanded {opened.remove(title)} else {opened.insert(title)}
                }
            } label:{
                HStack(spacing:12) {
                    LauncherGlyph(symbol:icon,size:20)
                    Text(NativeText.localized(title)).font(.system(size:14,weight:.semibold))
                    Spacer()
                    Image(systemName:"chevron.down").rotationEffect(.degrees(expanded ? 180:0))
                }.frame(minHeight:52)
            }.buttonStyle(Feedback()).accessibilityValue(expanded ? "已展开":"已折叠")
            if expanded {
                VStack(alignment:.leading,spacing:10) {body()}
                    .font(.system(size:13)).fixedSize(horizontal:false,vertical:true).padding(.bottom,14)
                    .transition(style.motion ? .opacity.combined(with:.offset(y:-7)):.identity)
            }
        }
    }
    var body:some View {
        VStack(spacing:12) {
            VStack(spacing:0) {
                person("龙腾猫跃","PCL 原作者","LTCat.jpg",author:true)
                Divider()
                ViewThatFits(in:.horizontal) {
                    HStack(spacing:0) {
                        identity.frame(minWidth:288,alignment:.leading)
                        Spacer(minLength:0)
                        AboutSkyline().frame(minWidth:187,maxWidth:210).frame(height:124)
                    }
                    identity.frame(maxWidth:.infinity,alignment:.leading)
                }.padding(.vertical,14)
                Divider()
                HStack(spacing:14) {
                    person("HerobrineXia","PCL 协力开发者","HerobrineXia.png")
                    Divider().frame(height:32)
                    person("DDZmumo","PCLLF 维护者","DDZmumo.png")
                }
            }.padding(.horizontal,18).frosted(radius:14)
            VStack(spacing:0) {
                detail("原项目鸣谢","person.2") {
                    Text("bangbang93、MC 百科、z0z0r4、EasyTier、重庆大学开源软件镜像站、00ll00、Patrick、Hao_Tian、Minecraft 中文论坛和 PCL 内群的各位。")
                    Action(title:"PCL 原作仓库",symbol:"arrow.up.right"){visit("https://github.com/Meloong-Git/PCL")}
                }
                Divider()
                detail("项目说明","info.circle") {
                    Text("PCL Living Fork 是基于 PCL 原项目的第三方修改版本，由 DDZmumo 维护。源码基线与逆向参考说明见项目 NOTICE。")
                    Action(title:"查看项目说明",symbol:"doc.text") {NSWorkspace.shared.open(Package.resources.appendingPathComponent("Legal/NOTICE.md"))}
                }
                Divider()
                detail("隐私与法律","hand.raised") {
                    Text("微软登录、版本查询和资源下载会向对应服务发起网络请求。登录凭据保存在系统钥匙串中。")
                    Text("非 MINECRAFT 官方产品。未经 MOJANG 或 MICROSOFT 批准，也不与 MOJANG 或 MICROSOFT 关联。")
                    Action(title:"用户协议与免责声明",symbol:"arrow.up.right"){visit("https://shimo.im/docs/rGrd8pY8xWkt6ryW#anchor-RnU9")}
                }
                Divider()
                detail("许可与版权声明","doc.text") {
                    Text("PCLLF 确认原创的独立源码采用 MPL-2.0。继承的 PCL 代码、混合来源及第三方组件保留各自许可。")
                    Action(title:"离线许可与来源",symbol:"folder"){NSWorkspace.shared.open(Package.resources.appendingPathComponent("Legal"))}
                }
            }.padding(.horizontal,18).padding(.vertical,3).frosted(radius:14)
        }
    }
}

// Native vector rendition of GlassAboutPage.Skyline, on the original 216 × 128 canvas.
private struct AboutSkyline:View {
    @Environment(\.workbench) private var style
    var body:some View {
        Canvas {context,size in
            let scale = min(size.width/216,size.height/128)
            context.scaleBy(x:scale,y:scale)
            func draw(_ groups:[[CGFloat]],alpha:Double,stroke:CGFloat = 0) {
                var path = Path()
                for points in groups {
                    path.move(to:CGPoint(x:points[0],y:points[1]))
                    for i in stride(from:2,to:points.count,by:2) {
                        path.addLine(to:CGPoint(x:points[i],y:points[i+1]))
                    }
                    if stroke == 0 {path.closeSubpath()}
                }
                if stroke > 0 {
                    context.stroke(path,with:.color(style.ink.opacity(alpha)),style:StrokeStyle(lineWidth:stroke,lineCap:.round,lineJoin:.round))
                } else {
                    context.fill(path,with:.color(style.ink.opacity(alpha)))
                }
            }
            draw([[10,84,82,120],[12,68,122,123],[100,120,204,68],[146,120,206,90],[10,92,162,16],[36,103,197,22]],alpha:0.095,stroke:1)
            draw([[48,68,116,34,184,68,116,102]],alpha:0.14)
            draw([[48,68,116,102,116,122,48,88]],alpha:0.21)
            draw([[184,68,116,102,116,122,184,88]],alpha:0.07)
            draw([[48,68,116,34,184,68,184,88,116,122,48,88,48,68],[48,68,116,102,184,68],[116,102,116,122]],alpha:0.56,stroke:1.25)
            draw([[48,74,116,108,184,74],[60,80,60,91],[76,88,76,98],[96,98,96,110],[135,101,135,110],[158,87,158,101],[173,81,173,92]],alpha:0.32,stroke:1)
            draw([[55,80,62,83.5,62,87.5,55,84],[84,96,92,100,92,105,84,101],[120,114,126,111,126,115,120,118],[151,96,158,92.5,158,96.5,151,100]],alpha:0.19)
            draw([[72,80,100,66,130,81,160,66],[86,87,100,80,116,88,130,81],[130,95,160,80],[62,61,83,71]],alpha:0.26,stroke:1)
            draw([[89,45,89,64,97,68,97,49],[139,51,139,66,145,69,145,54]],alpha:0.44)
            draw([[73,30,97,18,121,30,97,42],[129,42,145,34,161,42,145,50]],alpha:0.48)
            draw([[73,30,97,42,97,58,73,46],[129,42,145,50,145,61,129,53]],alpha:0.32)
            draw([[121,30,97,42,97,58,121,46],[161,42,145,50,145,61,161,53]],alpha:0.14)
            draw([[73,30,97,18,121,30,121,46,97,58,73,46,73,30],[73,30,97,42,121,30],[97,42,97,58],
                  [97,58,97,68,104,64,104,55],[89,54,89,64,97,68],[129,42,145,34,161,42,161,53,145,61,129,53,129,42],
                  [129,42,145,50,161,42],[145,50,145,69,151,66,151,58],[139,58,139,66,145,69]],alpha:0.68,stroke:1.15)
            draw([[23,51,32,46.5,41,51,41,60,32,64.5,23,60,23,51],[23,51,32,55.5,41,51],[32,55.5,32,64.5],
                  [168,22,179,16.5,190,22,190,33,179,38.5,168,33,168,22],[168,22,179,27.5,190,22],[179,27.5,179,38.5]],alpha:0.48,stroke:1)
            draw([[23,51,32,46.5,41,51,32,55.5],[168,22,179,16.5,190,22,179,27.5]],alpha:0.28)
            draw([[55,22,55,32],[50,27,60,27],[134,11,134,17],[131,14,137,14],[197,47,197,55],[193,51,201,51],[29,83,29,89],[26,86,32,86]],alpha:0.7,stroke:1.4)
        }.allowsHitTesting(false).accessibilityHidden(true)
    }
}
