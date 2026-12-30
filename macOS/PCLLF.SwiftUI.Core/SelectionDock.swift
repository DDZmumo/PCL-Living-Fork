// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct DockAction:Identifiable {
    let title,symbol:String
    let enabled,danger:Bool
    let run:()->Void
    var id:String {title}
    init(_ title:String,_ symbol:String,enabled:Bool = true,danger:Bool = false,run:@escaping ()->Void) {
        self.title = title
        self.symbol = symbol
        self.enabled = enabled
        self.danger = danger
        self.run = run
    }
}

private enum DockDensity {case full,tight,icons}

private struct DockCommand:View {
    @Environment(\.workbench) private var style
    @Environment(\.colorSchemeContrast) private var contrast
    @State private var hover = false
    @FocusState private var focus:Bool
    let item:DockAction
    let density:DockDensity
    var cancel = false
    private var tint:Color {
        if contrast == .increased {return style.ink}
        if item.danger {return style.dark ? Color(red:1,green:0.50,blue:0.46):Color(red:0.73,green:0.13,blue:0.09)}
        return style.ink.opacity(cancel ? 0.86:1)
    }
    @ViewBuilder private var glyph:some View {
        let size:CGFloat = density == .icons ? 15:13.5
        if let name = ["arrow.up.to.line":"DockUpdate","lock":"DockLock","lock.open":"DockUnlock",
                       "checkmark.circle":"DockEnable","minus.circle":"DockDisable","trash":"DockDelete",
                       "xmark":"DockCancel","square.and.arrow.up":"Save"][item.symbol],
           let picture = SidebarGlyph.image(for:name) {
            Image(nsImage:picture).resizable().renderingMode(.template)
                .interpolation(.high).scaledToFit().frame(width:size,height:size)
        } else {
            Image(systemName:item.symbol).font(.system(size:size)).frame(width:size,height:size)
        }
    }
    var body:some View {
        let shape = RoundedRectangle(cornerRadius:9,style:.continuous)
        Button(action:item.run) {
            HStack(spacing:5.5) {
                glyph
                if density != .icons {Text(verbatim:NativeText.localized(item.title)).font(.system(size:12.5,weight:.medium)).lineLimit(1)}
            }
            .padding(.leading,density == .full ? 9:density == .tight ? 5:0)
            .padding(.trailing,density == .full ? 10:density == .tight ? 5:0)
            .frame(width:density == .icons ? 30:nil,height:32)
            .foregroundStyle(tint)
            .background {
                if item.danger {
                    shape.fill(Color(red:1,green:0.27,blue:0.23).opacity(style.dark ? 0.118:0.078))
                }
                shape.fill(tint.opacity(hover && item.enabled ? 0.09:0))
            }
            .overlay(shape.strokeBorder(focus ? style.ink.opacity(0.72):.clear))
            .contentShape(shape)
        }
        .buttonStyle(Feedback()).focused($focus).disabled(!item.enabled)
        .onHover {hover = $0}.animation(style.fade,value:hover)
        .help(NativeText.localized(item.title)).accessibilityLabel(NativeText.localized(item.title))
        .padding(.horizontal,density == .full ? 2:density == .tight ? 1:0)
    }
}

/// The status, available commands and dismissal form a single indivisible row.
/// Try the actual localized widths before abbreviating the labels.
struct SelectionDock:View {
    @Environment(\.workbench) private var style
    @Environment(\.colorSchemeContrast) private var contrast
    let status:String
    let count:Int
    let actions:[DockAction]
    let dismiss:()->Void

