// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct WorkbenchSide:View {
    @EnvironmentObject var desk:Desk
    private struct Item:Identifiable {
        let id:String
        let label:String
        let icon:String
        init(_ id:String,_ label:String,_ icon:String=""){self.id=id;self.label=label;self.icon=icon}
    }
    private static let settings:[Item]=[
        Item("HeadGame","游戏"),Item("ItemLaunch","启动选项","GlassSideLaunch"),Item("ItemJava","Java","cup.and.saucer.fill"),
        Item("ItemPersonal","游戏设置同步","slider.horizontal.3"),
        Item("HeadStorage","资源与存档"),Item("ItemDownload","下载与资源","GlassSideDownload"),
        Item("ItemBackup","备份与还原","IconButtonSave"),
        Item("HeadLauncher","启动器"),Item("ItemUI","个性化","GlassSidePersonalization"),
        Item("ItemSystem","通用","GlassSideSystem"),Item("ItemLink","联机","GlassLink"),
        Item("ItemUpdate","更新","arrow.triangle.2.circlepath")
    ]
    @MainActor static func heading(_ desk:Desk) -> String {
        switch desk.screen {
        case .home:return "启动日志"
        case .settings:return settings.first{$0.id==desk.areaSettings}?.label ?? "设置"
        case .download:
            if let release=desk.selectedDownload {return "Minecraft "+release.id}
            return classic.title("PageDownloadLeft",desk.areaDownload,"下载")
        case .more:return classic.title("ClassicOther",desk.areaOther,"更多")
        case .account:return classic.title("ClassicAccounts",desk.areaAccount,"账号与皮肤库")
        case .favorites:return classic.title("ClassicFavorites",desk.areaFavorites,"收藏")
        case .instance,.content,.worlds:return classic.title("PageInstanceLeft",desk.areaInstance,"实例设置")
        default:return desk.screen.rawValue
        }
    }
    private var title:String {
        if [Screen.instance,.content,.worlds].contains(desk.screen){return desk.current?.name ?? "实例设置"}
        return desk.screen.rawValue
    }
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            Text(title).font(.system(size:20,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.7)
                .padding(.horizontal,22).padding(.top,20).padding(.bottom,10)
            if desk.screen == .settings {
                ScrollView {
                    VStack(alignment:.leading,spacing:1) {
                        ForEach(Self.settings){item in
                            if item.id.hasPrefix("Head") {
                                Text(item.label).font(.system(size:12,weight:.medium)).opacity(0.75)
                                    .padding(.horizontal,12).padding(.top,14).padding(.bottom,2)
                            } else {
                                GlassTool(item.label,selected:desk.areaSettings==item.id,size:nil,height:33,action:{desk.areaSettings=item.id}) {
                                    HStack(spacing:9) {
                                        if item.icon.contains("."){Image(systemName:item.icon).font(.system(size:15)).frame(width:17)}
                                        else {LFIcon(item.icon,16).frame(width:17)}
                                        Text(item.label).font(.system(size:14))
                                        Spacer(minLength:0)
                                    }.padding(.horizontal,11)
                                }
                            }
                        }
                    }.padding(.horizontal,12).padding(.bottom,12)
                }
            } else {PageSide().padding(.horizontal,10)}
            Spacer(minLength:0)
        }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.topLeading)
    }
}
