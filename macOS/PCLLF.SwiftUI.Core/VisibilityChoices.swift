// SPDX-License-Identifier: MPL-2.0
import SwiftUI

extension Preferences {
    static func navigationKey<T>(_ item:T)->String {String(describing:T.self)+"."+String(describing:item)}
    func isVisible<T>(_ item:T)->Bool {
        if let section = item as? SectionID,section == .play {return true}
        if let pane = item as? SettingsPane,pane == .appearance {return true}
        if let tool = item as? Tool,tool == .help {return true}
        if let category = item as? ContentType,category == .game {return true}
        return hiddenNavigation?.contains(Self.navigationKey(item)) != true
    }
    func sidebar<T:SideItem>(_ type:T.Type,showAll:Bool = false)->[(item:T,heading:String?)] {
        var heading:String?
        var rows:[(item:T,heading:String?)] = []
        for item in T.allCases {
            if let title = item.groupTitle {heading = title}
            if showAll || isVisible(item) {
                rows.append((item,heading))
                heading = nil
            }
        }
        return rows
    }
}

extension WorkbenchStore {
    // Hiding a shortcut does not disable its underlying feature. Direct links
    // and the application menu remain usable, including Command-comma.
    func showSection(_ tab:SectionID) {
        nav.navigate(tab)
        if showHiddenNavigation {return}
        switch nav.page {
        case .settings(let pane) where !settings.isVisible(pane):
            nav.visit(.settings(settings.sidebar(SettingsPane.self).first?.item ?? .appearance))
        case .download(let category) where !settings.isVisible(category):nav.visit(.download(.game))
        case .tools(let tool) where !settings.isVisible(tool):nav.visit(.tools(.help))
        default:break
        }
    }
}

struct VisibilityChoices:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style

    private func choices<T:Hashable>(_ title:String,_ values:[T],text:@escaping(T)->String,icon:@escaping(T)->String)->some View {
        VStack(alignment:.leading,spacing:6) {
            Text(NativeText.localized(title)).font(.system(size:13,weight:.medium)).opacity(0.85)
            LazyVGrid(columns:[GridItem(.adaptive(minimum:142),spacing:7)],spacing:7) {
                ForEach(values,id:\.self) {value in
                    let visible = store.settings.isVisible(value)
                    Button {
                        let key = Preferences.navigationKey(value)
                        var hidden = store.settings.hiddenNavigation ?? []
                        if visible {hidden.insert(key)} else {hidden.remove(key)}
                        withAnimation(style.spring) {store.settings.hiddenNavigation = hidden}
                    } label:{
                        HStack(spacing:6) {
                            LauncherGlyph(symbol:icon(value),size:15)
                            Text(NativeText.localized(text(value))).font(.system(size:13)).lineLimit(1)
                            Spacer(minLength:2)
                            Image(systemName:visible ? "eye":"eye.slash").imageScale(.small)
                        }.padding(.horizontal,9).frame(minHeight:34)
                            .background(visible ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:8))
                            .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
                            .contentShape(Rectangle())
                    }.buttonStyle(Feedback()).accessibilityLabel(NativeText.localized(text(value)))
                        .accessibilityValue(visible ? "已显示":"已隐藏")
                        .help(NativeText.localized(visible ? "隐藏":"显示")+" "+NativeText.localized(text(value)))
                }
            }
        }
    }

    var body:some View {
        DisclosureCard(title:"页面与功能显隐") {
            Text("点按切换侧栏入口。隐藏后仍能从菜单或相关页面进入。按 ⌘, 可回到设置。")
                .font(.callout).fixedSize(horizontal:false,vertical:true)
            choices("主导航",SectionID.allCases.filter{$0 != .play},text:{$0.rawValue},icon:{$0.symbol})
            choices("下载",ContentType.allCases.filter{$0 != .game},text:{$0.rawValue},icon:{$0.icon})
            choices("设置",SettingsPane.allCases.filter{$0 != .appearance},text:{$0.rawValue},icon:{$0.icon})
            choices("更多",Tool.allCases.filter{$0 != .help},text:{$0.rawValue},icon:{$0.icon})
            HStack {
                Text("已隐藏 \(store.settings.hiddenNavigation?.count ?? 0) 项").font(.callout)
                Spacer()
                Toggle("临时显示",isOn:$store.showHiddenNavigation).toggleStyle(WorkbenchCheckBox())
                Action(title:"全部显示",symbol:"eye"){
                    store.showHiddenNavigation = false
                    store.settings.hiddenNavigation = nil
                }
            }.disabled(store.settings.hiddenNavigation?.isEmpty != false && !store.showHiddenNavigation)
        }
    }
}
