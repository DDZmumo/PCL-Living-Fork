// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct WorkbenchStyle {
    let dark:Bool
    let glass:Bool
    let motion:Bool
    let strength:Double
    var wantsLiquidGlass = false
    static var supportsLiquidGlass:Bool {
        #if compiler(>=6.2) && canImport(SwiftUI, _version: 7.0)
        if #available(macOS 26.0,*) {return true}
        #endif
        return false
    }
    var liquidGlass:Bool {glass && wantsLiquidGlass && Self.supportsLiquidGlass}
    var ink:Color {dark ? Color(white:0.957) : Color(red:0.125,green:0.169,blue:0.227)}
    // GlassTheme.Main, GlassLauncherView.ApplyPalette and ApplySidebarTint.
    var paper:Color {dark ? Color(white:24.0/255):Color(red:241.0/255,green:243.0/255,blue:246.0/255)}
    var rail:Color {railTint ?? (dark ? Color(white:32.0/255):Color(red:248.0/255,green:249.0/255,blue:251.0/255))}
    var card:Color {dark ? Color(red:38.0/255,green:38.0/255,blue:40.0/255):.white}
    var backdropDensity:Double {
        guard glass else {return 1}
        let level=min(1,max(0,strength)),low=max(0,1-2*level)
        if liquidGlass {return (dark ? 0.04:0.06) + 0.08*level}
        return dark ? 0.83+0.02*level-0.11*low:0.70+0.04*level-0.10*low
    }
    var selectionTone:SelectionTone?
    var railTint:Color?
    var navigationRail = false
    // A fully opaque AppKit material below clear glass hides the window behind it.
    var windowDensity:CGFloat {liquidGlass ? 0.10 + (dark ? 0.33:0.24)*min(1,max(0,strength)):1}
    var glassShade:Color {
        (dark ? Color.black:Color.white).opacity((dark ? 0.16:0.11) + 0.13*min(1,max(0,strength)))
    }
    var glassAccent:Color {selectionTone?.color ?? Color(red:0.20,green:0.51,blue:0.99)}
    var glassLight:Double {(dark ? 0.47:0.36)*min(1,max(0,strength))}
    var selection:Color {
        guard let tone = selectionTone else {return ink.opacity(dark ? 0.15 : 0.085)}
        return tone.color.opacity(dark ? 0.36 : 0.25)
    }
    var border:Color {ink.opacity(dark ? 0.13:0.105)}
    var spring:Animation? {motion ? .spring(response:0.32,dampingFraction:0.91) : nil}
    var fade:Animation? {motion ? .easeInOut(duration:0.20) : nil}
}
private struct StyleKey:EnvironmentKey {
    static let defaultValue = WorkbenchStyle(dark:true,glass:false,motion:false,strength:1)
}
extension EnvironmentValues {
    var workbench:WorkbenchStyle {
        get {self[StyleKey.self]}
        set {self[StyleKey.self] = newValue}
    }
}

@MainActor enum Artwork {
    private static var images:[String:NSImage] = [:]
    static func releaseCachedImages() {images.removeAll(keepingCapacity:false)}
    static func image(_ name:String) -> NSImage {
        if let saved = images[name] {return saved}
        let url = Package.resources.appendingPathComponent(name+".png")
        let image = NSImage(contentsOf:url) ?? NSImage(size:.init(width:24,height:24))
        images[name] = image
        return image
    }
    static let face:NSImage = {
        let source = image("Steve")
        guard let full = source.cgImage(forProposedRect:nil,context:nil,hints:nil),
              let head = full.cropping(to:CGRect(x:8,y:8,width:8,height:8)) else {return source}
        // Give AppKit a pixel-aligned representation at both display scales.
        guard let pixels = CGContext(data:nil,width:128,height:128,bitsPerComponent:8,bytesPerRow:0,
                                     space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue)
            else {return NSImage(cgImage:head,size:NSSize(width:8,height:8))}
        pixels.interpolationQuality = .none
        pixels.draw(head,in:CGRect(x:0,y:0,width:128,height:128))
        return NSImage(cgImage:pixels.makeImage() ?? head,size:NSSize(width:128,height:128))
    }()
    static let logo:NSImage = {
        let template = image("PCLLF").copy() as! NSImage
        template.isTemplate = true
        return template
    }()
}

