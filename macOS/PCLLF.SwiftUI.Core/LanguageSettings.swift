// SPDX-License-Identifier: MPL-2.0
import SwiftUI

extension Instance {
    var localizedSubtitle:String {
        let engine = loader == "原版" ? NativeText.localized(loader):loader
        return [id == version ? "":version,engine,java > 0 ? "Java \(java)":""].filter{!$0.isEmpty}.joined(separator:" · ")
    }
}

extension NativeText {
    static func sidebar<T:SideItem>(_ item:T)->String {
        if active == "en",let pane = item as? SettingsPane,pane == .resources {return "Downloads & files"}
        return localized(item.rawValue)
    }
}

extension Page {
    var localizedTitle:String {
        if case .project = self {return title}
        return NativeText.localized(title)
    }
}

struct LanguageSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    private var selected:Binding<String> {
        Binding(get:{store.settings.language ?? "system"},set:{value in
            store.settings.language = value == "system" ? nil:value
        })
    }
    var body:some View {
        let code = NativeText.language(store.settings.language)
        let welcome = NativeText.localized("欢迎使用 PCL-LF！",language:code)
        let hint = NativeText.localized("选择一个游戏实例，然后点击「启动游戏」。",language:code)
        SettingsGroup(title:"语言") {
            SettingsRow(title:"界面语言",note:"仅更改启动器的显示语言，不影响 Minecraft 的语言设置。") {
                GlassChoice(title:"界面语言",selection:selected,values:["system","zh-Hans","en"],verbatimValues:true) {code in
                    switch code {
                    case "zh-Hans":return "简体中文"
                    case "en":return "English"
                    default:return NativeText.localized("跟随系统")
                    }
                }
            }
        }
        Surface(title:"示例文本") {
            HStack(spacing:16) {
                Image(systemName:"globe").font(.system(size:27)).frame(width:52,height:52)
                    .background(style.selection,in:Circle())
                VStack(alignment:.leading,spacing:7) {
                    Text(verbatim:welcome).font(.system(size:18,weight:.semibold))
                    Text(verbatim:hint).font(.system(size:13)).opacity(0.86)
                        .fixedSize(horizontal:false,vertical:true)
                }.frame(maxWidth:.infinity,alignment:.leading)
                Text(verbatim:code == "en" ? "en-US":"zh-CN").font(.system(size:12,weight:.medium))
                    .padding(.horizontal,10).padding(.vertical,5).background(style.selection,in:Capsule())
            }.padding(4).accessibilityElement(children:.combine)
        }
    }
}
