// SPDX-License-Identifier: MPL-2.0
import SwiftUI

enum LiquidGlass {
    static func allowsMaterial(_ settings:Preferences, reducedTransparency:Bool, increasedContrast:Bool) -> Bool {
        settings.material && settings.visualPreset != .performance && !reducedTransparency && !increasedContrast
    }

    static var available:Bool {
        #if compiler(>=6.2)
        if #available(macOS 26.0,*) {return true}
        #endif
        return false
    }
}

extension WorkbenchStyle {
    var liquidEnabled:Bool {glass && liquid && LiquidGlass.available}
}

extension View {
    /// Raised controls use native glass. Content and the page itself keep
    /// their scene-aligned, flat WPF material.
    func liquidPlate(radius:CGFloat = 12,interactive:Bool = false) -> some View {
        modifier(LiquidPlate(radius:radius,interactive:interactive))
    }
}

// Preserve the original tint above the system material. The tint also
// protects text contrast when the window is inactive or rendered offscreen.
private struct LiquidPlate:ViewModifier {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    let radius:CGFloat
    let interactive:Bool
    @ViewBuilder func body(content:Content)->some View {
        #if compiler(>=6.2)
        if #available(macOS 26.0,*),style.liquidEnabled {
            let shape = RoundedRectangle(cornerRadius:radius,style:.continuous)
            let plate = Glass.regular.tint(style.paper.opacity(0.24))
            content
                .background(style.paper.opacity(0.24+style.strength*0.32),in:shape)
                .glassEffect(interactive && enabled && style.motion ? plate.interactive():plate,in:shape)
                .contentShape(shape)
        } else {
            content.frosted(radius:radius)
        }
        #else
        content.frosted(radius:radius)
        #endif
    }
}

struct LiquidRailSelection:View {
    @Environment(\.workbench) private var style
    var body:some View {
        let shape = RoundedRectangle(cornerRadius:9,style:.continuous)
        #if compiler(>=6.2)
        if #available(macOS 26.0,*),style.liquidEnabled {
            let selected = Glass.regular.tint(style.rail.opacity(0.34))
            shape.fill(style.selection)
                .glassEffect(style.motion ? selected.interactive():selected,in:shape)
        } else {shape.fill(style.selection)}
        #else
        shape.fill(style.selection)
        #endif
    }
}

#if WORKBENCH_CHECKS
struct LiquidProbe:PreferenceKey {
    static let defaultValue:Bool? = nil
    static func reduce(value:inout Bool?,nextValue:()->Bool?) {
        value = nextValue() ?? value
    }
}
#endif

struct LiquidChrome:View {
    @Environment(\.workbench) private var style
    var body:some View {
        #if WORKBENCH_CHECKS
        material.preference(key:LiquidProbe.self,value:style.liquidEnabled)
        #else
        material
        #endif
    }
    @ViewBuilder private var material:some View {
        let shape = RoundedRectangle(cornerRadius:12)
        #if compiler(>=6.2)
        if #available(macOS 26.0,*),style.liquidEnabled {
            shape.fill(style.rail.opacity(0.65))
                .glassEffect(.regular.tint(style.rail.opacity(0.28)),in:shape)
                .allowsHitTesting(false)
        } else {fallback(shape)}
        #else
        fallback(shape)
        #endif
    }
    private func fallback(_ shape:RoundedRectangle)->some View {
        ZStack {
            if style.glass {Rectangle().fill(.ultraThinMaterial)}
            style.rail.opacity(style.glass ? 0.72:1)
        }.clipShape(shape).allowsHitTesting(false)
    }
}

// Do not change the filled primary action or add extra button padding.
struct LiquidCommand:ViewModifier {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    let prominent:Bool
    let hover:Bool
    @ViewBuilder func body(content:Content)->some View {
        let shape = RoundedRectangle(cornerRadius:9,style:.continuous)
        #if compiler(>=6.2)
        if #available(macOS 26.0,*),style.liquidEnabled,!prominent {
            let glass = Glass.regular.tint(style.paper.opacity(0.28))
            content.background(style.ink.opacity(hover ? 0.12:0.05),in:shape)
                .glassEffect(enabled && style.motion ? glass.interactive():glass,in:shape)
        } else {fallback(content,shape)}
        #else
        fallback(content,shape)
        #endif
    }
    private func fallback(_ content:Content,_ shape:RoundedRectangle)->some View {
        content.background(prominent ? style.ink.opacity(hover ? 0.86:1):style.ink.opacity(hover ? 0.16:0.09),in:shape)
    }
}