struct BlockIcon:View {
    let asset:String
    let size:CGFloat
    var body:some View {
        Image(nsImage:Artwork.image(asset)).resizable().interpolation(.none).scaledToFit()
            .frame(width:size,height:size).accessibilityHidden(true)
    }
}
struct Head:View {
    let size:CGFloat
    var square = false
    var body:some View {
        Image(nsImage:Artwork.face).resizable().interpolation(.none)
            .frame(width:size,height:size).clipShape(RoundedRectangle(cornerRadius:square ? 0:size/7,style:.continuous))
            .accessibilityHidden(true)
    }
}

struct Vibrancy:NSViewRepresentable {
    final class Layer:NSVisualEffectView {
        override func hitTest(_ point:NSPoint) -> NSView? {nil}
        override var mouseDownCanMoveWindow:Bool {false}
    }
    let material:NSVisualEffectView.Material
    let dark:Bool
    var density:CGFloat = 1
    func makeNSView(context:Context) -> Layer {
        let effect = Layer()
        effect.blendingMode = .behindWindow
        effect.state = .active
        effect.setAccessibilityElement(false)
        return effect
    }
    func updateNSView(_ view:Layer,context:Context) {
        view.material = material
        view.alphaValue = density
        let name:NSAppearance.Name = dark ? .darkAqua : .aqua
        if view.appearance?.name != name {view.appearance = NSAppearance(named:name)}
    }
}

// Only the backdrop changes with the material. Keep the controls in their
// original hierarchy for AppKit hit testing and SwiftUI focus retention.
struct WorkbenchGlass:View {
    @Environment(\.workbench) private var style
    let radius:CGFloat
    var tint:Color?
    var interactive = false
    var body:some View {
        #if compiler(>=6.2) && canImport(SwiftUI, _version: 7.0)
        if #available(macOS 26.0,*) {
            let shape = RoundedRectangle(cornerRadius:radius,style:.continuous)
            // Apply color to the shape separately. Glass.tint can erase
            // surrounding layers when AppKit caches a clipped SwiftUI view.
            shape.fill(tint ?? .clear)
                .glassEffect(.clear.interactive(interactive),in:shape)
                .overlay {
                    shape.fill(LinearGradient(stops:[.init(color:.white.opacity(0.12),location:0),
                        .init(color:.clear,location:0.24),.init(color:.clear,location:0.8),
                        .init(color:.white.opacity(0.06),location:1)],startPoint:.top,endPoint:.bottom))
                    shape.strokeBorder(LinearGradient(colors:[.white.opacity(0.81),.white.opacity(0.16),
                        .white.opacity(0.06),.white.opacity(0.55)],
                        startPoint:.topLeading,endPoint:.bottomTrailing),lineWidth:1)
                }
        }
        #else
        EmptyView()
        #endif
    }
}

private struct Frosted:ViewModifier {
    @Environment(\.wallpaperScene) private var scene
    @Environment(\.workbench) private var style
    let rail:Bool
    let navigation:Bool
    let radius:CGFloat
    let panel:Bool
    func body(content:Content) -> some View {
        let liquid = (rail || navigation) && style.liquidGlass
        let corners = liquid ? max(radius,22):radius
        let shape = RoundedRectangle(cornerRadius:corners,style:.continuous)
        content.background {
            ZStack {
                if rail && style.glass {Vibrancy(material:.sidebar,dark:style.dark,density:style.windowDensity)}
                if liquid {
                    if rail && style.navigationRail {
                        if let scene,scene.spansRail {WallpaperRegion(scene:scene,frosted:false)}
                        else if style.railTint == nil {
                            LinearGradient(colors:[style.glassAccent.opacity(0.58),.clear,
                                Color(red:0.08,green:0.74,blue:0.77).opacity(0.26)],
                                startPoint:.topTrailing,endPoint:.bottomLeading)
                                .opacity(style.glassLight)
                        }
                    }
                    if rail,let color=style.railTint {color.opacity(scene?.spansRail == true ? 0.12:0.35)}
                    WorkbenchGlass(radius:corners,tint:style.glassShade)
                } else if rail {
                    style.rail.opacity(!style.glass ? 1:style.railTint == nil ? 0.48:0.94)
                } else if style.liquidGlass && panel {
                    // Let reading surfaces pick up the same backdrop without
                    // adding a new dynamic glass effect for every list row.
                    if scene != nil {SceneFrost()}
                    style.paper.opacity((style.dark ? 0.19:0.18) + 0.27*style.strength)
                } else if scene == nil {
                    // The window already supplies the desktop material.
                    style.card.opacity(style.glass ? 224.0/255*style.strength:1)
                } else {
                    if style.glass {SceneFrost()}
                    (style.dark ? Color(white:32.0/255):.white).opacity(style.glass ? 0.13+style.strength*0.48:1)
                    if let tint=style.railTint {tint.opacity(0.34)}
                }
            }.allowsHitTesting(false)
        }.clipShape(shape)
        .overlay {
            if !liquid {
                shape.strokeBorder(panel && style.liquidGlass ? .white.opacity(0.24):style.border,lineWidth:1)
                    .allowsHitTesting(false)
            }
        }
    }
}
extension View {
    func frosted(rail:Bool = false,navigation:Bool = false,radius:CGFloat = 12,panel:Bool = false) -> some View {
        modifier(Frosted(rail:rail,navigation:navigation,radius:radius,panel:panel))
    }
}

