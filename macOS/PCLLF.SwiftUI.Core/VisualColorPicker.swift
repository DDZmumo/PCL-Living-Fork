// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

// Keep HSV between gestures so editing an achromatic color retains its hue.
struct SelectionTone:Codable,Equatable {
    var hue = 210.0
    var saturation = 0.72
    var brightness = 0.95

    var normalized:Self {
        Self(hue:min(360,max(0,hue)),saturation:min(1,max(0,saturation)),brightness:min(1,max(0,brightness)))
    }
    var color:Color {
        let value = normalized
        return Color(hue:value.hue/360,saturation:value.saturation,brightness:value.brightness)
    }
    var hex:String {
        let c = NSColor(color).usingColorSpace(.sRGB)!
        return String(format:"#%02X%02X%02X",Int((c.redComponent*255).rounded()),
                      Int((c.greenComponent*255).rounded()),Int((c.blueComponent*255).rounded()))
    }
    func applying(_ string:String)->Self? {
        var text = string.trimmingCharacters(in:.whitespacesAndNewlines)
        if text.first == "#" {text.removeFirst()}
        guard text.count==6,text.utf8.allSatisfy({$0 < 128}),text.allSatisfy(\.isHexDigit),
              let n = Int(text,radix:16) else {return nil}
        let c = NSColor(srgbRed:Double(n>>16)/255,green:Double(n>>8 & 255)/255,blue:Double(n & 255)/255,alpha:1)
        return Self(hue:c.saturationComponent == 0 ? hue:c.hueComponent*360,
                    saturation:c.saturationComponent,brightness:c.brightnessComponent)
    }
    func moved(_ direction:MoveCommandDirection,onHue:Bool,large:Bool)->Self {
        var next = self
        let sign = direction == .left || direction == .down ? -1.0:1.0
        let step = sign * (large ? 0.08:0.02)
        if onHue {next.hue = hue.rounded() + sign * (large ? 15:1)}
        else if direction == .left || direction == .right {next.saturation += step}
        else {next.brightness += step}
        return next.normalized
    }
    func picking(_ point:CGPoint,in size:CGSize,onHue:Bool)->Self {
        guard size.width>0,size.height>0 else {return self}
        var next = self
        if onHue {next.hue = (point.x / size.width * 360).rounded()}
        else {
            next.saturation = point.x / size.width
            next.brightness = 1 - point.y / size.height
        }
        return next.normalized
    }
}

private struct TonePreviewKey:EnvironmentKey {
    static let defaultValue:Binding<SelectionTone?> = .constant(nil)
}
extension EnvironmentValues {
    var tonePreview:Binding<SelectionTone?> {
        get {self[TonePreviewKey.self]}
        set {self[TonePreviewKey.self] = newValue}
    }
}

struct VisualColorPicker:View {
    @Environment(\.workbench) private var style
    @Environment(\.tonePreview) private var preview
    @Environment(\.isEnabled) private var enabled
    @Binding var selection:SelectionTone?
    @FocusState private var focus:Field?
    @GestureState private var dragging:Field?
    private enum Field {case plane,hue,hex}
    @State private var expanded = false
    @State private var text = ""
    @State private var invalid = false
    private var value:SelectionTone {(preview.wrappedValue ?? selection ?? SelectionTone()).normalized}

