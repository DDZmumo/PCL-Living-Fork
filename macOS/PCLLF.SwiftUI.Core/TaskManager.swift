// SPDX-License-Identifier: MPL-2.0
import SwiftUI

private struct TaskBar:View {
    @Environment(\.workbench) private var style
    let value:Double
    var body:some View {
        GeometryReader {box in
            Capsule().fill(style.border).overlay(alignment:.leading) {
                Capsule().fill(style.ink).frame(width:box.size.width*min(1,max(0,value)))
            }.animation(style.motion ? .spring(response:0.4,dampingFraction:1):nil,value:value)
        }.frame(height:4)
    }
}

struct TaskMeter:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    private var value:Double {store.totalFraction}
    private func rate(_ amount:Int64?)->String {
        guard let amount else {return "—"}
        var v = Double(amount)
        var unit = 0
        while unit < 3 && v >= 1024 {unit += 1;v /= 1024}
        let suffix = [" B/s"," KB/s"," MB/s"," GB/s"][unit]
        return (unit == 0 ? String(amount) : String(format:v >= 100 ? "%.0f":"%.2f",v)) + suffix
    }
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            Text("任务管理").font(.system(size:20,weight:.semibold)).padding(.leading,21).frame(height:70)
            VStack(alignment:.leading,spacing:0) {
                Text("总进度").font(.system(size:12.5)).opacity(0.85)
                Text(value >= 1 ? "100 %" : String(format:"%.2f %%",value*100))
                    .font(.system(size:28,weight:.semibold)).monospacedDigit().padding(.top,2)
                TaskBar(value:value).padding(.top,10).padding(.bottom,14)
                TimelineView(.periodic(from:.now,by:0.75)) {_ in
                    let metrics = store.currentMetrics
                    VStack(spacing:8) {
                        metric("下载速度",rate(metrics == nil ? 0:metrics?.downloadRate))
                        metric("读取速度",rate(metrics == nil ? 0:metrics?.readRate))
                        metric("写入速度",rate(metrics == nil ? 0:metrics?.writeRate))
                        metric("剩余文件",metrics?.remainingFiles.map {String($0)+(metrics?.estimated == true ? "*":"")} ?? (metrics == nil ? "0":"—"))
                    }
                }
            }.padding(.horizontal,24).padding(.top,4).padding(.bottom,22)
        }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.topLeading)
            .background {
                if store.work != nil {TideFill(fraction:value)}
            }
    }

    private func metric(_ title:String,_ text:String)->some View {
        VStack(alignment:.leading,spacing:2) {
            Text(NativeText.localized(title)).font(.system(size:12.5)).opacity(0.84)
            Text(text).font(.system(size:20,weight:.semibold)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.74)
        }.padding(.horizontal,12).padding(.vertical,6)
            .frame(maxWidth:.infinity,minHeight:52,maxHeight:.infinity,alignment:.leading)
            .background(style.ink.opacity(0.09),in:RoundedRectangle(cornerRadius:10))
            .accessibilityElement(children:.combine)
    }
}

struct DownloadThreads:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var scale:CGFloat = 1
    var body:some View {
        if let snapshot = store.currentMetrics, let active = snapshot.activeDownloads,let limit = snapshot.downloadLimit,limit > 0 {
            VStack(alignment:.trailing,spacing:1) {
                Text("下载线程").font(.system(size:16,weight:.semibold))
                HStack(alignment:.firstTextBaseline,spacing:0) {
                    Text(String(active)).font(.system(size:69,weight:.bold,design:.rounded))
                    Text("/"+String(limit)).font(.system(size:42,weight:.bold,design:.rounded))
                }.monospacedDigit().fixedSize().shadow(color:style.ink.opacity(0.3),radius:0,x:5,y:5)
                    .scaleEffect(scale,anchor:.bottomTrailing)
                    .onChange(of:active) {_ in
                        guard style.motion else {return}
                        scale = 1.055
                        withAnimation(.spring(response:0.28,dampingFraction:0.55)){scale = 1}
                    }
            }.opacity(0.52).padding(.trailing,36).padding(.bottom,24)
                .frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.bottomTrailing)
        }
    }
}

struct TaskList:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    var body:some View {
        VStack(spacing:12) {
            if !store.hasTaskButton {
                Text("当前没有进行中的任务").font(.system(size:14))
                    .padding(.vertical,4).padding(.horizontal,10).background {CaptionFrost()}
                    .frame(maxWidth:.infinity).padding(.top,24)
            }
            ForEach(store.jobs) {work in TaskCard(work:work)}
            ForEach(store.failedTasks) {failure in TaskCard(work:failure)}
        }.animation(style.spring,value:store.failedTasks.map(\.id))
    }
}