struct Feedback:ButtonStyle {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    func makeBody(configuration:Configuration) -> some View {
        configuration.label
            .opacity(enabled ? 1:0.44)
            .scaleEffect(configuration.isPressed && style.motion ? 0.965:1)
            .animation(style.motion ? .spring(response:0.16,dampingFraction:1):nil,value:configuration.isPressed)
            .contentShape(Rectangle())
    }
}

struct IconAction:View {
    @Environment(\.workbench) private var style
    @State private var hover = false
    let symbol:String
    let help:String
    var active = false
    var size:CGFloat = 34
    let action:()->Void
    var body:some View {
        Button(action:action) {
            LauncherGlyph(symbol:symbol,size:18)
                .frame(width:size,height:size)
                .background((hover || active) ? style.selection:.clear,in:RoundedRectangle(cornerRadius:9,style:.continuous))
        }.buttonStyle(Feedback()).help(NativeText.message(help)).accessibilityLabel(NativeText.message(help))
            .onHover {hover = $0}.animation(style.fade,value:hover)
    }
}

enum CommandTone {case standard, caution, danger}
struct Action:View {
    @Environment(\.workbench) private var style
    @State private var hover = false
    let title:String
    var symbol:String? = nil
    var prominent = false
    var tone:CommandTone = .standard
    let run:()->Void
    private var ink:Color {
        switch tone {
        case .standard:return style.ink
        case .danger:return style.dark ? Color(red:1,green:0.60,blue:0.65):Color(red:0.65,green:0.09,blue:0.15)
        case .caution:return style.dark ? Color(red:1,green:0.80,blue:0.46):Color(red:0.52,green:0.30,blue:0.01)
        }
    }
    var body:some View {
        Button(action:run) {
            HStack(spacing:7) {
                if let symbol { Image(systemName:symbol) }
                Text(NativeText.message(title)).lineLimit(1).minimumScaleFactor(0.83)
            }.font(.system(size:13.5,weight:.medium))
                .padding(.horizontal,14).frame(height:34)
                .foregroundStyle(prominent ? style.paper:ink)
                .background(prominent ? ink.opacity(hover ? 0.86:1):ink.opacity(hover ? 0.16:0.09),
                            in:RoundedRectangle(cornerRadius:8,style:.continuous))
        }.buttonStyle(Feedback()).onHover {hover = $0}.animation(style.fade,value:hover)
    }
}

struct Surface<Content:View>:View {
    let title:String
    @ViewBuilder let content:Content
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            if !title.isEmpty {Text(NativeText.message(title)).font(.system(size:15,weight:.semibold)).padding(.horizontal,10).padding(.vertical,3)
                .background {CaptionFrost()}}
            VStack(alignment:.leading,spacing:14) {content}
                .frame(maxWidth:.infinity,alignment:.leading).padding(16).frosted(panel:true)
        }
    }
}

private struct DockClearance:PreferenceKey {
    static var defaultValue:CGFloat {0}
    static func reduce(value:inout CGFloat,nextValue:()->CGFloat) {value=max(value,nextValue())}
}

