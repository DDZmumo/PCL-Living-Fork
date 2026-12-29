// SPDX-License-Identifier: MPL-2.0
import SwiftUI

// GlassTideProgress.Draw: a 33-point surface with two wavelengths. Only
// this drawing updates on the wave clock; layout and text follow real work.
private struct Wave:Shape {
    var level:Double
    let phase:Double
    var animatableData:Double {
        get {level}
        set {level = newValue}
    }
    func path(in rect:CGRect)->Path {
        if level >= 1 {return Path(rect)}
        var path = Path()
        path.move(to:CGPoint(x:0,y:rect.height))
        let baseline = (rect.height + 10) * (1 - max(0,level)) - 10
        for i in 0...32 {
            let t = Double(i)/32.0
            let wave = 6*sin(phase+t*Double.pi*2) + 3*sin(phase*1.7+t*Double.pi*4)
            path.addLine(to:CGPoint(x:rect.width*t,y:baseline + wave))
        }
        path.addLine(to:CGPoint(x:rect.width,y:rect.height))
        path.closeSubpath()
        return path
    }
}

struct TideFill:View {
    @Environment(\.workbench) private var style
    @Environment(\.controlActiveState) private var focus
    let fraction:Double
    var body:some View {
        let level = min(1,max(0.04,fraction.isFinite ? fraction:0))
        TimelineView(.animation(minimumInterval:1.0/30,paused:!style.motion || focus == .inactive || level >= 1)) {time in
            let phase = style.motion ? time.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy:1000)*2.7:0
            Wave(level:level,phase:phase).fill(style.ink.opacity(0.20))
                .animation(style.motion ? .spring(response:0.9,dampingFraction:1):nil,value:level)
        }.clipped().allowsHitTesting(false).accessibilityHidden(true)
    }
}

struct LaunchTide:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var hover = false
    let task:WorkItem
    static func percent(_ fraction:Double)->String {
        let amount = fraction.isFinite ? max(0,min(1,fraction)):0
        let units = amount == 1 ? 10000 : min(9999,Int((amount*10000).rounded(.towardZero)))
        return "\(units/100)." + String(format:"%02d",units%100) + "%"
    }
    var body:some View {
        let figure = Self.percent(task.fraction)
        let stage = task.stopping ? "正在终止启动…":task.currentStage
        ZStack {
            TideFill(fraction:task.fraction)
            VStack(spacing:0) {
                Text(figure).font(.system(size:46,weight:.semibold,design:.rounded)).monospacedDigit()
                    .lineLimit(1).minimumScaleFactor(0.7)
                Text(NativeText.message(stage)).font(.system(size:13)).lineLimit(2).opacity(0.86)
                    .multilineTextAlignment(.center).frame(maxHeight:40).fixedSize(horizontal:false,vertical:true)
                    .padding(.horizontal,16).padding(.top,6)
                Button {store.cancel()} label:{
                    Text(task.stopping ? "终止中":"终止启动").font(.system(size:13.5,weight:.semibold))
                        .padding(.horizontal,18).frame(height:34)
                        .background(style.selection,in:Capsule())
                        .overlay(Capsule().strokeBorder(style.border))
                }.buttonStyle(Feedback()).disabled(task.stopping || !task.canCancel)
                    .onHover {hover = $0}.opacity(hover ? 0.86:1).padding(.top,22)
            }
        }.accessibilityElement(children:.contain).accessibilityLabel("正在启动游戏")
            .accessibilityValue(NativeText.message(stage)+" "+figure)
    }
}

struct LaunchIdentity:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var hovered = false
    var expanded:Binding<Bool>
    var body:some View {
        let launch = store.launching
        let account = store.launchAccount ?? store.player
        HStack(spacing:0) {
            if launch {Spacer(minLength:0)}
            Button {store.openAccounts()} label:{
                HStack(spacing:11) {
                    PlayerHead(account:account,size:38,square:true)
                    VStack(alignment:.leading,spacing:1) {
                        if launch {
                            HStack(spacing:6) {
                                PulseDot()
                                Text("本次游戏使用").font(.system(size:11,weight:.semibold)).opacity(0.87)
                            }.padding(.bottom,2).transition(.opacity.animation(style.motion ? .easeOut(duration:0.32).delay(0.16):nil))
                        }
                        Text(store.needsAccount ? NativeText.localized("选择账号"):account.name)
                            .font(.system(size:18,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.7)
                        Text(NativeText.localized(store.needsAccount ? "账号不可用":account.methodTitle))
                            .font(.system(size:12)).lineLimit(1).opacity(0.82)
                    }
                    if let item = store.current,store.settings.overrides[store.key(item.id)]?.playerID != nil {
                        Image(systemName:"lock").font(.system(size:13))
                    }
                }
                .padding(.leading,launch ? 12:6).padding(.trailing,launch ? 22:10)
                .padding(.vertical,launch ? 10:5)
                .background {
                    let shape = RoundedRectangle(cornerRadius:12,style:.continuous)
                    if launch || hovered {
                        shape.fill(style.selection).overlay(shape.strokeBorder(style.border))
                            .transition(.opacity.animation(style.motion ? .easeOut(duration:launch ? 0.36:0.22):nil))
                    }
                }
            }.buttonStyle(.plain).allowsHitTesting(!launch).accessibilityHidden(launch)
                .help("切换账号").onHover {hovered = $0}
                .guideAnchor(.account)
            Spacer(minLength:0)
            if !launch && store.running == nil {
                IconAction(symbol:"plus",help:expanded.wrappedValue ? "收起启动选项":"启动选项") {
                    withAnimation(style.spring) {expanded.wrappedValue.toggle()}
                }.rotationEffect(.degrees(expanded.wrappedValue ? 45:0)).transition(.opacity.combined(with:.scale(scale:0.8)))
                .guideAnchor(.options)
            }
        }.padding(.leading,launch ? 12:14).padding(.trailing,12).padding(.top,launch ? 14:12)
            .animation(style.motion ? .timingCurve(0.24,0.9,0.32,1.1,duration:0.56):nil,value:launch)
    }
}

private struct PulseDot:View {
    @Environment(\.workbench) private var style
    @State private var bright = false
    var body:some View {
        Circle().frame(width:6,height:6).opacity(style.motion && !bright ? 0.25:0.8)
            .task(id:style.motion) {
                guard style.motion else {bright = false;return}
                withAnimation(.easeInOut(duration:0.8).repeatForever(autoreverses:true)) {bright = true}
            }.accessibilityHidden(true)
    }
}