private struct TaskCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let work:WorkItem
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack(spacing:10) {
                Text(NativeText.message(work.title)).font(.system(size:15,weight:.semibold)).lineLimit(1).truncationMode(.middle).help(NativeText.message(work.title))
                Text(work.failed ? "失败":work.stopping ? "取消中":work.queued ? "等待中":"进行中")
                    .font(.system(size:12)).opacity(0.8).fixedSize()
                Spacer(minLength:0)
                if !work.failed {
                    Text("\(Int(work.fraction*100))%").font(.system(size:13,weight:.semibold)).monospacedDigit()
                }
                Action(title:work.failed ? "关闭":"取消") {
                    if work.failed {store.dismissFailedTask(work.id)}
                    else {store.cancel(work.id)}
                }.disabled(!work.failed && (!work.canCancel || work.stopping))
            }
            if let message = work.error {
                Button {copyText(message);store.show("已复制错误详情！")} label:{
                    Text(NativeText.message(message)).foregroundStyle(style.dark ? Color(red:1,green:0.55,blue:0.51):Color(red:0.76,green:0.16,blue:0.16))
                        .multilineTextAlignment(.leading).fixedSize(horizontal:false,vertical:true)
                }.buttonStyle(Feedback()).help("单击复制错误详情")
            } else {TaskBar(value:work.fraction)}
            if !work.stages.isEmpty {
                VStack(alignment:.leading,spacing:0) {
                    ForEach(work.stages) {stage in
                        HStack(spacing:0) {
                            badge(stage).frame(width:56)
                            VStack(alignment:.leading,spacing:2) {
                                Text(NativeText.message(stage.name)).font(.system(size:13)).lineLimit(1).truncationMode(.middle)
                                if !stage.detail.isEmpty {
                                    Text(stage.detail).font(.system(size:11.5)).opacity(0.75).lineLimit(2).textSelection(.enabled)
                                }
                            }.padding(.vertical,3)
                            Spacer(minLength:0)
                        }.frame(minHeight:26).opacity(stage.state == .waiting || stage.state == .skipped ? 0.62:1)
                            .transition(style.motion ? .opacity.combined(with:.offset(y:6)):.identity)
                    }
                }.animation(style.fade,value:work.stages.count)
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
    }

    @ViewBuilder private func badge(_ stage:WorkItem.Stage)->some View {
        switch stage.state {
        case .waiting:
            HStack(spacing:3) {ForEach(0..<3,id:\.self) {_ in Circle().frame(width:4,height:4)}}
                .accessibilityLabel("等待中")
        case .running:
            Text(work.stopping ? "取消中":work.queued ? "等待中":"进行中").font(.system(size:12,weight:.semibold))
        case .completed:Image(systemName:"checkmark").font(.system(size:11,weight:.semibold)).accessibilityLabel("已完成")
        case .failed:Image(systemName:"xmark").font(.system(size:11,weight:.semibold)).foregroundStyle(.red).accessibilityLabel("失败")
        case .skipped:Text("未执行").font(.system(size:11.5))
        }
    }
}

struct FloatingActions:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var stop = false
    private var tasks:Bool {store.hasTaskButton && !store.taskManagerActive}
    var body:some View {
        VStack(spacing:12) {
            if !store.nav.accountsVisible {
                if tasks {
                    Button {store.openTaskManager()} label:{
                        ZStack {
                            SidebarGlyph(label:"任务管理",symbol:"list.bullet")
                                .frame(width:46,height:46).frosted(radius:23)
                            if store.work != nil {
                                Ring(value:store.totalFraction)
                            } else {
                                Circle().fill(.red).frame(width:9,height:9).offset(x:16,y:-16)
                            }
                        }.frame(width:46,height:46).contentShape(Circle())
                    }.buttonStyle(Feedback()).help("任务管理").accessibilityLabel("任务管理")
                        .accessibilityValue(store.work.map {_ in LaunchTide.percent(store.totalFraction)} ?? "任务失败")
                        .transition(.scale(scale:0.6).combined(with:.opacity))
                }
                if store.running != nil && !store.launching {
                    Button {stop = true} label:{
                        Image(systemName:"power").font(.system(size:19,weight:.medium))
                            .frame(width:46,height:46).frosted(radius:23)
                    }.buttonStyle(Feedback()).help("关闭 Minecraft").accessibilityLabel("关闭 Minecraft")
                        .disabled(store.stopRequested)
                        .transition(.scale(scale:0.6).combined(with:.opacity))
                }
            }
        }.padding(.trailing,24).padding(.bottom,43)
            .animation(style.motion ? .spring(response:0.42,dampingFraction:0.7):nil,value:tasks)
            .animation(style.spring,value:store.running)
            .alert("关闭 Minecraft？",isPresented:$stop) {
                Button("取消",role:.cancel){}
                Button("结束游戏",role:.destructive){store.stopGame()}
            } message:{Text("未保存的游戏进度会丢失，请尽量先从游戏菜单退出。")}
    }
}

private struct Ring:View {
    @Environment(\.workbench) private var style
    let value:Double
    @State private var pulse = false
    var body:some View {
        ZStack {
            Circle().stroke(style.ink.opacity(0.16),lineWidth:2.4)
            Circle().trim(from:0,to:value).stroke(style.ink,style:StrokeStyle(lineWidth:2.4,lineCap:.round))
                .rotationEffect(.degrees(-90))
            Circle().fill(style.ink).frame(width:6,height:6).shadow(color:style.ink.opacity(0.9),radius:4)
                .opacity(pulse ? 0.6:1).offset(y:-25).rotationEffect(.degrees(value*360))
        }.frame(width:50,height:50).allowsHitTesting(false)
            .animation(style.motion ? .spring(response:0.6,dampingFraction:1):nil,value:value)
            .task(id:style.motion) {
                if style.motion {withAnimation(.easeInOut(duration:0.85).repeatForever(autoreverses:true)) {pulse = true}}
                else {pulse = false}
            }
    }
}