struct StackPage<Content:View>: View {
    @Environment(\.workbench) private var style
    @State private var dockSpace:CGFloat=0
    @ViewBuilder let content:Content
    var body:some View {
        WorkbenchScroll {
            VStack(alignment:.leading,spacing:22) {content}
                .frame(maxWidth:.infinity,alignment:.leading)
                .frame(maxWidth:800,alignment:.leading)
                .padding(.leading,24).padding(.trailing,32).padding(.bottom,26).padding(.top,8)
                .frame(maxWidth:.infinity,alignment:.topLeading)
        }
        .padding(.bottom,dockSpace)
        .overlayPreferenceValue(ResourceDock.self) {dock in
            if let dock {
                dock.background(GeometryReader {bounds in
                        // Measure the unscaled dock and leave the same resting
                        // gap as GlassSelectionDock.ScrollClearance (18+6).
                        Color.clear.preference(key:DockClearance.self,value:bounds.size.height+24)
                    })
                    .padding(.horizontal,6).padding(.bottom,18)
                    .frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.bottom)
                    .transition(style.motion ? SelectionDock.transition:.identity)
            }
        }.onPreferenceChange(DockClearance.self){dockSpace=$0}
    }
}

// Same short pill and solid thumb as the WPF settings rows. SwiftUI Toggle
// keeps the binding, keyboard activation and accessibility semantics.
struct GlassSwitch:ToggleStyle {
    func makeBody(configuration:Configuration) -> some View {
        Track(isOn:configuration.$isOn)
            .accessibilityRepresentation {Toggle(isOn:configuration.$isOn) {configuration.label}.toggleStyle(.switch)}
    }

    private struct Track:View {
        @Environment(\.workbench) private var style
        @Environment(\.isEnabled) private var enabled
        @Environment(\.accessibilityReduceMotion) private var reduced
        @Environment(\.layoutDirection) private var direction
        @GestureState private var press:DragGesture.Value?
        @State private var hover = false
        @FocusState private var focused:Bool
        @Binding var isOn:Bool

        private var motion:Bool {style.motion && !reduced && enabled}
        private func distance(_ gesture:DragGesture.Value) -> CGFloat {
            gesture.translation.width * (direction == .rightToLeft ? -1 : 1)
        }
        private func commit(_ value:Bool) {
            if enabled && isOn != value {isOn = value}
        }

        var body:some View {
            let down = enabled && press != nil
            let amount = GlassSwitch.progress(isOn,travel:down ? press.map(distance) ?? 0 : 0)
            let highlighted = enabled && hover
            // The button retains keyboard activation. Its overlay owns the complete
            // pointer sequence so dragging cannot also fire a second button click.
            Button {commit(!isOn)} label:{
                Capsule()
                    .fill(highlighted ? style.selection:style.paper.opacity(0.5))
                    .overlay(Capsule().fill(style.ink).opacity(amount))
                    .overlay(Capsule().strokeBorder(highlighted ? style.ink.opacity(0.44):style.border))
                    .overlay {
                        Circle().fill(amount >= 0.5 ? style.paper:style.ink)
                            .frame(width:16,height:16)
                            .scaleEffect(down && motion ? 0.98:1)
                            .animation(motion ? .spring(response:0.16,dampingFraction:1):nil,value:down)
                            .offset(x:(amount-0.5)*(direction == .rightToLeft ? -20:20))
                    }
                    .frame(width:44,height:24)
                    .animation(motion && !down ? .spring(response:0.22,dampingFraction:1):nil,value:amount)
                    .animation(motion ? style.fade:nil,value:highlighted)
            }.buttonStyle(.plain).focused($focused)
                .overlay {
                    Color.clear.contentShape(Rectangle()).gesture(DragGesture(minimumDistance:0)
                        .updating($press) {event,state,_ in if enabled {state = event}}
                        .onChanged {_ in if enabled {focused = true}}
                        .onEnded {event in
                            guard enabled else {return}
                            commit(GlassSwitch.target(isOn,travel:distance(event),vertical:event.translation.height))
                        })
                }
                .onHover {hover = enabled && $0}
                .onMoveCommand {move in
                    switch move {
                    case .left:commit(direction == .rightToLeft)
                    case .right:commit(direction == .leftToRight)
                    case .up:commit(true)
                    case .down:commit(false)
                    default:break
                    }
                }
                .opacity(enabled ? 1:0.42)
        }
    }