    var body:some View {
        SettingsRow(title:"导航与控件",note:enabled ? "自定义选中项的背景颜色。":"增强对比度下使用默认颜色。") {
            Button {withAnimation(style.spring){expanded.toggle()}} label:{
                HStack {
                    Circle().fill(style.selection).overlay(Circle().stroke(style.border)).frame(width:20,height:20)
                    Text(selection == nil && preview.wrappedValue == nil ? "跟随主题":value.hex).monospacedDigit()
                    Image(systemName:expanded ? "chevron.up":"chevron.down")
                }.padding(.horizontal,12).frame(height:32).background(style.selection,in:RoundedRectangle(cornerRadius:9))
            }.buttonStyle(Feedback()).accessibilityLabel("选中颜色").accessibilityValue(selection?.hex ?? NativeText.localized("跟随主题"))
            Action(title:"重置"){
                preview.wrappedValue = nil
                selection = nil
                text = SelectionTone().hex
                invalid = false
                focus = nil
            }.disabled(selection == nil && !invalid)
        }
        if expanded {
            VStack(spacing:10) {
                surface(.plane).frame(height:156)
                surface(.hue).frame(height:28)
                HStack {
                    Circle().fill(value.color).frame(width:22,height:22).overlay(Circle().stroke(style.border))
                    Text("色相 \(Int(value.hue.rounded()))°").monospacedDigit()
                    Spacer()
                    TextField("色值",text:$text).textFieldStyle(.roundedBorder).frame(width:98)
                        .focused($focus,equals:.hex).onSubmit(applyHex)
                        .onExitCommand {text=value.hex;invalid=false;focus=nil}
                    Action(title:"应用",run:applyHex)
                }
                Text(invalid ? "请输入六位十六进制色值，例如 #3377FF。":"方向键微调，按住 Shift 加大步幅。")
                    .font(.caption).foregroundStyle(invalid ? .orange:style.ink.opacity(0.78))
                    .frame(maxWidth:.infinity,alignment:.leading)
            }.padding(.horizontal,10).padding(.vertical,12)
                .onAppear {text=value.hex;invalid=false}
                .onDisappear {preview.wrappedValue=nil}
                .onChange(of:dragging) {state in if state == nil {preview.wrappedValue=nil}}
        }
    }

    private func commit(_ tone:SelectionTone) {
        guard enabled else {return}
        selection=tone
        preview.wrappedValue=nil
        invalid=false
        text=tone.hex
    }
    private func applyHex() {
        guard let next=value.applying(text) else {invalid=true;return}
        commit(next)
    }
    private func surface(_ field:Field)->some View {
        let hue = field == .hue
        return GeometryReader {geo in
            ZStack {
                if hue {
                    let colors=(0...6).map {Color(hue:Double($0)/6,saturation:1,brightness:1)}
                    LinearGradient(colors:colors,startPoint:.leading,endPoint:.trailing).frame(height:8).clipShape(Capsule())
                } else {
                    Color(hue:value.hue/360,saturation:1,brightness:1)
                        .overlay(LinearGradient(colors:[.white,.white.opacity(0)],startPoint:.leading,endPoint:.trailing))
                        .overlay(LinearGradient(colors:[.black.opacity(0),.black],startPoint:.top,endPoint:.bottom))
                        .clipShape(RoundedRectangle(cornerRadius:12))
                }
                Circle().fill(hue ? Color(hue:value.hue/360,saturation:1,brightness:1):value.color)
                    .overlay(Circle().strokeBorder(.white,lineWidth:3))
                    .frame(width:hue ? 20:22,height:hue ? 20:22).shadow(color:.black.opacity(0.35),radius:3,y:1)
                    .scaleEffect(dragging == field ? (hue ? 0.83:1.18):1)
                    .animation(style.motion ? .easeOut(duration:0.14):nil,value:dragging)
                    .position(x:geo.size.width*(hue ? value.hue/360:value.saturation),
                              y:geo.size.height*(hue ? 0.5:1-value.brightness))
            }.frame(width:geo.size.width,height:geo.size.height)
                .contentShape(Rectangle())
                .gesture(DragGesture(minimumDistance:0)
                    .updating($dragging){_,state,_ in state=field}
                    .onChanged {event in
                        guard enabled else {return}
                        focus=field
                        let next=value.picking(event.location,in:geo.size,onHue:hue)
                        preview.wrappedValue=next
                        text=next.hex
                        invalid=false
                    }.onEnded {event in commit(value.picking(event.location,in:geo.size,onHue:hue))})
                .focusable(enabled).focused($focus,equals:field)
                .onMoveCommand {direction in
                    commit(value.moved(direction,onHue:hue,large:NSEvent.modifierFlags.contains(.shift)))
                }
                .accessibilityElement(children:.ignore)
                .accessibilityLabel(hue ? "色相":"饱和度和明度")
                .accessibilityValue(hue ? "\(Int(value.hue.rounded()))°":"\(Int(value.saturation*100))%，\(Int(value.brightness*100))%")
                .accessibilityAdjustableAction {direction in
                    commit(value.moved(direction == .increment ? .right:.left,onHue:hue,large:false))
                }
        }
    }
}
