// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct SidebarGlyph:View {
    let label:String
    let symbol:String
    private static let names = [
        "原版游戏":"Install","Mod":"Mod","模组":"Mod","整合包":"Pack","地图":"Map","数据包":"DataPack",
        "资源包":"ResourcePack","光影包":"Shader","启动选项":"Launch","Java":"Java","游戏设置同步":"Sync",
        "基础设置同步":"Sync","游戏目录":"Open","下载与资源":"Download","备份与还原":"Save",
        "个性化":"Personalization","通用":"System","按键管理":"Keyboard","克隆":"Copy","设置":"Setup",
        "登录方式":"User","存档":"Map","截图":"ResourcePack","投影/原理图":"DataPack","投影管理":"DataPack",
        "种子探索器":"Map","工具百宝箱":"Toolbox","帮助":"Help","日志":"Logs","友情链接":"Links",
        "关于与鸣谢":"About","任务管理":"List"
    ]
    private static let cache = NSCache<NSString,NSImage>()
    static func releaseCachedImages() {cache.removeAllObjects()}
    static func image(for name:String)->NSImage? {
        if let loaded = cache.object(forKey:name as NSString) {return loaded}
        let url = Package.resources.appendingPathComponent("Sidebar/"+name+".svg")
        guard let image = NSImage(contentsOf:url) else {return nil}
        image.isTemplate = true
        cache.setObject(image,forKey:name as NSString)
        return image
    }
    var body:some View {
        if let name = Self.names[label],let image = Self.image(for:name) {
            Image(nsImage:image).resizable().renderingMode(.template)
                .interpolation(.high).scaledToFit().frame(width:17,height:17).accessibilityHidden(true)
        } else {LauncherGlyph(symbol:symbol,size:17)}
    }
}
