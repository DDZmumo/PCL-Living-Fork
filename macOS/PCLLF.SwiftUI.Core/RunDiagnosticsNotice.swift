// SPDX-License-Identifier: MPL-2.0
import SwiftUI

extension GameRunRecord {
    var needsDiagnostics:Bool {
        ended != nil && !interrupted && !manuallyStopped &&
            (crashed || (code != nil && (code != 0 || !reachedWindow)))
    }
}

extension WorkbenchStore {
    func openRunDiagnostics() {
        showLauncher()
        nav.push(.tools(.console))
    }
}

// Observe the transition to a completed run. Reopening the app must never
// replay an old crash, and the notice must not interrupt an account prompt.
struct RunDiagnosticsNotice:ViewModifier {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var pending:GameRunRecord?
    @State private var finding:RunReport.Analysis.Finding?
    @State private var loading=false
    private var visible:Bool {
        pending != nil && store.nav.page != .tools(.console) && !store.nav.accountsVisible &&
        store.running == nil && !store.launching && store.panel == nil && store.failure == nil
    }
    func body(content:Content)->some View {
        content.overlay(alignment:.topTrailing) {
            if visible,let run=pending {
                VStack(alignment:.leading,spacing:10) {
                    HStack(spacing:9) {
                        Image(systemName:"exclamationmark.triangle.fill").foregroundStyle(.orange)
                        Text("游戏异常退出").font(.system(size:15,weight:.semibold))
                        Text(run.id).font(.caption).opacity(0.75).lineLimit(1)
                        Spacer(minLength:4)
                        IconAction(symbol:"xmark",help:"关闭崩溃分析",size:25){pending=nil}
                    }
                    if loading {ProgressView("正在分析本次日志…").controlSize(.small)}
                    else if let finding {
                        Text(finding.title).font(.system(size:14,weight:.semibold))
                        Text(finding.suggestion).font(.system(size:12.5)).lineLimit(4).fixedSize(horizontal:false,vertical:true)
                    } else {Text("打开运行报告检查游戏日志。").font(.callout)}
                    Action(title:"查看崩溃分析",symbol:"stethoscope",prominent:true) {
                        pending=nil
                        store.openRunDiagnostics()
                    }
                }.padding(15).frame(width:322,alignment:.leading).frosted(radius:14)
                    .background(style.paper,in:RoundedRectangle(cornerRadius:14))
                    .foregroundStyle(style.ink).shadow(color:.black.opacity(0.26),radius:16,y:6)
                    .padding(.trailing,26).padding(.top,70)
                    .transition(style.motion ? .opacity.combined(with:.offset(y:-9)):.identity)
            }
        }.animation(style.spring,value:visible)
        .onChange(of:store.lastRun?.ended) {end in
            finding=nil
            guard !store.preview,end != nil,let run=store.lastRun,run.needsDiagnostics,
                  store.nav.page != .tools(.console) else {pending=nil;return}
            pending=run
            loading=true
        }
        .onChange(of:store.nav.page) {if $0 == .tools(.console) {pending=nil}}
        .task(id:pending?.started) {
            guard let run=pending else {return}
            let value=try? await RunReport.read(run:run,lines:store.output,export:false,includeHistory:false)
            guard !Task.isCancelled,pending?.started==run.started else {return}
            finding=value?.analysis?.findings.first
            loading=false
        }
    }
}
