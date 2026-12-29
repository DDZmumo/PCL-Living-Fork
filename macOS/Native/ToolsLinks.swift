// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

private struct FriendSite:Identifiable {
    let name,detail,address:String
    let image:String?
    var id:String {address}
    init(_ name:String,_ detail:String,_ address:String,_ image:String? = nil) {
        self.name = name
        self.detail = detail
        self.address = address
        self.image = image
    }
}

// Keep the same category order, labels, local artwork and destinations as GlassLinksPage.
struct ToolsLinks:View {
    @Environment(\.workbench) private var style
    @State private var index = 0
    @Namespace private var tabs
    private static let groups:[(tab:String,title:String,sites:[FriendSite])] = [
        ("启动器","游戏启动器",[
            .init("PCL","Plain Craft Launcher","https://github.com/Meloong-Git/PCL","pcl.png"),
            .init("PCLSE","Java 版与基岩版","https://github.com/Hydrogen-Peroxide/PCL-Symbio-Edition","pclse.png"),
            .init("BedrockBoot","基岩版启动器","https://github.com/Round-Studio/BedrockBoot","bedrockboot.png"),
            .init("HMCL","跨平台启动器","https://hmcl.huangyuhui.net/","hmcl.ico"),
            .init("BakaXL","Windows 启动器","https://www.bakaxl.com/","bakaxl.ico"),
            .init("Prism Launcher","多实例与整合包管理","https://prismlauncher.org/","prism.png"),
            .init("PCL-CE","PCL 社区版","https://github.com/PCL-Community/PCL-CE","pclce.png"),
            .init("MultiMC","独立管理多个实例","https://multimc.org/"),
            .init("Fold Craft Launcher","在安卓上玩 Java 版","https://fcl-team.github.io/","fcl.png")
        ]),
        ("资源","资源与社区",[
            .init("Modrinth","模组、光影与整合包","https://modrinth.com/"),
            .init("CurseForge","模组与整合包下载","https://www.curseforge.com/minecraft","curseforge.ico"),
            .init("MC 百科","中文模组资料库","https://www.mcmod.cn/","mcmod.ico"),
            .init("Minecraft","游戏官网与最新资讯","https://www.minecraft.net/zh-hans","minecraft.png"),
            .init("Minecraft Wiki","游戏资料与教程","https://zh.minecraft.wiki/","wiki.png"),
            .init("NameMC","皮肤与披风","https://namemc.com/")
        ]),
        ("工具","实用工具",[
            .init("mclo.gs","分享与分析游戏日志","https://mclo.gs/","mclogs.ico"),
            .init("Chunk Base","种子地图与结构定位","https://www.chunkbase.com/apps/seed-map"),
            .init("Blockbench","模型与动画编辑","https://blockbench.net/","blockbench.png"),
            .init("MCreator","可视化模组开发","https://mcreator.net/","mcreator.png"),
            .init("Misode","数据包生成器","https://misode.github.io/","misode.png"),
            .init("MCStacker","游戏指令生成器","https://mcstacker.net/","mcstacker.ico")
        ]),
        ("游戏核心","加载器与服务端",[
            .init("Forge","模组加载器","https://files.minecraftforge.net/net/minecraftforge/forge/","forge.png"),
            .init("NeoForge","模组加载器","https://neoforged.net/","neoforge.png"),
            .init("Fabric","轻量模组加载器","https://fabricmc.net/","fabric.png"),
            .init("Quilt","模组加载器","https://quiltmc.org/","quilt.png"),
            .init("PaperMC","高性能插件服务端","https://papermc.io/","paper.png"),
            .init("Purpur","可定制的服务端","https://purpurmc.org/","purpur.ico")
        ])
    ]
    var body:some View {
        GeometryReader {bounds in
            let width = max(1,bounds.size.width - 58)
            let count = width >= 738 ? 3 : width >= 452 ? 2:1
            VStack(alignment:.leading,spacing:10) {
                HStack(spacing:0) {
                    ForEach(0...Self.groups.count,id:\.self) {choice in
                        Button {index = choice} label:{
                            Text(choice == 0 ? "全部":Self.groups[choice-1].tab)
                                .font(.system(size:13,weight:choice == index ? .semibold:.regular))
                                .frame(width:min(82,(width-8)/5),height:30)
                                .background {
                                    if choice == index {
                                        RoundedRectangle(cornerRadius:8).fill(style.selection)
                                            .matchedGeometryEffect(id:"links",in:tabs)
                                    }
                                }
                        }.buttonStyle(Feedback()).accessibilityAddTraits(choice == index ? .isSelected:[])
                    }
                }.padding(4).frosted().animation(style.spring,value:index)
                ScrollView {
                    VStack(alignment:.leading,spacing:18) {
                        ForEach(Self.groups.indices,id:\.self) {i in
                            if index == 0 || index == i+1 {
                                let group = Self.groups[i]
                                VStack(alignment:.leading,spacing:9) {
                                    HStack(spacing:9) {
                                        Text(group.title).font(.system(size:16,weight:.semibold))
                                        Text(String(group.sites.count)).font(.system(size:12)).opacity(0.84)
                                    }.padding(.horizontal,8).padding(.vertical,3).background {CaptionFrost()}
                                    LazyVGrid(columns:Array(repeating:GridItem(.flexible(),spacing:10),count:count),spacing:10) {
                                        ForEach(group.sites) {site in FriendCard(site:site)}
                                    }
                                }
                            }
                        }
                    }.padding(.trailing,10).padding(.top,4).padding(.bottom,24)
                }.id(index)
            }.padding(.horizontal,24).padding(.top,4)
        }
    }
}

private struct FriendCard:View {
    @Environment(\.workbench) private var style
    @State private var hovering = false
    let site:FriendSite
    var body:some View {
        Button {
            if let url = URL(string:site.address) {NSWorkspace.shared.open(url)}
        } label:{
            HStack(spacing:10) {
                Group {
                    if let name = site.image,let image = NSImage(contentsOf:Package.resources.appendingPathComponent("Links/"+name)) {
                        Image(nsImage:image).resizable().scaledToFit()
                    } else {Image(systemName:"arrow.up.right.square").font(.system(size:23))}
                }.frame(width:34,height:34)
                VStack(alignment:.leading,spacing:2) {
                    Text(site.name).font(.system(size:14.5,weight:.semibold))
                    Text(site.detail).font(.system(size:12)).opacity(0.85)
                }.frame(maxWidth:.infinity,alignment:.leading).fixedSize(horizontal:false,vertical:true)
                Image(systemName:"arrow.up.right").font(.system(size:13,weight:.medium)).opacity(0.85)
            }.padding(.leading,13).padding(.trailing,11).padding(.vertical,9).frame(minHeight:57)
                .background(hovering ? style.selection:.clear).frosted(radius:9)
        }.buttonStyle(Feedback()).help(site.address)
            .onHover {hovering = $0}.animation(style.fade,value:hovering)
    }
}
