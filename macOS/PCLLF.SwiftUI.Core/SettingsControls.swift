// SPDX-License-Identifier: MPL-2.0
import SwiftUI

// Dimensions follow GlassSettingRows and GlassPresentationResources.xaml.
struct SettingsGroup<Content: View>: View {
    let title: String
    @ViewBuilder let content: Content
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(NativeText.message(title)).font(.system(size:15,weight:.semibold))
                .padding(.horizontal,10).padding(.top,3).padding(.bottom,4)
                .background {CaptionFrost()}
                .accessibilityAddTraits(.isHeader)
            VStack(alignment:.leading,spacing:0) {content}
                .frame(maxWidth:.infinity,alignment:.leading)
                .padding(.horizontal,16).padding(.vertical,2).frosted(panel:true)
        }
    }
}

struct SettingsRow<Control: View>: View {
    let title:String
    var note = ""
    var verbatimTitle = false
    var verbatimNote = false
    @ViewBuilder var control:Control
    var body:some View {
        HStack(spacing:20) {
            VStack(alignment:.leading,spacing:3) {
                Text(verbatimTitle ? title:NativeText.message(title)).font(.system(size:14))
                if !note.isEmpty {Text(verbatimNote ? note:NativeText.message(note)).font(.system(size:12)).opacity(0.85)}
            }.fixedSize(horizontal:false,vertical:true)
                .frame(maxWidth:.infinity,alignment:.leading)
            control
        }.frame(minHeight:58).padding(.vertical,11)
    }
}

struct SettingsEntryList: View {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    @State private var presented = false
    let title:String
    @Binding var selection:String
    let entries:[String]
    let label:(String) -> String
    var body:some View {
        Button {presented.toggle()} label:{
            HStack {
                Text(label(selection)).lineLimit(1).truncationMode(.middle)
                Spacer(minLength:6)
                Image(systemName:"chevron.down").font(.system(size:11,weight:.medium))
                    .rotationEffect(.degrees(presented ? 180:0))
            }.padding(.horizontal,12).frame(width:220,height:34)
                .background(style.paper.opacity(0.50),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
        }.buttonStyle(Feedback()).accessibilityLabel(NativeText.localized(title)).accessibilityValue(label(selection))
            .animation(style.fade,value:presented)
            .popover(isPresented:$presented,arrowEdge:.bottom) {
                ScrollView {
                    LazyVStack(spacing:2) {
                        ForEach(entries,id:\.self) {entry in
                            Button {selection = entry; presented = false} label:{
                                HStack {
                                    Text(label(entry)).lineLimit(1).truncationMode(.middle)
                                    Spacer(minLength:6)
                                    if entry == selection {Image(systemName:"checkmark")}
                                }.padding(.horizontal,10).frame(height:32)
                                    .background(entry == selection ? style.selection:.clear,in:RoundedRectangle(cornerRadius:7))
                            }.buttonStyle(Feedback()).help(entry.isEmpty ? label(entry):entry).disabled(!enabled)
                        }
                    }
                }.frame(width:314,height:min(306,CGFloat(entries.count*34))).padding(7)
            }
    }
}

struct SettingsInstancePicker:View {
    let title:String
    @Binding var selection:String
    let instances:[Instance]
    var body:some View {
        SettingsEntryList(title:title,selection:$selection,entries:instances.map(\.id)) {id in
            instances.first(where:{$0.id == id})?.title ?? NativeText.localized(title)
        }
    }
}

struct SettingsSlider:View {
    @Environment(\.workbench) private var style
    @Environment(\.isEnabled) private var enabled
    @Environment(\.accessibilityReduceMotion) private var reduced
    @Environment(\.layoutDirection) private var direction
    @State private var hover = false
    @GestureState private var grab:CGFloat?
    @FocusState private var focused:Bool
    let title:String
    @Binding var value:Double
    var range:ClosedRange<Double> = 0...1
    var step:Double = 0.001
    var display:String
    var labelWidth:CGFloat = 52

