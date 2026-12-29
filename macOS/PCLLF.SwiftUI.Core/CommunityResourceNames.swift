// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct ResourceNameHint:Equatable {
    let slug:String
    let wiki:Int
    var request:Parameters {["slug":slug,"wiki":wiki]}
}

extension Project {
    var resourceHint:ResourceNameHint? {
        guard (kind == "mod" || kind == "datapack"),let slug,!slug.isEmpty,let wikiID,wikiID>0,
              let translatedName,!translatedName.isEmpty else {return nil}
        return ResourceNameHint(slug:slug,wiki:wikiID)
    }
    func namingInput(_ input:Parameters,settings:Preferences)->Parameters {
        guard let resourceHint else {return input}
        var result = input
        result["resourceNaming"] = settings.resourceNaming ?? 1
        result["resourceNames"] = [id:resourceHint.request]
        return result
    }
    func suggestedName(_ original:String,style:Int?)->String {
        guard resourceHint != nil,let translatedName else {return original}
        return CommunityNames.file(original,translation:translatedName,style:style ?? 1)
    }
}

enum CommunityNames {
    static func file(_ original:String,translation:String,style:Int)->String {
        guard !translation.isEmpty,translation.rangeOfCharacter(from:.controlCharacters.union(.init(charactersIn:"/\\:"))) == nil
        else {return original}
        let candidate:String
        switch style {
        case 0:candidate = "【"+translation+"】"+original
        case 1:candidate = "["+translation+"] "+original
        case 2:candidate = translation+"-"+original
        case 3:
            let file = original as NSString
            let suffix = file.pathExtension
            candidate = file.deletingPathExtension+"-"+translation+(suffix.isEmpty ? "":"."+suffix)
        default:return original
        }
        return candidate.utf16.count<=120 && candidate.utf8.count<=200 && !candidate.hasPrefix(".") ? candidate:original
    }
    static func showBanner(_ pane:InstancePane,enabled:Bool?,reviewing:Bool,hidden:Bool)->Bool {
        !reviewing && (pane == .mods ? enabled != false:!hidden)
    }
    static func stem(_ id:String)->String {
        let value = id.lowercased().hasSuffix(".disabled") ? String(id.dropLast(9)):id
        return (value as NSString).deletingPathExtension
    }
}

struct CommunityNameSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    private func binding<T>(_ key:WritableKeyPath<Preferences,T?>,_ fallback:T)->Binding<T> {
        Binding(get:{store.settings[keyPath:key] ?? fallback},set:{value in store.settings[keyPath:key] = value})
    }
    private var style:Int {min(4,max(0,store.settings.resourceNaming ?? 1))}
    var body:some View {
        SettingsGroup(title:"社区资源") {
            CommunityDownloadSettings()
            SettingsRow(title:"文件名格式",note:"仅用于有对应译名的社区资源。前置和整合包内的文件保留作者命名。") {
                GlassChoice(title:"文件名格式",selection:binding(\.resourceNaming,1),values:[0,1,2,3,4]) {index in
                    ["中文括号前缀","方括号前缀","译名在前","译名在后","原始文件名"][min(4,max(0,index))]
                }
            }
            Text(CommunityNames.file("create-1.21.1-6.0.4.jar",translation:"机械动力",style:style))
                .font(.system(size:12,design:.monospaced)).textSelection(.enabled).lineLimit(1)
                .truncationMode(.middle).opacity(0.82).padding(.bottom,12)
            Divider()
            SettingsRow(title:"Mod 列表显示",note:"可切换标题和详情中的译名与文件名。") {
                GlassChoice(title:"Mod 列表显示",selection:binding(\.modTitleStyle,0),values:[0,1]){
                    $0 == 0 ? "标题显示译名":"标题显示文件名"
                }
            }
        }
        SettingsGroup(title:"辅助功能") {
            SettingsRow(title:"游戏语言自动设为中文",note:"首次启动时默认使用简体中文，保留已经选择的语言。") {
                Toggle("游戏语言自动设为中文",isOn:binding(\.firstChinese,true)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            SettingsRow(title:"模组更新提醒",note:"在实例的模组页显示可用更新提示。关闭后仍可筛选可更新的模组。") {
                Toggle("模组更新提醒",isOn:binding(\.showModBanner,true)).labelsHidden().toggleStyle(GlassSwitch())
            }
        }
    }
}
