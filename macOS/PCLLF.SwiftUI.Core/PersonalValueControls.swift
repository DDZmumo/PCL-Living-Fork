// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct PersonalValueControl:View {
    let option:PersonalOptionsPlan.Option
    @Binding var value:String
    let capture:()->Void
    static func keyLabel(_ value:String)->String {
        let key = String(value.split(separator:":").first ?? "")
        switch key {
        case "key.keyboard.unknown":return "未绑定"
        case "key.mouse.left":return "鼠标左键"
        case "key.mouse.right":return "鼠标右键"
        case "key.mouse.middle":return "鼠标中键"
        default:return key.replacingOccurrences(of:"key.keyboard.",with:"").uppercased()
        }
    }
    @ViewBuilder var body:some View {
        switch option.kind {
        case "key":
            Action(title:NativeText.keyBinding(Self.keyLabel(value)),run:capture).help(NativeText.localized("录入按键 · ")+NativeText.message(option.title))
        case "toggle":
            Toggle(option.title,isOn:Binding(get:{value == "true"},set:{value = $0 ? "true":"false"}))
                .labelsHidden().toggleStyle(GlassSwitch())
        default:
            let slider = Binding<Double>(get:{option.slider(value)},set:{value = option.value($0)})
            SettingsSlider(title:option.title,value:slider,range:0...Double(option.maximum),step:1,
                           display:option.label(slider.wrappedValue),labelWidth:54)
                .frame(minWidth:165,idealWidth:215,maxWidth:260)
        }
    }
}

struct PersonalKeyCapture:View {
    @Environment(\.workbench) private var style
    let title,initial:String
    let others:[(String,String)]
    let finish:(String?)->Void
    @State private var newValue:String?
    private var conflicts:[String] {
        guard let newValue,newValue != "key.keyboard.unknown" else {return []}
        return others.filter{$0.1 == newValue}.map(\.0)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("设置「\(title)」").font(.headline)
            Text(NativeText.localized("当前按键 · ")+NativeText.keyBinding(PersonalValueControl.keyLabel(initial))).font(.callout)
            ZStack {
                RoundedRectangle(cornerRadius:10).fill(style.selection)
                VStack(spacing:6) {
                    Text(NativeText.keyBinding(newValue.map(PersonalValueControl.keyLabel) ?? "请按下一个键")).font(.title3.bold())
                    Text("也可在此按鼠标键，Esc 取消").font(.caption)
                }
                LocalKeyReceiver {value in
                    if let value {newValue = value} else {finish(nil)}
                }
            }.frame(height:92)
            if !conflicts.isEmpty {
                Text(NativeText.localized("同键占用 · ")+conflicts.map{NativeText.message($0)}.joined(separator:NativeText.active == "en" ? ", ":"、")).foregroundStyle(.orange)
                    .font(.callout).fixedSize(horizontal:false,vertical:true)
            }
            HStack {
                Action(title:"清除绑定",tone:.caution){newValue = "key.keyboard.unknown"}
                Spacer()
                Action(title:"取消"){finish(nil)}
                Action(title:conflicts.isEmpty ? "选用":"仍然选用",prominent:true){finish(newValue)}
                    .disabled(newValue == nil)
            }
        }.padding(18).frame(width:365)
    }
}