    struct Scale {
        let range:ClosedRange<Double>
        let step:Double
        var span:Double {range.upperBound-range.lowerBound}
        var valid:Bool {span.isFinite && span > 0 && step.isFinite && step > 0}
        var increment:Double {max(step, span/100)}
        func fraction(_ value:Double)->Double {
            guard valid && value.isFinite else {return 0}
            return min(1,max(0,(value-range.lowerBound)/span))
        }
        func snap(_ proposed:Double)->Double {
            guard valid && proposed.isFinite && proposed > range.lowerBound else {return range.lowerBound}
            if proposed >= range.upperBound {return range.upperBound}
            let snapped = range.lowerBound + ((proposed-range.lowerBound)/step).rounded()*step
            return min(range.upperBound,max(range.lowerBound,snapped))
        }
        // Pressing the track moves immediately. Grabbing the thumb off-centre
        // keeps the same contact point throughout the drag.
        func offset(start:CGFloat,thumb:CGFloat)->CGFloat {
            abs(start-thumb) <= 10 ? start-thumb:0
        }
    }
    private var scale:Scale {Scale(range:range,step:step)}
    private var active:Bool {enabled && scale.valid}
    private var motion:Bool {active && style.motion && !reduced}
    private func write(_ proposed:Double) {
        guard active else {return}
        let next = scale.snap(proposed)
        if value != next {value = next}
    }

    var body:some View {
        HStack(spacing:6) {
            GeometryReader {proxy in
                let width = max(1,proxy.size.width-20)
                let position = width*scale.fraction(value)
                let reversed = direction == .rightToLeft
                let center = (reversed ? width-position:position)+10
                let dragging = active && grab != nil
                let highlighted = active && hover
                ZStack(alignment:.leading) {
                    Capsule().fill(style.ink.opacity(0.18)).frame(height:4)
                    Capsule().fill(style.ink).frame(width:position+10,height:4)
                    Circle().fill(style.paper).frame(width:20,height:20)
                        .overlay(Circle().strokeBorder(style.border))
                        .overlay(Circle().fill(style.ink).frame(width:12,height:12)
                            .scaleEffect(dragging ? 0.83:highlighted ? 1.17:1)
                            .animation(motion ? style.fade:nil,value:highlighted)
                            .animation(motion ? style.fade:nil,value:dragging))
                        .overlay(Circle().strokeBorder(active && focused ? Color.accentColor:.clear,lineWidth:2))
                        .offset(x:reversed ? -position:position)
                }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.leading)
                    .overlay {
                        if dragging {
                            let half = min(proxy.size.width/2,labelWidth/2+8)
                            Text(NativeText.message(display)).font(.system(size:12,weight:.medium)).monospacedDigit()
                                .lineLimit(1).minimumScaleFactor(0.8).foregroundStyle(style.ink)
                                .frame(width:half*2,height:24).background(style.paper,in:RoundedRectangle(cornerRadius:7))
                                .overlay(RoundedRectangle(cornerRadius:7).strokeBorder(style.border))
                                .position(x:min(proxy.size.width-half,max(half,center)),y:-8)
                                .allowsHitTesting(false).accessibilityHidden(true)
                        }
                    }
                    .contentShape(Rectangle())
                    .onHover {hover = active && $0}
                    .gesture(DragGesture(minimumDistance:0)
                        .updating($grab) {event,offset,_ in
                            if active && offset == nil {offset = scale.offset(start:event.startLocation.x,thumb:center)}
                        }
                        .onChanged {event in
                            guard active else {return}
                            focused = true
                            let offset = grab ?? scale.offset(start:event.startLocation.x,thumb:center)
                            let progress = (event.location.x-offset-10)/width
                            write(range.lowerBound + (reversed ? 1-progress:progress)*scale.span)
                        })
                    .focusable(active).focused($focused)
                    .onMoveCommand {direction in
                        switch direction {
                        case .right:write(value + (reversed ? -1:1)*scale.increment)
                        case .left:write(value + (reversed ? 1:-1)*scale.increment)
                        case .up:write(value+scale.increment)
                        case .down:write(value-scale.increment)
                        default:break
                        }
                    }
            }.frame(height:38)
            Text(NativeText.message(display)).font(.system(size:13,weight:.medium)).monospacedDigit()
                .minimumScaleFactor(0.8).lineLimit(1).frame(width:labelWidth,alignment:.trailing)
        }.opacity(active ? 1:0.42)
            .accessibilityElement(children:.ignore).accessibilityLabel(NativeText.localized(title)).accessibilityValue(NativeText.message(display))
            .accessibilityAdjustableAction {direction in
                write(value + (direction == .increment ? 1:-1)*scale.increment)
            }
    }
}