    static let spring = Animation.spring(response:0.24,dampingFraction:0.86)
    static var transition:AnyTransition {
        .opacity.combined(with:.offset(y:12)).combined(with:.scale(scale:0.96,anchor:.bottom))
    }
    private var accent:Color {
        if contrast == .increased {return style.ink}
        return style.selectionTone?.color ?? (style.dark ? Color(red:1,green:0.62,blue:0.74):Color(red:0.74,green:0.21,blue:0.42))
    }
    private var divider:some View {
        style.ink.opacity(contrast == .increased ? 0.65:style.dark ? 0.12:0.10)
            .frame(width:1,height:16).padding(.horizontal,4).accessibilityHidden(true)
    }
    private func row(_ density:DockDensity)->some View {
        HStack(spacing:0) {
            HStack(spacing:7) {
                if density != .icons {Circle().fill(accent).frame(width:6,height:6)}
                Text(verbatim:density == .icons ? String(count):NativeText.message(status))
                    .font(.system(size:12.5,weight:.semibold)).lineLimit(1).monospacedDigit()
            }.padding(.leading,density == .icons ? 4:10)
                .padding(.trailing,density == .icons ? 4:11).frame(height:32)
                .background(accent.opacity(style.dark ? 0.11:0.071),in:RoundedRectangle(cornerRadius:9))
                .padding(.trailing,2).help(status).accessibilityLabel(status)
            divider
            ForEach(actions) {action in DockCommand(item:action,density:density)}
            if !actions.isEmpty {divider}
            DockCommand(item:DockAction("取消选择","xmark",run:dismiss),density:density,cancel:true)
        }.padding(.horizontal,7).padding(.vertical,6).fixedSize()
    }
    var body:some View {
        let shape = RoundedRectangle(cornerRadius:14,style:.continuous)
        ViewThatFits(in:.horizontal) {
            row(.full)
            row(.tight)
            row(.icons)
        }
        .foregroundStyle(style.ink)
        .background {
            if style.liquidGlass {
                WorkbenchGlass(radius:22).allowsHitTesting(false)
            } else {
                ZStack {
                    SceneFrost()
                    style.paper.opacity(style.glass ? (style.dark ? 0.48:0.6)*style.strength+0.22:1)
                }.clipShape(shape)
                .overlay(shape.strokeBorder(LinearGradient(colors:[
                    style.ink.opacity(style.dark ? 0.33:0.13),style.ink.opacity(style.dark ? 0.15:0.22)
                ],startPoint:.top,endPoint:.bottom)))
                .allowsHitTesting(false)
            }
        }
        .shadow(color:.black.opacity(style.liquidGlass ? 0:0.19),radius:12,y:7)
        .accessibilityElement(children:.contain)
    }
}


struct SelectionBatch {
    enum Kind:String {
        case update = "更新", lock = "锁定", unlock = "解锁", enable = "启用", disable = "禁用", export = "导出", delete = "删除"
        var symbol:String {
            switch self {
            case .update:return "arrow.up.to.line"
            case .lock:return "lock"
            case .unlock:return "lock.open"
            case .enable:return "checkmark.circle"
            case .disable:return "minus.circle"
            case .export:return "square.and.arrow.up"
            case .delete:return "trash"
            }
        }
    }
    struct Item {
        let kind:Kind
        let enabled:Bool
        var title:String {kind.rawValue}
        var symbol:String {kind.symbol}
    }
    let status:String
    let items:[Item]

    init(files:[ManagedEntry],kind:InstancePane,writable:Bool) {
        status = "已选择 \(files.count) 个"+(kind == .mods ? "文件":"资源")
        var actions:[Item] = []
        func add(_ command:Kind,_ available:Bool = true) {
            actions.append(Item(kind:command,enabled:writable && available))
        }
        if [.mods,.packs,.shaders].contains(kind) {
            let local = files.filter{!$0.file.directory}
            add(.update,local.contains(where:\.updatable))
            if local.contains(where:{!$0.locked}) {add(.lock)}
            if local.contains(where:\.locked) {add(.unlock)}
            if kind == .mods {
                add(.enable,local.contains(where:\.disabled))
                add(.disable,local.contains(where:{!$0.disabled}))
            }
        }
        if kind != .mods {add(.export)}
        add(.delete)
        items = actions
    }
}
