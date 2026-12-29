// SPDX-License-Identifier: MPL-2.0
import SwiftUI

enum LegacyVersion {
    static let lite = Set(["1.8.9","1.9","1.9.4","1.10.2","1.11","1.11.2","1.12","1.12.1","1.12.2"])
    static func java8(_ id:String)->Bool {
        id == "1.8.9" || id.range(of:#"^1\.(9|10|11|12)(\.[0-9]+)?$"#,options:.regularExpression) != nil
    }
    static func adjusted(_ id:String)->Bool {
        id.range(of:#"^1\.(13|14|15|16|17|18)(\.[0-9]+)?$"#,options:.regularExpression) != nil
    }
    static let consent = "允许下载并校验社区提供的 LWJGL 2、JInput 原生库及所选加载器"
    static func choices(_ game:String)->[Loader] {
        if java8(game) {return lite.contains(game) ? [.liteLoader]:[]}
        return adjusted(game) ? [.fabric]:[.forge,.neoforge,.fabric]
    }
}

struct LegacyVersionNotice:View {
    let game:String
    var body:some View {
        if LegacyVersion.java8(game) || LegacyVersion.adjusted(game) {
            VStack(alignment:.leading,spacing:7) {
                Label("旧版 Apple 芯片兼容模式",systemImage:"info.circle").fontWeight(.medium)
                if LegacyVersion.java8(game) {
                    Text("需 ARM64 Java 8。将使用经校验的 MinecraftMachina LWJGL 2 和 JInput 原生库。旧版部分功能和模组可能不兼容。")
                    HStack {
                        Link("原生库清单",destination:URL(string:"https://meta.prismlauncher.org/v1/org.lwjgl/2.9.4-nightly-20150209.json")!)
                        Link("LWJGL 2 发行说明",destination:URL(string:"https://github.com/MinecraftMachina/lwjgl/releases/tag/2.9.4-20150209-mmachina.2")!)
                    }
                } else {
                    Text("使用 Mojang 1.19 清单中的 ARM64 支持库，保留所选游戏版本。建议使用 ARM64 Java 17，部分旧模组可能不兼容。")
                }
            }.font(.callout).fixedSize(horizontal:false,vertical:true).padding(14)
                .frame(maxWidth:.infinity,alignment:.leading).frosted()
        }
    }
}