struct SettingsSearch:View {
    @Environment(\.workbench) private var style
    @Binding var text:String
    let prompt:String
    var body:some View {
        HStack(spacing:9) {
            Image(systemName:"magnifyingglass").font(.system(size:14)).opacity(0.8)
            TextField(NativeText.localized(prompt),text:$text).textFieldStyle(.plain).font(.system(size:14))
                .accessibilityLabel(NativeText.localized(prompt)).onExitCommand {text = ""}
            if !text.isEmpty {
                IconAction(symbol:"xmark",help:"清空",size:22) {text = ""}
            }
        }.frame(height:36).padding(.horizontal,12)
            .background(style.paper.opacity(0.44),in:RoundedRectangle(cornerRadius:9))
            .overlay(RoundedRectangle(cornerRadius:9).strokeBorder(style.border))
    }
}

struct SettingsPresetIcon:Shape {
    let mode:VisualPreset
    func path(in rect:CGRect)->Path {
        var p = Path()
        func pt(_ x:CGFloat,_ y:CGFloat)->CGPoint {CGPoint(x:x,y:y)}
        func line(_ x:CGFloat,_ y:CGFloat,_ u:CGFloat,_ v:CGFloat) {p.move(to:pt(x,y));p.addLine(to:pt(u,v))}
        switch mode {
        case .quality:
            p.move(to:pt(9,1))
            p.addQuadCurve(to:pt(1,10),control:pt(9,8))
            p.addQuadCurve(to:pt(9,19),control:pt(9,11))
            p.addQuadCurve(to:pt(17,10),control:pt(10,11))
            p.addQuadCurve(to:pt(9,1),control:pt(10,8))
            p.closeSubpath()
            line(16,1,16,6);line(13.5,3.5,18.5,3.5)
        case .balanced:
            line(2,5,7,5);line(11,5,18,5);line(2,15,11,15);line(15,15,18,15)
            p.addEllipse(in:CGRect(x:7,y:3,width:4,height:4))
            p.addEllipse(in:CGRect(x:11,y:13,width:4,height:4))
        case .performance:
            p.move(to:pt(11.5,1))
            for point in [pt(3,11),pt(9,11),pt(8.5,19),pt(17,8.5),pt(11,8.5)] {p.addLine(to:point)}
            p.closeSubpath()
        }
        return p.applying(.init(scaleX:rect.width/20,y:rect.height/20))
    }
}

struct VisualProfileChooser:View {
    @Environment(\.workbench) private var style
    @FocusState private var focus:VisualPreset?
    @State private var hovered:VisualPreset?
    @Binding var selected:VisualPreset
    private func explanation(_ preset:VisualPreset)->String {
        switch preset {
        case .quality:return "完整磨砂与动效，使用高分辨率的背景磨砂。适合追求细节的设备。"
        case .balanced:return "保留磨砂、切页和列表动效。推荐日常使用。"
        case .performance:return "关闭面板磨砂，精简界面动效，降低图形开销。"
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:9) {
            HStack(spacing:8) {
                ForEach(VisualPreset.allCases,id:\.self) {mode in
                    let active = mode == selected
                    let highlight = hovered == mode || focus == mode
                    Button {selected = mode} label:{
                        HStack(spacing:7) {
                            SettingsPresetIcon(mode:mode).stroke(style:StrokeStyle(lineWidth:1.6,lineCap:.round,lineJoin:.round))
                                .frame(width:20,height:20)
                            Text(NativeText.localized(mode.title)).font(.system(size:14,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.8)
                        }.frame(maxWidth:.infinity,minHeight:40)
                            .foregroundStyle(active ? style.paper:style.ink)
                            .background(active ? style.ink:highlight ? style.selection:style.paper.opacity(0.44),
                                        in:RoundedRectangle(cornerRadius:9))
                            .overlay(RoundedRectangle(cornerRadius:9).strokeBorder(active ? style.ink:highlight ? style.ink.opacity(0.56):style.border))
                    }.buttonStyle(Feedback()).accessibilityAddTraits(active ? .isSelected:[])
                        .onHover {hovered = $0 ? mode:nil}
                        .focused($focus,equals:mode).help(NativeText.localized(explanation(mode)))
                        .onMoveCommand {direction in
                            let increment:Int
                            switch direction {
                            case .left,.up:increment = -1
                            case .right,.down:increment = 1
                            default:return
                            }
                            let all = VisualPreset.allCases
                            selected = all[(mode.rawValue+increment+all.count)%all.count]
                            focus = selected
                        }
                }
            }
            Text(NativeText.localized(explanation(selected))).font(.system(size:12.5)).opacity(0.85)
        }.padding(.top,16).padding(.bottom,14)
    }
}