    static func progress(_ isOn:Bool, travel:CGFloat) -> CGFloat {
        min(1,max(0,(isOn ? 1:0) + travel/20))
    }
    static func target(_ isOn:Bool, travel:CGFloat, vertical:CGFloat) -> Bool {
        if abs(travel) < 3 {return abs(vertical) < 3 ? !isOn:isOn}
        return progress(isOn,travel:travel) >= 0.5
    }
}

struct GlassChoice<Value:Hashable>:View {
    @Environment(\.workbench) private var style
    let title:String
    @Binding var selection:Value
    let values:[Value]
    var verbatimValues = false
    private func label(_ value:Value)->String {
        let text = name(value)
        return verbatimValues ? text:NativeText.localized(text)
    }
    let name:(Value)->String
    @State private var presented = false
    var body:some View {
        Button {presented = true} label:{
            HStack {
                Text(label(selection)).lineLimit(1).minimumScaleFactor(0.8).help(label(selection))
                Spacer()
                Image(systemName:"chevron.down").font(.system(size:11,weight:.medium))
            }.padding(.horizontal,12).frame(width:220,height:34)
                .background(style.paper.opacity(0.50),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
        }.buttonStyle(Feedback()).accessibilityLabel(NativeText.localized(title)).accessibilityValue(label(selection))
            .popover(isPresented:$presented,arrowEdge:.bottom) {
                VStack(spacing:3) {
                    ForEach(values,id:\.self) {value in
                        Button {
                            selection = value
                            presented = false
                        } label:{
                            HStack {
                                Text(label(value)).lineLimit(2).minimumScaleFactor(0.85)
                                Spacer()
                                if value == selection { Image(systemName:"checkmark") }
                            }.padding(.horizontal,10).frame(height:32)
                                .background(value == selection ? style.selection:Color.clear,
                                            in:RoundedRectangle(cornerRadius:7))
                                .contentShape(Rectangle())
                        }.buttonStyle(Feedback())
                    }
                }.frame(width:NativeText.active == "en" ? 282:200).padding(7)
            }
    }
}

struct Setting<Control:View>:View {
    var title:String
    var note:String = ""
    var verbatimTitle = false
    @ViewBuilder var control:Control
    var body:some View {
        HStack(spacing:14) {
            VStack(alignment:.leading,spacing:4) {
                Text(verbatimTitle ? title:NativeText.localized(title)).font(.system(size:14))
                if !note.isEmpty {Text(NativeText.message(note)).font(.system(size:12)).opacity(0.75).fixedSize(horizontal:false,vertical:true)}
            }
            Spacer(minLength:2)
            control
        }.frame(minHeight:42)
    }
}

struct EmptyViewHint:View {
    let symbol:String
    let title:String
    let note:String
    var body:some View {
        VStack(spacing:10) {
            Image(systemName:symbol).font(.system(size:32,weight:.light)).padding(.bottom,4)
            Text(NativeText.message(title)).font(.system(size:17,weight:.semibold))
            Text(NativeText.message(note)).multilineTextAlignment(.center).opacity(0.8).fixedSize(horizontal:false,vertical:true)
        }.frame(maxWidth:.infinity).padding(22).frosted()
    }
}

struct HoverRow<Content:View>:View {
    @Environment(\.workbench) var style
    @State private var hover = false
    var selected = false
    @ViewBuilder let content:Content
    var body:some View {
        HStack(spacing:12) {content}.padding(.horizontal,12).frame(minHeight:60)
            .background(style.ink.opacity(selected ? 0.14:hover ? 0.08:0),in:RoundedRectangle(cornerRadius:10))
            .onHover {hover = $0}.animation(style.fade,value:hover)
    }
}

struct DisclosureCard<Content:View>:View {
    @Environment(\.workbench) private var style
    @State private var open = false
    let title:String
    @ViewBuilder let content:Content
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            Button {withAnimation(style.spring) {open.toggle()}} label:{
                HStack {
                    Text(NativeText.message(title)).fontWeight(.medium)
                    Spacer()
                    Image(systemName:"chevron.down").rotationEffect(.degrees(open ? 180:0))
                }.padding(16).contentShape(Rectangle())
            }.buttonStyle(Feedback()).accessibilityValue(NativeText.localized(open ? "已展开":"已折叠"))
            if open {
                VStack(alignment:.leading,spacing:10) {content}
                    .padding(.horizontal,16).padding(.bottom,16)
                    .transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
            }
        }.frosted()
    }
}
