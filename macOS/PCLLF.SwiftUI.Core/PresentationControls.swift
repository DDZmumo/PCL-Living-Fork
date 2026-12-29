// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct RadioChoice<Value:Hashable,Label:View>:View {
    @Environment(\.workbench) private var style
    @Binding var selection:Value
    let value:Value
    @ViewBuilder let label:Label
    var body:some View {
        let selected = value == selection
        Button {selection = value} label:{
            HStack(spacing:10) {
                label
                Circle().strokeBorder(style.ink.opacity(selected ? 1:0.55),lineWidth:1.5)
                    .overlay(Circle().fill(style.ink).scaleEffect(selected ? 0.53:0))
                    .frame(width:19,height:19)
                    .animation(style.spring,value:selected)
            }.frame(minHeight:54).padding(15).frosted(radius:14)
                .overlay(RoundedRectangle(cornerRadius:14).strokeBorder(selected ? style.ink:.clear,lineWidth:1.4))
                .contentShape(Rectangle())
        }.buttonStyle(Feedback()).accessibilityAddTraits(selected ? .isSelected:[])
    }
}

/// Keep SwiftUI's native binding and accessibility semantics. The check mark,
/// focus ring and pressed feedback use the same palette as the rest of the page.
struct WorkbenchCheckBox:ToggleStyle {
    @Environment(\.workbench) private var style
    @Environment(\.colorSchemeContrast) private var contrast
    @State private var hover = false
    func makeBody(configuration:Configuration)->some View {
        let box = RoundedRectangle(cornerRadius:4,style:.continuous)
        Button {configuration.isOn.toggle()} label:{
            HStack(spacing:8) {
                box.fill(configuration.isOn ? style.ink:style.paper.opacity(hover ? 0.95:0.52))
                    .frame(width:17,height:17)
                    .overlay(box.strokeBorder(style.ink.opacity(contrast == .increased ? 1:hover ? 0.76:0.38)))
                    .overlay {
                        if configuration.isOn {
                            Image(systemName:"checkmark").font(.system(size:11,weight:.bold))
                                .foregroundStyle(style.paper).transition(style.motion ? .scale.combined(with:.opacity):.identity)
                        }
                    }
                configuration.label
            }.contentShape(Rectangle()).frame(minHeight:22,alignment:.leading)
        }.buttonStyle(Feedback()).onHover {hover = $0}
            .animation(style.fade,value:hover).animation(style.spring,value:configuration.isOn)
            .accessibilityRepresentation {Toggle(isOn:configuration.$isOn){configuration.label}.toggleStyle(.checkbox)}
    }
}

struct WorkbenchSegments<Value:Hashable>:View {
    @Environment(\.workbench) private var style
    @Namespace private var slide
    let title:String
    @Binding var selection:Value
    let entries:[(Value,String)]
    var body:some View {
        HStack(spacing:2) {
            ForEach(entries.indices,id:\.self) {index in
                let item = entries[index]
                Button {selection = item.0} label:{
                    Text(verbatim:NativeText.message(item.1)).font(.system(size:13,weight:.medium))
                        .lineLimit(1).minimumScaleFactor(0.8).padding(.horizontal,7).frame(maxWidth:.infinity,minHeight:28)
                        .contentShape(Rectangle())
                        .background {
                            if selection == item.0 {
                                RoundedRectangle(cornerRadius:7,style:.continuous).fill(style.selection)
                                    .matchedGeometryEffect(id:"selection",in:slide)
                            }
                        }
                }.buttonStyle(Feedback()).accessibilityAddTraits(selection == item.0 ? .isSelected:[])
            }
        }.padding(3).background(style.ink.opacity(0.065),in:RoundedRectangle(cornerRadius:10))
            .animation(style.spring,value:selection).accessibilityElement(children:.contain)
            .accessibilityLabel(NativeText.localized(title))
            .onMoveCommand {direction in
                guard let index = entries.firstIndex(where:{$0.0 == selection}) else {return}
                if direction == .left && index>0 {selection = entries[index-1].0}
                if direction == .right && index+1<entries.count {selection = entries[index+1].0}
            }
    }
}

struct WorkbenchField:ViewModifier {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    @FocusState private var focused:Bool
    @State private var hover = false
    func body(content:Content)->some View {
        let shape = RoundedRectangle(cornerRadius:8,style:.continuous)
        content.textFieldStyle(.plain).focused($focused)
            .padding(.horizontal,12).frame(minHeight:34)
            .background(style.paper.opacity(focused ? 0.80:hover ? 0.65:0.46),in:shape)
            .overlay(shape.strokeBorder(style.ink.opacity(focused ? 0.78:hover ? 0.37:0.16),
                                        lineWidth:focused ? 1.5:1).allowsHitTesting(false))
            .onHover {hover = enabled && $0}.opacity(enabled ? 1:0.47)
            .animation(style.fade,value:focused).animation(style.fade,value:hover)
    }
}

struct ScrollFade:Equatable {
    let top,bottom:Double
    init(offset:CGFloat,remaining:CGFloat) {
        top = WorkbenchMotion.smooth(offset/80)
        bottom = WorkbenchMotion.smooth(remaining/80)
    }
    func mask(height:CGFloat)->Gradient {
        let h = max(1,height)
        func edge(_ intensity:Double,_ length:CGFloat,_ inverted:Bool)->[Gradient.Stop] {
            (0...8).map {i in
                let t = Double(i)/8
                let amount = 1-intensity*(1-t*t*(3-2*t))
                let at = min(length,h/3)*t/h
                return .init(color:.white.opacity(amount),location:inverted ? 1-at:at)
            }
        }
        return Gradient(stops:edge(top,56,false)+edge(bottom,48,true).reversed())
    }
}

/// macOS handles momentum, scrollbars, keyboard and trackpad scrolling.
/// Only the edge opacity changes, following the original 80 pt smooth ramp.
struct WorkbenchScroll<Content:View>:View {
    @Environment(\.workbench) private var style
    @Environment(\.colorSchemeContrast) private var contrast
    @Namespace private var viewport
    @State private var fade = ScrollFade(offset:0,remaining:0)
    @ViewBuilder let content:Content
    var body:some View {
        GeometryReader {area in
            ScrollView {
                content.background(GeometryReader {proxy in
                    let rect = proxy.frame(in:.named(viewport))
                    let edges = ScrollFade(offset:-rect.minY,remaining:rect.maxY-area.size.height)
                    Color.clear.onAppear {fade = edges}.onChange(of:edges){fade = $0}
                })
            }.coordinateSpace(name:viewport)
                .mask {
                    if style.glass && contrast != .increased && (fade.top>0.005 || fade.bottom>0.005) {
                        LinearGradient(gradient:fade.mask(height:area.size.height),startPoint:.top,endPoint:.bottom)
                    } else {Color.white}
                }
        }
    }
}
